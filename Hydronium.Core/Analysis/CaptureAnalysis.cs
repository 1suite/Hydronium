using Hydronium.Core.Instructions;

namespace Hydronium.Core.Analysis;

/// <summary>
/// Program-wide lexical captures, following live closure constructions from the root.
/// A shared logical cell does not establish identity between dynamic closure environments.
/// </summary>
public sealed class CaptureAnalysis
{
    private readonly Dictionary<Cell, CellCapture> _cells = [];
    private readonly Dictionary<Closure, List<Cell>> _captured = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Closure, List<Instruction>> _callbacks = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Closure, bool> _escapes = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Variable> _values = [];

    private sealed class Accesses
    {
        public readonly List<LoadCellInstruction> Reads = [];
        public readonly List<SetCellInstruction> Writes = [];
    }

    internal CaptureAnalysis(AnalysisContext context)
    {
        var root = context.IR.RootClosure;
        var parents = new Dictionary<Closure, List<Closure>>(ReferenceEqualityComparer.Instance);
        var accesses = new Dictionary<Cell, Accesses>();
        var calls = new List<Instruction>();
        var pending = new Queue<Closure>();
        pending.Enqueue(root);
        parents.Add(root, []);

        // Cloning can introduce additional creation sites. Do not rely on read lists,
        // Upvalues or even the lexical tree to describe the current live instructions.
        while (pending.TryDequeue(out var closure))
        {
            foreach (var instruction in context.GetDefUse(closure).Instructions)
            {
                switch (instruction)
                {
                    case LoadClosureInstruction load:
                        if (parents.TryAdd(load.Value, []))
                        {
                            pending.Enqueue(load.Value);
                        }

                        parents[load.Value].Add(closure);
                        _escapes[load.Value] = _escapes.GetValueOrDefault(load.Value)
                            || context.GetEscapes(closure).MayEscape(load.Destination);
                        break;

                    case LoadCellInstruction read:
                        Access(read.Cell).Reads.Add(read);
                        break;

                    case SetCellInstruction write:
                        Access(write.Cell).Writes.Add(write);
                        break;

                    case ICallInstruction:
                        calls.Add(instruction);
                        break;
                }
            }
        }

        var cyclic = new Dictionary<BasicBlock, bool>();
        var cells = new List<Cell>();

        foreach (var (cell, uses) in accesses)
        {
            var carriers = Carriers(cell, uses, parents);

            if (carriers.Count == 0)
            {
                continue;
            }

            cells.Add(cell);

            foreach (var carrier in carriers)
            {
                if (!_captured.TryGetValue(carrier, out var slots))
                {
                    _captured.Add(carrier, slots = []);
                }

                slots.Add(cell);
            }

            // A loop-local initializer must be repeatable and able to reach every
            // other owner store. This excludes a pre-loop initialization but not
            // a last assignment on a break path. Missing initialization is unknown.
            var owner = cell.DeclaringClosure;
            var dominators = context.GetDominators(owner);
            var stores = uses.Writes.Select(write => write.Parent)
                .Where(block => ReferenceEquals(block.AssociatedClosure, owner)
                    && dominators.Dominates(owner.AssociatedBlock, block)).Distinct().ToArray();
            var perIteration = stores.Length == 0
                || stores.Any(block => CanRepeat(block) && stores.All(block.CanReach));
            _cells.Add(cell, new CellCapture(cell, uses.Reads, uses.Writes, carriers, carriers.Any(MayEscape),
                perIteration, !ReferenceEquals(owner, root) || parents[root].Count != 0));

            foreach (var write in uses.Writes)
            {
                Trace(context, write.Parent.AssociatedClosure, [write.Value], _values, null, accesses);
            }
        }

        Cells = cells.AsReadOnly();

        foreach (var site in calls)
        {
            var arguments = ((ICallInstruction)site).Arguments;

            if (arguments.Count != 0)
            {
                Trace(context, site.Parent.AssociatedClosure, arguments, [], site, accesses);
            }
        }

        Accesses Access(Cell cell)
        {
            if (!accesses.TryGetValue(cell, out var uses))
            {
                accesses.Add(cell, uses = new Accesses());
            }

            return uses;
        }

        bool CanRepeat(BasicBlock block)
        {
            if (!cyclic.TryGetValue(block, out var repeats))
            {
                repeats = block.Successors.Any(next => next.CanReach(block));
                cyclic.Add(block, repeats);
            }

            return repeats;
        }
    }

    /// <summary>
    /// Logical slots captured by at least one other closure, in first access order.
    /// </summary>
    public IReadOnlyList<Cell> Cells { get; }

    /// <summary>
    /// Facts for a slot from <see cref="Cells"/>.
    /// </summary>
    public CellCapture Get(Cell cell)
    {
        return _cells[cell];
    }

    /// <summary>
    /// Slots from enclosing scopes required by this closure or its descendants.
    /// </summary>
    public IReadOnlyList<Cell> GetCapturedCells(Closure closure)
    {
        return _captured.TryGetValue(closure, out var slots) ? slots.AsReadOnly() : [];
    }

    /// <summary>
    /// Whether both closures capture a common logical slot, not necessarily the same instance.
    /// </summary>
    public bool ShareLogicalCell(Closure first, Closure second)
    {
        return _captured.TryGetValue(first, out var left)
            && _captured.TryGetValue(second, out var right)
            && left.Any(right.Contains);
    }

    /// <summary>
    /// Whether the SSA value is stored into a captured slot, directly or through copies and phis.
    /// </summary>
    public bool IsCaptured(Variable value)
    {
        return _values.Contains(value);
    }

    /// <summary>
    /// Whether any construction may escape its creator. Unknown closures conservatively return true.
    /// </summary>
    public bool MayEscape(Closure closure)
    {
        return _escapes.GetValueOrDefault(closure, true);
    }

    /// <summary>
    /// Calls explicitly passed this closure as a possible callback, tracing copies, phis and logical cells.
    /// This does not resolve implicit arguments, table contents or call results. No site is not proof
    /// of non-escape or non-invocation.
    /// </summary>
    public IReadOnlyList<Instruction> GetCallbackSites(Closure closure)
    {
        return _callbacks.TryGetValue(closure, out var sites) ? sites.AsReadOnly() : [];
    }

    private static List<Closure> Carriers(Cell cell, Accesses uses, Dictionary<Closure, List<Closure>> parents)
    {
        // A factory that only constructs the reader still needs to carry the upvalue.
        // Stop at its owner, even when the owner is itself a nested closure.
        var result = new List<Closure>();
        var seen = new HashSet<Closure>(ReferenceEqualityComparer.Instance) { cell.DeclaringClosure };

        foreach (var access in uses.Reads.Cast<Instruction>().Concat(uses.Writes))
        {
            Add(access.Parent.AssociatedClosure);
        }

        for (var index = 0; index < result.Count; index++)
        {
            foreach (var parent in parents[result[index]])
            {
                Add(parent);
            }
        }

        return result;

        void Add(Closure closure)
        {
            if (seen.Add(closure))
            {
                result.Add(closure);
            }
        }
    }

    // Walk backward rather than trusting Variable read lists. A cell read produces a
    // new SSA value; only callback provenance continues through it to all possible writers.
    private void Trace(
        AnalysisContext context,
        Closure closure,
        List<Variable> inputs,
        HashSet<Variable> seen,
        Instruction? site,
        Dictionary<Cell, Accesses> accesses)
    {
        var pending = new Stack<(Closure Owner, Variable Value)>();

        foreach (var input in inputs)
        {
            pending.Push((closure, input));
        }

        while (pending.TryPop(out var item))
        {
            if (!seen.Add(item.Value))
            {
                continue;
            }

            var index = context.GetDefUse(item.Owner);
            var definition = index.Definition(item.Value);

            switch (definition)
            {
                case SetLocalInstruction or PhiInstruction or BinaryInstruction { Operator: Operator.And or Operator.Or }:
                    foreach (var input in index.Operands(definition))
                    {
                        pending.Push((item.Owner, input));
                    }

                    break;

                case LoadCellInstruction read when site is not null:
                    foreach (var store in accesses[read.Cell].Writes)
                    {
                        pending.Push((store.Parent.AssociatedClosure, store.Value));
                    }

                    break;

                case LoadClosureInstruction load when site is not null:
                    if (!_callbacks.TryGetValue(load.Value, out var sites))
                    {
                        _callbacks.Add(load.Value, sites = []);
                    }

                    if (sites.Count == 0 || !ReferenceEquals(sites[^1], site))
                    {
                        sites.Add(site);
                    }

                    break;
            }
        }
    }
}