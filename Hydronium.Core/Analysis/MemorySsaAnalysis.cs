using Hydronium.Core.Instructions;

namespace Hydronium.Core.Analysis;

/// <summary>
/// Read-only, single-partition Memory SSA. Each store or possible clobber defines a new
/// version. Every block has an entry version, with incoming versions for its predecessors.
/// Location queries walk those links, bypassing disjoint writes and stopping only at
/// proven complete overwrites. No phi or other instruction is inserted into the IR.
/// </summary>
public sealed class MemorySsaAnalysis
{
    private readonly DefUseAnalysis _facts;
    private readonly AliasAnalysis _aliases;
    private readonly TypeAnalysis _types;
    private readonly Dictionary<Instruction, MemoryLocation> _locations = [];
    private readonly Dictionary<Instruction, object> _before = [];
    private readonly Dictionary<BasicBlock, object> _out = [];
    private readonly HashSet<Instruction> _writes = [];
    private readonly HashSet<Instruction> _reads = [];
    private readonly HashSet<Instruction> _strongReads = [];
    private readonly BasicBlock _entry;

    internal MemorySsaAnalysis(AnalysisContext context, Closure closure)
    {
        _facts = context.GetDefUse(closure);
        _aliases = context.GetAliases(closure);
        _types = context.GetTypes(closure);
        _entry = closure.AssociatedBlock;

        var effects = context.GetEffects(closure);
        List<BasicBlock> joins = [];

        foreach (var block in closure.Blocks)
        {
            if (block.Predecessors.Count + (block == _entry ? 1 : 0) > 1)
            {
                joins.Add(block);
            }

            // A block token represents its entry version. Resolving tokens on demand
            // makes even irreducible cycles independent of block enumeration order.
            object version = block;
            HashSet<Variable> plain = [];

            foreach (var instruction in block.LiveInstructions)
            {
                var flags = effects.Get(instruction);
                var location = MemoryLocation.Unknown;

                switch (instruction)
                {
                    case NewTableInstruction allocation:
                        plain.Add(allocation.Destination);
                        flags |= Effects.WriteMemory;
                        break;

                    case FastCallInstruction { BuiltIn: BuiltIn.TableCreate } when context.TrustBuiltins:
                        // The optional fill initializes raw fields, not necessarily to nil.
                        flags |= Effects.WriteMemory;
                        break;

                    case LoadCellInstruction load:
                        location = MemoryLocation.Captured(load.Cell);
                        break;

                    case SetCellInstruction store:
                        location = MemoryLocation.Captured(store.Cell);
                        break;

                    case GetTableInstruction read when plain.Contains(Root(read.Table)):
                        location = MemoryLocation.Table(read.Table, read.Key);
                        _strongReads.Add(read);
                        flags = Effects.ReadMemory;
                        break;

                    case SetTableInstruction write when plain.Contains(Root(write.Table)):
                        location = MemoryLocation.Table(write.Table, write.Key);
                        flags = Effects.WriteMemory;
                        break;

                    case FastCallInstruction call when context.TrustBuiltins:
                        location = BuiltinLocation(call);

                        if (call.BuiltIn == BuiltIn.RawGet
                            && location is MemoryLocation.Field field
                            && plain.Contains(Root(field.Owner)))
                        {
                            _strongReads.Add(call);
                        }

                        break;
                }

                // After any possible callback or metatable installation even a fresh
                // table may dispatch. A different block starts without this local proof.
                if ((flags & (Effects.InvokeUserCode | Effects.Yield)) != 0
                    || instruction is FastCallInstruction { BuiltIn: BuiltIn.SetMetatable })
                {
                    plain.Clear();
                }

                if ((flags & (Effects.ReadMemory | Effects.WriteMemory)) == 0)
                {
                    continue;
                }

                _locations.Add(instruction, location);
                _before.Add(instruction, version);

                if ((flags & Effects.ReadMemory) != 0)
                {
                    _reads.Add(instruction);
                }

                if ((flags & Effects.WriteMemory) != 0)
                {
                    _writes.Add(instruction);
                    version = instruction;
                }
            }

            _out.Add(block, version);
        }

        Joins = joins.AsReadOnly();
    }

    /// <summary>
    /// Blocks merging multiple memory versions, including loop headers.
    /// </summary>
    public IReadOnlyList<BasicBlock> Joins { get; }

    /// <summary>
    /// Definitions including fresh table initialization and unknown clobbers.
    /// </summary>
    public IEnumerable<Instruction> Definitions => _facts.Instructions.Where(_writes.Contains);

    /// <summary>
    /// Users of incoming memory, including possible callbacks.
    /// </summary>
    public IEnumerable<Instruction> Uses => _facts.Instructions.Where(_reads.Contains);

    /// <summary>
    /// Raw payload location, or Unknown. A store may also check readonly metadata.
    /// </summary>
    public MemoryLocation Location(Instruction access)
    {
        return _locations.GetValueOrDefault(access, MemoryLocation.Unknown);
    }

    /// <summary>
    /// Whether this definition might modify memory touched by the access, ignoring order.
    /// </summary>
    public bool MayClobber(Instruction write, Instruction access)
    {
        return !_facts.Contains(write)
            || !_facts.Contains(access)
            || _writes.Contains(write)
                && _locations.ContainsKey(access)
                && Overlap(write, access) != AliasResult.NoAlias;
    }

    /// <summary>
    /// Possible definitions reaching the incoming memory of a use. A live-on-entry path
    /// is reported separately by <see cref="MayReachEntry"/> and has no instruction.
    /// </summary>
    public IReadOnlyList<Instruction> ReachingDefinitions(Instruction access)
    {
        return Walk(access).Definitions;
    }

    /// <summary>
    /// Whether incoming memory from outside this invocation may reach the access.
    /// </summary>
    public bool MayReachEntry(Instruction access)
    {
        return Walk(access).Entry;
    }

    /// <summary>
    /// Definite field presence or deletion when every reaching definition agrees.
    /// </summary>
    public MemoryInitialization Initialization(Instruction read)
    {
        // Even trusted rawget can observe collector deletion on a weak table.
        if (!_strongReads.Contains(read) || !_reads.Contains(read))
        {
            return MemoryInitialization.Unknown;
        }

        var (definitions, entry) = Walk(read);

        if (entry)
        {
            return MemoryInitialization.Unknown;
        }

        MemoryInitialization? state = null;

        foreach (var definition in definitions)
        {
            // An unlocalized write might be an arbitrary callback, not a field assignment.
            if (definition is not NewTableInstruction && Location(definition) == MemoryLocation.Unknown)
            {
                return MemoryInitialization.Unknown;
            }

            var value = definition switch
            {
                SetTableInstruction write => write.Value,
                FastCallInstruction { BuiltIn: BuiltIn.RawSet, Arguments.Count: >= 3 } call => call.Arguments[2],
                _ => null,
            };
            var types = value is null ? RuntimeTypes.Unknown : _types.Get(value);
            var current = definition is NewTableInstruction || types == RuntimeTypes.Nil
                ? MemoryInitialization.Absent
                : (types & RuntimeTypes.Nil) == 0
                    ? MemoryInitialization.Present
                    : MemoryInitialization.Unknown;

            if (current == MemoryInitialization.Unknown || state.HasValue && current != state)
            {
                return MemoryInitialization.Unknown;
            }

            state = current;
        }

        return state ?? MemoryInitialization.Unknown;
    }

    private (IReadOnlyList<Instruction> Definitions, bool Entry) Walk(Instruction access)
    {
        if (!_before.TryGetValue(access, out var start))
        {
            throw new ArgumentException("Expected a memory access in this closure.", nameof(access));
        }

        HashSet<object> visited = new(ReferenceEqualityComparer.Instance);
        Stack<object> pending = new();
        pending.Push(start);

        List<Instruction> definitions = [];
        var entry = false;

        while (pending.TryPop(out var version))
        {
            if (!visited.Add(version))
            {
                continue;
            }

            if (version is BasicBlock block)
            {
                entry |= block == _entry || block.Predecessors.Count == 0;

                foreach (var predecessor in block.Predecessors)
                {
                    pending.Push(_out[predecessor]);
                }

                continue;
            }

            var write = (Instruction)version;
            var relation = Overlap(write, access);

            if (relation != AliasResult.NoAlias)
            {
                definitions.Add(write);
            }

            if (relation != AliasResult.MustAlias)
            {
                pending.Push(_before[write]);
            }
        }

        return (definitions, entry);
    }

    private AliasResult Overlap(Instruction write, Instruction access)
    {
        // rawset writes one field but can also read readonly metadata before writing.
        if (access is FastCallInstruction { BuiltIn: BuiltIn.RawSet })
        {
            return AliasResult.MayAlias;
        }

        if (write is not NewTableInstruction allocation)
        {
            return _aliases.Compare(Location(write), Location(access));
        }

        // A table starts with every key absent. An allocation site in a loop need
        // not describe the same instance as the owner of the subsequent access.
        return Location(access) switch
        {
            MemoryLocation.Field field => _aliases.Compare(allocation.Destination, field.Owner),
            MemoryLocation.Slot or MemoryLocation.Bytes => AliasResult.NoAlias,
            _ => AliasResult.MayAlias,
        };
    }

    private Variable Root(Variable value)
    {
        while (_facts.Definition(value) is SetLocalInstruction copy)
        {
            value = copy.Source;
        }

        return value;
    }

    private MemoryLocation BuiltinLocation(FastCallInstruction call)
    {
        if (call.Arguments.Count < 2)
        {
            return MemoryLocation.Unknown;
        }

        var owner = call.Arguments[0];
        var key = call.Arguments[1];

        if (call.BuiltIn is BuiltIn.RawGet or BuiltIn.RawSet)
        {
            return MemoryLocation.Table(owner, key);
        }

        // Refuse to guess how the VM coerces, truncates or wraps invalid offsets.
        if (_facts.Definition(Root(key)) is not LoadNumberInstruction { Value: >= 0 and <= int.MaxValue } number
            || !double.IsInteger(number.Value))
        {
            return MemoryLocation.Unknown;
        }

        var length = call.BuiltIn switch
        {
            BuiltIn.BufferReadInt8 or BuiltIn.BufferReadUInt8
                or BuiltIn.BufferWriteInt8 or BuiltIn.BufferWriteUInt8 => 1,
            BuiltIn.BufferReadInt16 or BuiltIn.BufferReadUInt16
                or BuiltIn.BufferWriteInt16 or BuiltIn.BufferWriteUInt16 => 2,
            BuiltIn.BufferReadInt32 or BuiltIn.BufferReadUInt32
                or BuiltIn.BufferWriteInt32 or BuiltIn.BufferWriteUInt32
                or BuiltIn.BufferReadFloat or BuiltIn.BufferWriteFloat => 4,
            BuiltIn.BufferReadDouble or BuiltIn.BufferWriteDouble
                or BuiltIn.BufferReadVectorF32X2 or BuiltIn.BufferWriteVectorF32X2 => 8,
            BuiltIn.BufferReadVectorF32X3 or BuiltIn.BufferWriteVectorF32X3 => 12,
            BuiltIn.BufferReadVectorF32X4 or BuiltIn.BufferWriteVectorF32X4 => 16,
            _ => 0,
        };

        return MemoryLocation.Buffer(owner, (long)number.Value, length);
    }
}