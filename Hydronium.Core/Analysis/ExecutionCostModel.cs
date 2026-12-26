using Hydronium.Core.Instructions;

namespace Hydronium.Core.Analysis;

// The single place execution cost is estimated: block frequencies from loop
// nesting and dominance, closure costs amplified by caller heat. The signal is
// policy-free: what a consumer does with it stays with that consumer.
/// <summary>
/// Graded execution-cost estimate per block and per closure, from loop nesting, dominance and the call graph.
/// </summary>
public sealed class ExecutionCostModel
{
    /// <summary>
    /// Version of the cost formula. Bump it whenever the formula or the meaning of a field changes.
    /// </summary>
    public const int Version = 1;

    private const double FixpointEpsilon = 1e-9;

    private readonly AnalysisContext _context;
    private readonly Dictionary<BasicBlock, BlockCost> _blockCosts = [];
    private readonly Dictionary<Closure, double> _localCosts = [];
    private readonly Dictionary<Closure, int> _closureIndex = [];
    private List<Closure>? _closures;
    private double[]? _callerHeat;
    private double[]? _indirectShare;

    /// <summary>
    /// Creates a cost model over the analyses cached in <paramref name="context"/>.
    /// </summary>
    /// <param name="context">The analysis context to read blocks, loops and the call graph from.</param>
    /// <param name="weights">The weights to use, or null for <see cref="CostWeights.Default"/>.</param>
    /// <exception cref="ArgumentException">The weights' grade thresholds are invalid.</exception>
    public ExecutionCostModel(AnalysisContext context, CostWeights? weights = null)
    {
        Weights = weights ?? CostWeights.Default;
        Weights.Validate();
        _context = context;
    }

    /// <summary>
    /// The weights this model was built with.
    /// </summary>
    public CostWeights Weights { get; }

    /// <summary>
    /// Total weighted cost of a closure's own blocks, ignoring its callers.
    /// </summary>
    /// <param name="closure">The closure to cost.</param>
    /// <param name="weights">The weights to use, or null for <see cref="CostWeights.Default"/>.</param>
    /// <returns>The weighted cost of <paramref name="closure"/>'s body.</returns>
    public static double GetLocalCost(Closure closure, CostWeights? weights = null)
    {
        var effective = weights ?? CostWeights.Default;
        effective.Validate();

        return SumBlockCosts(
            closure,
            effective,
            new NaturalLoopAnalysis(closure),
            new PostDominatorAnalysis(closure));
    }

    /// <summary>
    /// The estimate for one block.
    /// </summary>
    /// <param name="block">The block to cost.</param>
    /// <returns>The block's estimate.</returns>
    public BlockCost GetBlockCost(BasicBlock block)
    {
        if (_blockCosts.TryGetValue(block, out var cached))
        {
            return cached;
        }

        var closure = block.AssociatedClosure;
        var estimate = ComputeBlockCost(
            block,
            Weights,
            _context.GetNaturalLoops(closure),
            _context.GetPostDominators(closure),
            closure.AssociatedBlock);

        _blockCosts[block] = estimate;

        return estimate;
    }

    /// <summary>
    /// Total weighted cost of a closure's own blocks, ignoring its callers, using this model's analyses.
    /// </summary>
    /// <param name="closure">The closure to cost.</param>
    /// <returns>The weighted cost of <paramref name="closure"/>'s body.</returns>
    public double GetLocalCost(Closure closure)
    {
        if (_localCosts.TryGetValue(closure, out var cached))
        {
            return cached;
        }

        var total = 0.0;

        // Blocks are snapshotted: computing post-dominators registers a virtual
        // exit block in the closure and unregisters it again.
        foreach (var block in closure.Blocks.ToList())
        {
            total += GetBlockCost(block).Value;
        }

        _localCosts[closure] = total;

        return total;
    }

    /// <summary>
    /// The estimate for one closure, including the heat it inherits from its callers.
    /// </summary>
    /// <param name="closure">The closure to cost.</param>
    /// <returns>The closure's estimate.</returns>
    public ClosureCost GetClosureCost(Closure closure)
    {
        EnsureProgramHeat();

        var local = GetLocalCost(closure);
        var graph = _context.CallGraph;

        if (!_closureIndex.TryGetValue(closure, out var index))
        {
            // Not reachable from the root: nothing can be said about its callers.
            return new ClosureCost(
                Version,
                Weights.GetGrade(local),
                local,
                local,
                0,
                0,
                0,
                graph.GetUnresolvedSiteCount(closure));
        }

        var callerHeat = _callerHeat![index];
        var indirectShare = _indirectShare![index];
        var amplification = Math.Min(
            1 + (Weights.CallerHeatWeight * Math.Max(callerHeat - 1, 0)) + (Weights.IndirectHeatWeight * indirectShare),
            Weights.MaxAmplification);
        var score = local * amplification;

        return new ClosureCost(
            Version,
            Weights.GetGrade(score),
            score,
            local,
            callerHeat,
            indirectShare,
            graph.GetFanIn(closure),
            graph.GetUnresolvedSiteCount(closure));
    }

    // Sums the weighted block costs of a closure with the analyses a caller
    // already has, so the inliner and the context share one formula.
    private static double SumBlockCosts(
        Closure closure,
        CostWeights weights,
        NaturalLoopAnalysis loops,
        PostDominatorAnalysis postDominators)
    {
        var entry = closure.AssociatedBlock;
        var total = 0.0;

        foreach (var block in closure.Blocks)
        {
            total += ComputeBlockCost(block, weights, loops, postDominators, entry).Value;
        }

        return total;
    }

    private static BlockCost ComputeBlockCost(
        BasicBlock block,
        CostWeights weights,
        NaturalLoopAnalysis loops,
        PostDominatorAnalysis postDominators,
        BasicBlock entry)
    {
        var alwaysExecuted = postDominators.PostDominates(block, entry);
        var nestingDepth = 0;
        var frequency = 1.0;

        foreach (var header in loops.Headers)
        {
            if (!loops.GetBody(header).Contains(block))
            {
                continue;
            }

            nestingDepth++;
            frequency *= GetLoopMultiplier(header, weights);
        }

        frequency *= alwaysExecuted ? weights.AlwaysExecutedWeight : weights.GuardedWeight;

        var cost = block.LiveInstructions.Sum(instruction => (double)instruction.Cost);

        return new BlockCost(
            Version,
            weights.GetGrade(frequency * cost),
            frequency,
            cost,
            nestingDepth,
            alwaysExecuted);
    }

    // A loop the unroller left behind either runs more than MaxTripCount times or
    // has bounds that are not constant, so it is weighted by its known count when
    // there is one and by the unknown-count default otherwise. A zero step means
    // an endless loop, which is capped rather than treated as infinite.
    private static double GetLoopMultiplier(BasicBlock header, CostWeights weights)
    {
        return !weights.UseTripCounts
            ? weights.DefaultLoopMultiplier
            : !LoopTripCount.TryGet(header, out var tripCount)
            ? Math.Clamp(weights.UnknownTripCount, 1, weights.MaxTripCount)
            : tripCount < 0 ? weights.MaxTripCount : Math.Clamp(tripCount, 0, weights.MaxTripCount);
    }

    // Heat is propagated as "how many times is this closure entered, relative to
    // the program running once". Every closure starts at one entry, and each hop
    // multiplies the callers' heat by the frequency of the calling block, so a
    // closure called inside a loop is as hot as that loop is. Cycles cannot run
    // away because propagation stops after MaxPropagationHops.
    private void EnsureProgramHeat()
    {
        if (_callerHeat is not null)
        {
            return;
        }

        var graph = _context.CallGraph;
        _closures = [.. graph.Closures];

        for (var index = 0; index < _closures.Count; index++)
        {
            _closureIndex[_closures[index]] = index;
        }

        var heat = new double[_closures.Count];
        Array.Fill(heat, 1);

        var resolvedSites = graph.CallSites.Where(site => site.IsResolved).ToList();

        for (var hop = 0; hop < Weights.MaxPropagationHops; hop++)
        {
            var next = new double[_closures.Count];
            var delta = 0.0;

            // The root is entered exactly once per run of the program.
            if (_closureIndex.TryGetValue(_context.IR.RootClosure, out var rootIndex))
            {
                next[rootIndex] = 1;
            }

            foreach (var site in resolvedSites)
            {
                if (!_closureIndex.TryGetValue(site.Caller, out var callerIndex)
                    || !_closureIndex.TryGetValue(site.Callee!, out var calleeIndex))
                {
                    continue;
                }

                var contribution = GetBlockCost(site.Block).Frequency * heat[callerIndex];

                if (site.Caller == site.Callee)
                {
                    contribution *= Weights.RecursionDamping;
                }

                next[calleeIndex] += contribution;
            }

            for (var index = 0; index < next.Length; index++)
            {
                delta = Math.Max(delta, Math.Abs(next[index] - heat[index]));
            }

            heat = next;

            if (delta < FixpointEpsilon)
            {
                break;
            }
        }

        var indirect = new double[_closures.Count];
        var addressTaken = graph.AddressTakenClosures;

        // An unresolved call could target any closure whose address escaped, so
        // its heat is spread evenly over them instead of being dropped.
        foreach (var site in graph.CallSites.Where(
            site => !site.IsResolved && site.Kind is not CallSiteKind.Builtin))
        {
            if (!_closureIndex.TryGetValue(site.Caller, out var callerIndex) || addressTaken.Count is 0)
            {
                continue;
            }

            var share = (GetBlockCost(site.Block).Frequency * heat[callerIndex]) / addressTaken.Count;

            foreach (var target in addressTaken)
            {
                if (_closureIndex.TryGetValue(target, out var targetIndex))
                {
                    indirect[targetIndex] += share;
                }
            }
        }

        for (var index = 0; index < heat.Length; index++)
        {
            // A closure nothing resolves a call to is still entered at least once
            // by something this analysis cannot see, such as a callback.
            heat[index] = Math.Max(heat[index], 1) * GetFanInMultiplier(graph.GetFanIn(_closures[index]));
        }

        _callerHeat = heat;
        _indirectShare = indirect;
    }

    // Several call sites are several reasons for a closure to be worth its cost,
    // but the boost is capped so one heavily shared helper cannot drown the rest.
    private double GetFanInMultiplier(int fanIn)
    {
        return fanIn <= 1 ? 1 : Math.Min(1 + (Weights.FanInStep * (fanIn - 1)), Weights.FanInCap);
    }
}