using Hydronium.Core.Instructions;

using T = Hydronium.Core.Analysis.RuntimeTypes;

namespace Hydronium.Core.Analysis;

/// <summary>
/// Raw identity and storage overlap in one invocation of a closure, allowing different
/// loop iterations. No conclusions about metamethods, escape or other effects follow.
/// </summary>
public sealed class AliasAnalysis
{
    private readonly TypeAnalysis _types;
    private readonly DefUseAnalysis _facts;
    private readonly Dictionary<Variable, HashSet<Variable?>> _origins = [];
    private readonly HashSet<Variable> _fresh = [];
    private readonly HashSet<Variable> _stable = [];
    private readonly HashSet<Cell> _repeatedCells = new(ReferenceEqualityComparer.Instance);

    internal AliasAnalysis(AnalysisContext context, Closure closure)
    {
        _types = context.GetTypes(closure);
        _facts = context.GetDefUse(closure);

        var repeated = RepeatedBlocks(closure);
        var work = new Queue<(Variable Value, Variable? Origin)>();

        foreach (var instruction in _facts.Instructions)
        {
            var repeats = repeated.Contains(instruction.Parent);

            if (repeats
                && instruction is SetCellInstruction store
                && ReferenceEquals(store.Cell.DeclaringClosure, closure))
            {
                // A captured local declared in a loop body may have a new box each time.
                _repeatedCells.Add(store.Cell);
            }

            foreach (var value in _facts.Definitions(instruction))
            {
                _origins[value] = [];

                if (_types.MayCoerceCounter(value))
                {
                    work.Enqueue((value, null));
                }

                if (!repeats || instruction is LoadArgumentInstruction or LoadVariadicInstruction)
                {
                    _stable.Add(value);
                }

                if (instruction is NewTableInstruction
                    || context.TrustBuiltins
                        && instruction is FastCallInstruction { BuiltIn: BuiltIn.TableCreate } call
                        && call.Destinations[0] == value)
                {
                    _fresh.Add(value);
                }

                // Heap, global and cell loads and call results are opaque, not new objects.
                if (instruction is not (SetLocalInstruction or PhiInstruction))
                {
                    work.Enqueue((value, value));
                }
                else
                {
                    foreach (var input in _facts.Operands(instruction))
                    {
                        if (_facts.Definition(input) is null)
                        {
                            work.Enqueue((value, null));
                        }
                    }
                }
            }
        }

        // Each (value, origin) pair propagates once, even through cyclic phis. An
        // unseeded cycle is not evidence that a merge has no other alternatives.
        Propagate();

        foreach (var (value, origins) in _origins)
        {
            if (origins.Count == 0)
            {
                work.Enqueue((value, null));
            }
        }

        Propagate();

        void Propagate()
        {
            while (work.TryDequeue(out var pair))
            {
                if (!_origins[pair.Value].Add(pair.Origin))
                {
                    continue;
                }

                foreach (var use in _facts.Uses(pair.Value))
                {
                    if (use.Instruction is SetLocalInstruction or PhiInstruction)
                    {
                        work.Enqueue((_facts.Definitions(use.Instruction)[0], pair.Origin));
                    }
                }
            }
        }
    }

    /// <summary>
    /// Compares raw SSA values, not the result of Luau's equality operator. A repeated
    /// definition can denote different objects even when compared with itself.
    /// </summary>
    public AliasResult Compare(Variable left, Variable right)
    {
        if (!_origins.TryGetValue(left, out var a)
            || !_origins.TryGetValue(right, out var b))
        {
            return AliasResult.MayAlias;
        }

        if (a.Contains(null) || b.Contains(null))
        {
            return AliasResult.MayAlias;
        }

        if (Disjoint(_types.Get(left), _types.Get(right)))
        {
            return AliasResult.NoAlias;
        }

        // Copies of the same single execution of a phi agree even if the phi has
        // several possible origins. The converse (equal origin sets) is not true.
        if (a.Count > 1 && b.Count > 1)
        {
            var root = CopyRoot(left);

            if (_stable.Contains(root) && root == CopyRoot(right))
            {
                return AliasResult.MustAlias;
            }
        }

        AliasResult? result = null;

        foreach (var x in a)
        {
            foreach (var y in b)
            {
                // Both sets were checked for the unknown sentinel above.
                var pair = CompareOrigins(x!, y!);

                if (pair == AliasResult.MayAlias || result.HasValue && result != pair)
                {
                    return AliasResult.MayAlias;
                }

                result = pair;
            }
        }

        return result ?? AliasResult.MayAlias;
    }

    /// <summary>
    /// Compares raw slots or byte ranges. MustAlias requires identical extents, not just
    /// overlap. A global denotes a logical slot in the same environment; an environment
    /// change or a metamethod invocation must be accounted for separately by the caller.
    /// </summary>
    public AliasResult Compare(MemoryLocation left, MemoryLocation right)
    {
        return (left, right) switch
        {
            (MemoryLocation.Slot a, MemoryLocation.Slot b) when ReferenceEquals(a.Cell, b.Cell) =>
                _repeatedCells.Contains(a.Cell) ? AliasResult.MayAlias : AliasResult.MustAlias,
            (MemoryLocation.Binding a, MemoryLocation.Binding b) => CompareStrings(a.Name, b.Name),
            (MemoryLocation.Field a, MemoryLocation.Field b) => CompareFields(a, b),
            (MemoryLocation.Bytes a, MemoryLocation.Bytes b) => CompareBytes(a, b),
            // The global environment can be exposed as an ordinary table.
            (MemoryLocation.Binding, MemoryLocation.Field)
                or (MemoryLocation.Field, MemoryLocation.Binding) => AliasResult.MayAlias,
            _ when left == MemoryLocation.Unknown || right == MemoryLocation.Unknown => AliasResult.MayAlias,
            _ => AliasResult.NoAlias
        };
    }

    private AliasResult CompareFields(MemoryLocation.Field a, MemoryLocation.Field b)
    {
        var owners = Compare(a.Owner, b.Owner);
        var keys = Compare(a.Key, b.Key);

        return owners == AliasResult.NoAlias || keys == AliasResult.NoAlias
            ? AliasResult.NoAlias
            : owners == AliasResult.MustAlias ? keys : AliasResult.MayAlias;
    }

    private AliasResult CompareBytes(MemoryLocation.Bytes a, MemoryLocation.Bytes b)
    {
        if (a.End <= b.Start || b.End <= a.Start)
        {
            return AliasResult.NoAlias;
        }

        var owners = Compare(a.Owner, b.Owner);

        return owners == AliasResult.MustAlias && (a.Start != b.Start || a.End != b.End)
            ? AliasResult.MayAlias
            : owners;
    }

    private AliasResult CompareOrigins(Variable x, Variable y)
    {
        var a = _facts.Definition(x);
        var b = _facts.Definition(y);

        return (a, b) switch
        {
            (null or LoadNilInstruction or LoadNumberInstruction { Value: double.NaN }, _) => AliasResult.MayAlias,
            (_, null or LoadNilInstruction or LoadNumberInstruction { Value: double.NaN }) => AliasResult.MayAlias,
            _ when x == y && _stable.Contains(x) => AliasResult.MustAlias,
            _ when Disjoint(_types.Get(x), _types.Get(y)) => AliasResult.NoAlias,
            // Arguments existed before this invocation. Unlike arguments, even a captured
            // or global value could be a freshly allocated object published by this code.
            _ when x != y && _fresh.Contains(x) && _fresh.Contains(y) => AliasResult.NoAlias,
            (_, LoadArgumentInstruction or LoadVariadicInstruction) when _fresh.Contains(x) => AliasResult.NoAlias,
            (LoadArgumentInstruction or LoadVariadicInstruction, _) when _fresh.Contains(y) => AliasResult.NoAlias,
            (LoadStringInstruction l, LoadStringInstruction r) => CompareStrings(l.Value, r.Value),
            (LoadBooleanInstruction l, LoadBooleanInstruction r) => Exact(l.Value == r.Value),
            (LoadIntegerInstruction l, LoadIntegerInstruction r) => Exact(l.Value == r.Value),
            (LoadNumberInstruction l, LoadNumberInstruction r) => Exact(l.Value == r.Value),
            (LoadArgumentInstruction l, LoadArgumentInstruction r) when l.Index == r.Index => AliasResult.MustAlias,
            (LoadClosureInstruction l, LoadClosureInstruction r) when !ReferenceEquals(l.Value, r.Value) => AliasResult.NoAlias,
            _ => AliasResult.MayAlias
        };
    }

    private static AliasResult Exact(bool equal)
    {
        return equal ? AliasResult.MustAlias : AliasResult.NoAlias;
    }

    private static AliasResult CompareStrings(string a, string b)
    {
        if (a == b)
        {
            return AliasResult.MustAlias;
        }

        // Above the byte range, literal UTF-8 may coincide with escaped bytes.
        return a.Any(c => c > byte.MaxValue) || b.Any(c => c > byte.MaxValue)
            ? AliasResult.MayAlias
            : AliasResult.NoAlias;
    }

    private static bool Disjoint(T a, T b)
    {
        // Do not infer different keys from mixed numeric tags, or round int64 to double.
        const T numeric = T.Integer | T.Number;

        return a != T.None && b != T.None && (a & b) == 0 && ((a & numeric) == 0 || (b & numeric) == 0);
    }

    private Variable CopyRoot(Variable value)
    {
        // Only reached for a seeded merge, so a copy-only cycle cannot be on this path.
        while (_facts.Definition(value) is SetLocalInstruction copy)
        {
            value = _facts.Operands(copy)[0];
        }

        return value;
    }

    // Nontrivial strongly connected components and self edges cover irreducible loops
    // too. Iterative postorder avoids stack overflow on deeply nested input.
    private static HashSet<BasicBlock> RepeatedBlocks(Closure closure)
    {
        HashSet<BasicBlock> visited = [];
        Stack<BasicBlock> order = [];
        Stack<(BasicBlock Block, bool Finished)> work = [];

        foreach (var start in closure.Blocks)
        {
            work.Push((start, false));

            while (work.TryPop(out var item))
            {
                if (item.Finished)
                {
                    order.Push(item.Block);
                }
                else if (visited.Add(item.Block))
                {
                    work.Push((item.Block, true));

                    foreach (var next in item.Block.Successors)
                    {
                        work.Push((next, false));
                    }
                }
            }
        }

        HashSet<BasicBlock> repeated = [];
        Stack<BasicBlock> reverse = [];

        while (order.TryPop(out var root))
        {
            if (!visited.Remove(root))
            {
                continue;
            }

            reverse.Push(root);

            while (reverse.TryPop(out var block))
            {
                foreach (var previous in block.Predecessors)
                {
                    if (visited.Remove(previous))
                    {
                        repeated.Add(root);
                        repeated.Add(previous);
                        reverse.Push(previous);
                    }
                    else if (previous == block)
                    {
                        repeated.Add(block);
                    }
                }
            }
        }

        return repeated;
    }
}