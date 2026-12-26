using Hydronium.Core.Instructions;

namespace Hydronium.Core.Analysis;

/// <summary>
/// Flow-insensitive reference escape within one invocation. A capture counts as exposure even
/// when the capturing function is not returned. Privacy does not make allocation, identity,
/// exceptions, or any of the operations on the object unobservable.
/// </summary>
public sealed class EscapeAnalysis
{
    private readonly Dictionary<Variable, EscapeReason> _reasons = [];
    private readonly HashSet<Variable> _allocations = [];

    internal EscapeAnalysis(AnalysisContext context, Closure closure)
    {
        var builder = new Builder(context.GetDefUse(closure), context.GetTypes(closure), context.TrustBuiltins);
        builder.Solve(_reasons, _allocations);
    }

    /// <summary>
    /// Whether the value may refer to an exposed object. Foreign variables are conservative.
    /// </summary>
    public bool MayEscape(Variable value)
    {
        return GetReasons(value) != EscapeReason.None;
    }

    /// <summary>
    /// Identified exposure routes. Opaque calls are sinks, not exhaustive provenance of their results.
    /// </summary>
    public EscapeReason GetReasons(Variable value)
    {
        return _reasons.GetValueOrDefault(value, EscapeReason.External);
    }

    /// <summary>
    /// Whether this definition is a recognized table or closure allocation site, not a copy.
    /// Even a private allocation may be observable; this is not a removability test.
    /// </summary>
    public bool IsAllocation(Variable value)
    {
        return _allocations.Contains(value);
    }

    // An origin is one possible definition behind a copy or phi. Slots represent all the
    // values ever written to a particular table or cell, without killing earlier stores.
    private sealed class Node
    {
        public EscapeReason Reasons;
        public readonly List<(Node Target, EscapeReason Via)> Edges = [];
    }

    private sealed class Builder(DefUseAnalysis facts, TypeAnalysis types, bool trustBuiltins)
    {
        private readonly Dictionary<Variable, HashSet<Node>> _origins = [];
        private readonly Dictionary<Node, Node> _tables = [];
        private readonly Dictionary<Cell, Node> _cells = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<Node> _external = [];
        private readonly Queue<Node> _pending = [];

        public void Solve(Dictionary<Variable, EscapeReason> results, HashSet<Variable> allocations)
        {
            FindOrigins(allocations);

            foreach (var instruction in facts.Instructions)
            {
                Connect(instruction);
            }

            // Each reason can reach a node once. In particular a cycle of private tables
            // has no initial sink and cannot manufacture one by referring to itself.
            while (_pending.TryDequeue(out var node))
            {
                foreach (var (target, via) in node.Edges)
                {
                    Mark(target, node.Reasons | via);
                }
            }

            // A read of unknown provenance can itself be external. This is not a use
            // that publishes every local value the read might also have selected.
            foreach (var (value, origins) in _origins)
            {
                var reasons = EscapeReason.None;

                foreach (var origin in origins)
                {
                    reasons |= origin.Reasons;

                    if (_external.Contains(origin))
                    {
                        reasons |= EscapeReason.External;
                    }
                }

                results.Add(value, reasons);
            }
        }

        private static bool Forwards(Instruction instruction)
        {
            return instruction is SetLocalInstruction or PhiInstruction
                or BinaryInstruction { Operator: Operator.And or Operator.Or };
        }

        private void FindOrigins(HashSet<Variable> allocations)
        {
            var work = new Queue<(Variable Value, Node Origin)>();

            foreach (var instruction in facts.Instructions)
            {
                foreach (var value in facts.Definitions(instruction))
                {
                    _origins.Add(value, []);

                    if (Forwards(instruction))
                    {
                        continue;
                    }

                    var origin = new Node();
                    work.Enqueue((value, origin));

                    if (instruction is NewTableInstruction
                        || trustBuiltins
                            && instruction is FastCallInstruction { BuiltIn: BuiltIn.TableCreate } call
                            && call.Destinations[0] == value)
                    {
                        allocations.Add(value);
                        _tables.Add(origin, new Node());
                    }
                    else if (instruction is LoadClosureInstruction)
                    {
                        allocations.Add(value);
                    }
                    else if (MayHoldReference(value))
                    {
                        _external.Add(origin);
                    }
                }

                foreach (var operand in facts.Operands(instruction))
                {
                    if (facts.Definition(operand) is null && _origins.TryAdd(operand, []))
                    {
                        SeedUnknown(operand);
                    }
                }
            }

            // Forward origins, not escape flags: if just one input of a phi escapes
            // elsewhere, its other inputs need not escape. A use of the phi sees all.
            Drain();

            foreach (var (value, origins) in _origins)
            {
                if (origins.Count == 0)
                {
                    SeedUnknown(value);
                }
            }

            Drain();

            void SeedUnknown(Variable value)
            {
                var unknown = new Node();
                _external.Add(unknown);
                work.Enqueue((value, unknown));
            }

            void Drain()
            {
                while (work.TryDequeue(out var item))
                {
                    if (!_origins[item.Value].Add(item.Origin))
                    {
                        continue;
                    }

                    foreach (var use in facts.Uses(item.Value))
                    {
                        if (Forwards(use.Instruction))
                        {
                            work.Enqueue((facts.Definitions(use.Instruction)[0], item.Origin));
                        }
                    }
                }
            }
        }

        private bool MayHoldReference(Variable value)
        {
            return (types.Get(value) & (RuntimeTypes.Table | RuntimeTypes.Function | RuntimeTypes.Thread
                | RuntimeTypes.Buffer | RuntimeTypes.Userdata)) != 0;
        }

        private void Connect(Instruction instruction)
        {
            switch (instruction)
            {
                case ReturnInstruction ret:
                    Expose(ret.Arguments, EscapeReason.Return);
                    break;

                case SetGlobalInstruction global:
                    Expose(global.Source, EscapeReason.Global);
                    break;

                case SetCellInstruction store:
                    Expose(store.Value, EscapeReason.Capture);
                    Link(CellSlot(store.Cell), store.Value, EscapeReason.Capture);
                    break;

                case LoadCellInstruction load:
                    Origin(load.Destination).Edges.Add((CellSlot(load.Cell), EscapeReason.Capture));
                    break;

                case LoadClosureInstruction function:
                    LinkCaptures(Origin(function.Destination), function.Value);
                    break;

                case SetTableInstruction store:
                    Write(store.Table, store.Key, [store.Value]);
                    break;

                case AppendListInstruction append:
                    Write(append.Table, null, append.Sources);
                    break;

                case AppendListVariadicInstruction spread:
                    // The implicit tail comes from ... or a call. Neither can reference
                    // a private allocation without an exposure at the producer already.
                    Write(spread.Table, null, []);
                    break;

                case GetTableInstruction read:
                    Read(read);
                    break;

                case FastCallInstruction
                {
                    BuiltIn: BuiltIn.TableCreate,
                    Destinations.Count: > 0,
                    SetsVariadic: false
                } create when trustBuiltins:
                    // A fill value is retained by the result. A spread fill is external.
                    if (create.Arguments.Count > 1)
                    {
                        Write(create.Destinations[0], null, [create.Arguments[1]]);
                    }

                    break;

                case FastCallInstruction
                {
                    BuiltIn: BuiltIn.Assert or BuiltIn.RawSet or BuiltIn.SetMetatable
                } builtin when trustBuiltins:
                    // On success assert forwards its explicit arguments; the setters return their receiver.
                    Expose(builtin.Arguments, EscapeReason.Argument);

                    var count = Math.Min(builtin.Arguments.Count, builtin.Destinations.Count);

                    for (var i = 0; i < count && (i == 0 || builtin.BuiltIn == BuiltIn.Assert); i++)
                    {
                        Link(Origin(builtin.Destinations[i]), builtin.Arguments[i], EscapeReason.None);
                    }

                    break;

                case CallInstruction call:
                    Expose(call.Callee, EscapeReason.UnknownCall);
                    Expose(call.Arguments, EscapeReason.Argument | EscapeReason.UnknownCall);
                    break;

                case NameCallInstruction or FastCallInstruction or GenericForLoopInstruction:
                    Expose(facts.Operands(instruction), EscapeReason.Argument | EscapeReason.UnknownCall);
                    break;

                case JumpIfInstruction or UnaryInstruction { Operator: Operator.Not }:
                    break;

                case BinaryInstruction or UnaryInstruction or NumericForLoopInstruction:
                    if (!Forwards(instruction))
                    {
                        Expose(facts.Operands(instruction), EscapeReason.Metamethod);
                    }

                    break;

                default:
                    if (!Forwards(instruction))
                    {
                        Expose(facts.Operands(instruction), EscapeReason.Unknown);
                    }

                    break;
            }
        }

        // Only a fresh, still private table rules out __newindex. Should it later be
        // exposed, all of its keys and values become visible too, in either order.
        private void Write(Variable table, Variable? key, IReadOnlyList<Variable> values)
        {
            foreach (var origin in _origins[table])
            {
                if (!_tables.TryGetValue(origin, out var contents))
                {
                    Mark(origin, EscapeReason.Metamethod);

                    if (key is not null)
                    {
                        Expose(key, EscapeReason.Aggregate | EscapeReason.Metamethod);
                    }

                    Expose(values, EscapeReason.Aggregate | EscapeReason.Metamethod);
                    continue;
                }

                origin.Edges.Add((contents, EscapeReason.Aggregate));

                if (key is not null)
                {
                    Link(origin, key, EscapeReason.Aggregate);
                }

                foreach (var value in values)
                {
                    Link(contents, value, EscapeReason.Aggregate);
                }
            }
        }

        private void Read(GetTableInstruction read)
        {
            foreach (var origin in _origins[read.Table])
            {
                if (_tables.TryGetValue(origin, out var contents))
                {
                    // A returned field need not expose the container. Conversely, after
                    // exposure someone could install __index and receive even a read key.
                    Origin(read.Destination).Edges.Add((contents, EscapeReason.Aggregate));
                    Link(origin, read.Key, EscapeReason.Metamethod);
                }
                else
                {
                    Mark(origin, EscapeReason.Metamethod);
                    Expose(read.Key, EscapeReason.Metamethod);
                }
            }
        }

        private Node CellSlot(Cell cell)
        {
            if (!_cells.TryGetValue(cell, out var slot))
            {
                slot = new Node();
                _cells.Add(cell, slot);
            }

            return slot;
        }

        private void LinkCaptures(Node function, Closure closure)
        {
            // An intermediate function need not mention a cell captured by its child.
            var visited = new HashSet<Closure>(ReferenceEqualityComparer.Instance);
            var work = new Stack<Closure>();
            work.Push(closure);

            while (work.TryPop(out var nested))
            {
                if (!visited.Add(nested))
                {
                    continue;
                }

                // Cloning and tombstoning can leave the frontend Upvalues set stale.
                foreach (var block in nested.Blocks)
                {
                    foreach (var instruction in block.LiveInstructions)
                    {
                        switch (instruction)
                        {
                            case LoadClosureInstruction child:
                                work.Push(child.Value);
                                break;

                            case LoadCellInstruction read:
                                function.Edges.Add((CellSlot(read.Cell), EscapeReason.Capture));
                                break;

                            case SetCellInstruction write:
                                function.Edges.Add((CellSlot(write.Cell), EscapeReason.Capture));
                                break;
                        }
                    }
                }
            }
        }

        // Called only for direct definitions, never a phi or copy.
        private Node Origin(Variable value)
        {
            return _origins[value].Single();
        }

        private void Link(Node source, Variable value, EscapeReason via)
        {
            foreach (var target in _origins[value])
            {
                source.Edges.Add((target, via));
            }
        }

        private void Expose(IEnumerable<Variable> values, EscapeReason reason)
        {
            foreach (var value in values)
            {
                Expose(value, reason);
            }
        }

        private void Expose(Variable value, EscapeReason reason)
        {
            foreach (var origin in _origins[value])
            {
                Mark(origin, reason);
            }
        }

        private void Mark(Node node, EscapeReason reason)
        {
            if ((node.Reasons & reason) == reason)
            {
                return;
            }

            node.Reasons |= reason;
            _pending.Enqueue(node);
        }
    }
}