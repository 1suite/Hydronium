using Hydronium.Core.Instructions;

namespace Hydronium.Core.Analysis;

/// <summary>
/// Exact-integer scalar evolution for canonical numeric for loops. A proof is relative
/// to reaching the header from outside the loop, not a guarantee of reachability.
/// </summary>
public sealed class ScalarEvolutionAnalysis
{
    private const long Limit = 1L << 53;
    private readonly Dictionary<BasicBlock, Lazy<Facts?>> _loops = [];
    private readonly NumericRangeAnalysis _ranges;
    private readonly LoopDependenceAnalysis _dependencies;
    private readonly SideEffectAnalysis _effects;
    private readonly NaturalLoopAnalysis _natural;
    private readonly Dictionary<BasicBlock, int> _order;

    private sealed record Facts(long Count)
    {
        public Dictionary<Variable, AffineRecurrence> Expressions { get; } = [];
    }

    internal ScalarEvolutionAnalysis(AnalysisContext context, Closure closure)
    {
        _ranges = context.GetRanges(closure);
        _dependencies = context.GetLoopDependences(closure);
        _effects = context.GetEffects(closure);
        _natural = context.GetNaturalLoops(closure);
        _order = context
            .GetDominators(closure)
            .GetPreorder(closure)
            .Index()
            .ToDictionary(pair => pair.Item, pair => pair.Index);

        foreach (var header in _dependencies.Headers)
        {
            _loops.Add(header, new Lazy<Facts?>(() => Analyze(header)));
        }
    }

    /// <summary>
    /// Proves the number of body entries, including zero, or returns false.
    /// </summary>
    public bool TryGetTripCount(BasicBlock header, out long count)
    {
        var facts = _loops.GetValueOrDefault(header)?.Value;
        count = facts?.Count ?? 0;
        return facts is not null;
    }

    /// <summary>
    /// Proves an affine expression on body iterations only. No facts for zero trips.
    /// </summary>
    public bool TryGetAffine(BasicBlock header, Variable value, out AffineRecurrence recurrence)
    {
        recurrence = default;
        return _loops.TryGetValue(header, out var loop) && loop.Value is { } facts
            && facts.Expressions.TryGetValue(value, out recurrence);
    }

    private long? Constant(Variable value)
    {
        var range = _ranges.Get(value);

        return range.IsExactInteger && range.TryGetConstant(out var number) ? (long)number : null;
    }

    private Facts? Analyze(BasicBlock header)
    {
        if (header.LiveInstructions.LastOrDefault() is not NumericForLoopInstruction loop
            || !_dependencies.TryGetInduction(header, loop.Counter, out var counter)
            || Constant(counter.Initial) is not long start || Constant(loop.Limit) is not long end
            || Constant(loop.Step) is not long step || step == 0 || Constant(counter.Step) != (counter.Subtract
                ? -step
                : step)
            || _dependencies.GetExits(header) is not [(var source, var target)] || source != header || target != loop.Exit)
        {
            return null;
        }

        var body = _natural.GetBody(header);

        if (!body.Contains(loop.Body) || !MustCompleteIteration(header, body))
        {
            return null;
        }

        long count = (step > 0 ? end < start : end > start) ? 0 : (end - start) / step + 1;

        // Check the mathematical exit value *before* rounding. In particular 2^53 + 1 stalls.
        if (!Exact(start + (Int128)step * count))
        {
            return null;
        }

        var facts = new Facts(count);

        if (count == 0)
        {
            return facts;
        }

        foreach (var induction in _dependencies.GetInductions(header))
        {
            if (Constant(induction.Initial) is long initial && Constant(induction.Step) is long delta)
            {
                Record(induction.Counter, initial, induction.Subtract ? -delta : delta);
            }
        }

        foreach (var block in body.OrderBy(block => _order[block]))
        {
            foreach (var instruction in block.LiveInstructions)
            {
                if (instruction is SetLocalInstruction copy && Resolve(copy.Source) is { } value)
                {
                    facts.Expressions[copy.Destination] = value;
                }

                if (instruction is not BinaryInstruction binary
                    || Resolve(binary.Left) is not { } x
                    || Resolve(binary.Right) is not { } y)
                {
                    continue;
                }

                switch (binary.Operator)
                {
                    case Operator.Plus:
                        Record(binary.Destination, x.Start + y.Start, x.Step + y.Step);
                        break;

                    case Operator.Minus:
                        Record(binary.Destination, x.Start - y.Start, x.Step - y.Step);
                        break;

                    case Operator.Multiply when x.Step == 0 || y.Step == 0:
                        Record(
                            binary.Destination,
                            (Int128)x.Start * y.Start,
                            (Int128)x.Start * y.Step + (Int128)y.Start * x.Step);
                        break;
                }
            }
        }

        return facts;

        AffineRecurrence? Resolve(Variable value)
        {
            return facts.Expressions.TryGetValue(value, out var expression)
                ? expression
                : Constant(value) is long k
                    ? new AffineRecurrence(k, 0, k, k)
                    : null;
        }

        void Record(Variable value, Int128 first, Int128 delta)
        {
            // Linear extrema occur at endpoints. Bound delta before the product to avoid Int128 overflow.
            if (!Exact(first) || !Exact(delta))
            {
                return;
            }

            var last = first + delta * (count - 1);

            if (Exact(last))
            {
                facts.Expressions[value] = new AffineRecurrence((long)first, (long)delta,
                    Math.Min((long)first, (long)last), Math.Max((long)first, (long)last));
            }
        }
    }

    private static bool Exact(Int128 value)
    {
        return value >= -Limit && value <= Limit;
    }

    // Removing the latch edges must leave a DAG: an internal cycle might never return.
    private bool MustCompleteIteration(BasicBlock header, IReadOnlySet<BasicBlock> body)
    {
        var incoming = new Dictionary<BasicBlock, int>();
        var ready = new Queue<BasicBlock>();

        foreach (var block in body)
        {
            if (!_order.ContainsKey(block) || block.Successors.Count == 0
                || (_effects.Get(block) & (Effects.Throw | Effects.Yield | Effects.Call | Effects.InvokeUserCode)) != 0)
            {
                return false;
            }

            incoming[block] = block == header ? 0 : block.Predecessors.Count(body.Contains);

            if (incoming[block] == 0)
            {
                ready.Enqueue(block);
            }
        }

        var visited = 0;

        while (ready.TryDequeue(out var block))
        {
            visited++;

            foreach (var successor in block.Successors)
            {
                if (successor != header && body.Contains(successor) && --incoming[successor] == 0)
                {
                    ready.Enqueue(successor);
                }
            }
        }

        return visited == body.Count;
    }
}