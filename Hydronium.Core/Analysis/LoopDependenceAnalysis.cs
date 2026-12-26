using Hydronium.Core.Instructions;

namespace Hydronium.Core.Analysis;

/// <summary>
/// Natural-loop facts for one SSA closure. Dependences are possible, not mandatory:
/// neither a reachable header nor a backedge proves that two iterations execute.
/// Nonheaders have no facts. An outer loop includes its nested loops' accesses.
/// </summary>
public sealed class LoopDependenceAnalysis
{
    private readonly NaturalLoopAnalysis _loops;
    private readonly DominatorAnalysis _dominators;
    private readonly DefUseAnalysis _facts;
    private readonly SideEffectAnalysis _effects;
    private readonly TypeAnalysis _types;
    private readonly MemorySsaAnalysis _memory;
    private readonly Dictionary<BasicBlock, int> _order;
    private readonly Dictionary<BasicBlock, Lazy<LoopFacts>> _byHeader = [];

    private sealed class LoopFacts
    {
        public HashSet<Variable> Invariants { get; } = [];
        public List<LoopInduction> Inductions { get; } = [];
        public List<(PhiInstruction Phi, BasicBlock Latch, Variable Value)> Carried { get; } = [];
        public List<(BasicBlock Source, BasicBlock Target)> Exits { get; } = [];
    }

    internal LoopDependenceAnalysis(AnalysisContext context, Closure closure)
    {
        _loops = context.GetNaturalLoops(closure);
        _dominators = context.GetDominators(closure);
        _facts = context.GetDefUse(closure);
        _effects = context.GetEffects(closure);
        _types = context.GetTypes(closure);
        _memory = context.GetMemorySsa(closure);
        _order = _dominators.GetPreorder(closure).Index().ToDictionary(pair => pair.Item, pair => pair.Index);
        Headers = closure.Blocks.Where(_loops.IsHeader).ToList().AsReadOnly();

        foreach (var header in Headers)
        {
            _byHeader.Add(header, new Lazy<LoopFacts>(() => Analyze(header)));
        }
    }

    /// <summary>
    /// Reachable natural-loop headers in closure block order.
    /// </summary>
    public IReadOnlyList<BasicBlock> Headers { get; }

    /// <summary>
    /// Blocks branching back to this header, including continue edges targeting it directly.
    /// </summary>
    public IReadOnlyList<BasicBlock> GetLatches(BasicBlock header)
    {
        return _loops.GetLatches(header).ToList().AsReadOnly();
    }

    /// <summary>
    /// Dominance backedges to this header, not those to nested headers.
    /// </summary>
    public IReadOnlyList<(BasicBlock Latch, BasicBlock Header)> GetBackEdges(BasicBlock header)
    {
        return _loops.GetLatches(header).Select(latch => (latch, header)).ToList().AsReadOnly();
    }

    /// <summary>
    /// Edges leaving the natural body, including failed entry tests and paths to break-only blocks.
    /// </summary>
    public IReadOnlyList<(BasicBlock Source, BasicBlock Target)> GetExits(BasicBlock header)
    {
        return _byHeader.TryGetValue(header, out var loop)
            ? loop.Value.Exits.AsReadOnly()
            : [];
    }

    /// <summary>
    /// Backedge operands of the header phis, including unchanged values on skipped updates.
    /// </summary>
    public IReadOnlyList<(PhiInstruction Phi, BasicBlock Latch, Variable Value)> GetCarriedSsa(BasicBlock header)
    {
        return _byHeader.TryGetValue(header, out var loop)
            ? loop.Value.Carried.AsReadOnly()
            : [];
    }

    /// <summary>
    /// Proven numeric recurrences in header phi order.
    /// </summary>
    public IReadOnlyList<LoopInduction> GetInductions(BasicBlock header)
    {
        return _byHeader.TryGetValue(header, out var loop)
            ? loop.Value.Inductions.AsReadOnly()
            : [];
    }

    /// <summary>
    /// Finds a recurrence for the exact header phi result, not a derived expression.
    /// </summary>
    public bool TryGetInduction(BasicBlock header, Variable counter, out LoopInduction induction)
    {
        foreach (var candidate in GetInductions(header))
        {
            if (candidate.Counter == counter)
            {
                induction = candidate;
                return true;
            }
        }

        induction = default;
        return false;
    }

    /// <summary>
    /// Whether a value stays the same whenever evaluated within one invocation of this loop.
    /// A stable reference does not imply stable contents, availability at entry or safe motion.
    /// </summary>
    public bool IsInvariant(BasicBlock header, Variable value)
    {
        return _byHeader.TryGetValue(header, out var loop) && IsInvariant(header, loop.Value, value);
    }

    private bool IsInvariant(BasicBlock header, LoopFacts loop, Variable value)
    {
        return loop.Invariants.Contains(value)
            || _facts.Definition(value) is { } definition
                && definition.Parent != header
                && _dominators.Dominates(definition.Parent, header);
    }

    /// <summary>
    /// Streams possible conflicts from one iteration to a later one, including an instruction
    /// conflicting with itself. No feasibility or intervening-kill proof is implied. Memory SSA
    /// supplies alias filtering for complete accesses, including unknown calls and metamethods.
    /// Only linear scratch space is needed even when every pair conflicts.
    /// </summary>
    public IEnumerable<(Instruction Source, Instruction Target, LoopMemoryDependenceKind Kind)> GetCarriedMemory(
        BasicBlock header)
    {
        if (!_loops.IsHeader(header))
        {
            yield break;
        }

        var body = _loops.GetBody(header);

        bool Inside(Instruction instruction)
        {
            return body.Contains(instruction.Parent) && _dominators.Dominates(header, instruction.Parent);
        }

        var writes = _memory.Definitions.Where(Inside).ToList();

        if (writes.Count == 0)
        {
            yield break;
        }

        var reads = _memory.Uses.Where(Inside).ToList();

        foreach (var write in writes)
        {
            // A new table's initialization may feed a later access via a carried reference,
            // but no earlier access can touch the not-yet-allocated instance.
            foreach (var read in reads)
            {
                if (_memory.MayClobber(write, read))
                {
                    yield return (write, read, LoopMemoryDependenceKind.WriteRead);

                    if (write is not NewTableInstruction)
                    {
                        yield return (read, write, LoopMemoryDependenceKind.ReadWrite);
                    }
                }
            }

            foreach (var later in writes)
            {
                if (later is not NewTableInstruction && _memory.MayClobber(write, later))
                {
                    yield return (write, later, LoopMemoryDependenceKind.WriteWrite);
                }
            }
        }
    }

    private LoopFacts Analyze(BasicBlock header)
    {
        var loop = new LoopFacts();
        var body = _loops.GetBody(header);

        // In valid SSA every non-phi operand precedes its consumer in dominator order.
        // A branch-dependent merge is not invariant just because both inputs are.
        foreach (var block in body
            .Where(block => _dominators.Dominates(header, block))
            .OrderBy(block => _order[block]))
        {
            foreach (var target in block.Successors
                .Where(target => !body.Contains(target))
                .OrderBy(target => _order[target]))
            {
                loop.Exits.Add((block, target));
            }

            foreach (var instruction in block.LiveInstructions)
            {
                if (instruction is IAssignationInstruction result and not PhiInstruction
                    && _effects.Get(instruction) == Effects.None
                    && _facts.Operands(instruction).All(value => IsInvariant(header, loop, value)))
                {
                    loop.Invariants.Add(result.Destination);
                }
            }
        }

        var latches = _loops.GetLatches(header).ToHashSet();

        foreach (var phi in header.LiveInstructions.OfType<PhiInstruction>())
        {
            foreach (var candidate in phi.Candidates)
            {
                if (latches.Contains(candidate.Predecessor))
                {
                    loop.Carried.Add((phi, candidate.Predecessor, candidate.Value));
                }
            }

            if (FindInduction(header, loop, phi, latches) is { } induction)
            {
                loop.Inductions.Add(induction);
            }
        }

        return loop;
    }

    private LoopInduction? FindInduction(
        BasicBlock header,
        LoopFacts loop,
        PhiInstruction phi,
        HashSet<BasicBlock> latches)
    {
        if (_types.Get(phi.Destination) != RuntimeTypes.Number || phi.Candidates.Count != header.Predecessors.Count)
        {
            return null;
        }

        Variable? initial = null;
        BinaryInstruction? update = null;
        HashSet<BasicBlock> seen = [];

        foreach (var candidate in phi.Candidates)
        {
            var from = candidate.Predecessor;

            if (!header.Predecessors.Contains(from) || !seen.Add(from))
            {
                return null;
            }

            if (!latches.Contains(from))
            {
                if (initial is not null || !IsInvariant(header, loop, candidate.Value))
                {
                    return null;
                }

                initial = candidate.Value;
                continue;
            }

            // Reject conditional updates (including latch merges), held counters and
            // latches carrying different updates, even if one of them looks canonical.
            if (_facts.Definition(CopyRoot(candidate.Value)) is not BinaryInstruction binary
                || update is not null && update != binary || !_loops.GetBody(header).Contains(binary.Parent)
                || !_dominators.Dominates(binary.Parent, from))
            {
                return null;
            }

            update = binary;
        }

        if (initial is null || update is null || update.Operator is not (Operator.Plus or Operator.Minus)
            || _effects.Get(update) != Effects.None || _types.Get(initial) != RuntimeTypes.Number)
        {
            return null;
        }

        var step = CopyRoot(update.Left) == phi.Destination
            ? update.Right
            : update.Operator == Operator.Plus && CopyRoot(update.Right) == phi.Destination
                ? update.Left
                : null;

        return step is not null && _types.Get(step) == RuntimeTypes.Number && IsInvariant(header, loop, step)
            ? new LoopInduction(phi, initial, step, update)
            : null;
    }

    private Variable CopyRoot(Variable value)
    {
        // A numeric-for latch can forward its only input through a phi. Never unwrap a
        // multi-input merge: it may select a skipped update on a continue edge.
        for (var remaining = _facts.Instructions.Count; remaining > 0; remaining--)
        {
            switch (_facts.Definition(value))
            {
                case SetLocalInstruction copy:
                    value = copy.Source;
                    break;

                case PhiInstruction { Candidates: [var input] } phi
                    when phi.Parent.Predecessors.Count == 1 && phi.Parent.Predecessors.Contains(input.Predecessor):
                    value = input.Value;
                    break;

                default:
                    return value;
            }
        }

        return value;
    }
}