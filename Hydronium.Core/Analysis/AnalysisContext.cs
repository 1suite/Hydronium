namespace Hydronium.Core.Analysis;

// The one place analyses are built and cached per program. Derived signals are
// dropped when a pass reports its closure changed: the cache is only ever
// dropped, never repaired, since everything here is a pure function of the IR.
/// <summary>
/// Per-program cache of analyses, including the call graph and the execution cost model.
/// </summary>
public sealed class AnalysisContext
{
    private readonly Dictionary<Closure, DominatorAnalysis> _dominators = [];
    private readonly Dictionary<Closure, PostDominatorAnalysis> _postDominators = [];
    private readonly Dictionary<Closure, NaturalLoopAnalysis> _naturalLoops = [];
    private readonly Dictionary<Closure, LoopNestingAnalysis> _loopNesting = [];

    // Program-wide analyses are rebuilt whenever the generation moves, which is
    // what invalidation does; there is no separate flag to keep in sync.
    private CallGraphAnalysis? _callGraph;
    private int _callGraphGeneration = -1;
    private ExecutionCostModel? _cost;
    private int _costGeneration = -1;

    /// <summary>
    /// Creates a context for <paramref name="ir"/>.
    /// </summary>
    /// <param name="ir">The program the analyses describe.</param>
    /// <param name="weights">The weights of the cost model, or null for <see cref="CostWeights.Default"/>.</param>
    public AnalysisContext(LuauIR ir, CostWeights? weights = null)
    {
        IR = ir;
        Weights = weights ?? CostWeights.Default;
        Weights.Validate();
    }

    /// <summary>
    /// The program being analyzed.
    /// </summary>
    public LuauIR IR { get; }

    /// <summary>
    /// The weights the cost model is built with.
    /// </summary>
    public CostWeights Weights { get; }

    /// <summary>
    /// How many times the cache has been invalidated, for diagnostics and tests.
    /// </summary>
    public int Generation { get; private set; }

    /// <summary>
    /// The program-wide call graph.
    /// </summary>
    public CallGraphAnalysis CallGraph => ResolveCallGraph();

    /// <summary>
    /// The graded execution cost model over the cached analyses.
    /// </summary>
    public ExecutionCostModel Cost => ResolveCost();

    /// <summary>
    /// The dominator tree of <paramref name="closure"/>.
    /// </summary>
    /// <param name="closure">The closure to analyze.</param>
    /// <returns>The closure's dominator analysis.</returns>
    public DominatorAnalysis GetDominators(Closure closure)
    {
        if (!_dominators.TryGetValue(closure, out var dominators))
        {
            dominators = new DominatorAnalysis(closure);
            _dominators[closure] = dominators;
        }

        return dominators;
    }

    /// <summary>
    /// The post-dominator tree of <paramref name="closure"/>.
    /// </summary>
    /// <param name="closure">The closure to analyze.</param>
    /// <returns>The closure's post-dominator analysis.</returns>
    public PostDominatorAnalysis GetPostDominators(Closure closure)
    {
        if (!_postDominators.TryGetValue(closure, out var postDominators))
        {
            postDominators = new PostDominatorAnalysis(closure);
            _postDominators[closure] = postDominators;
        }

        return postDominators;
    }

    /// <summary>
    /// The natural loops of <paramref name="closure"/>.
    /// </summary>
    /// <param name="closure">The closure to analyze.</param>
    /// <returns>The closure's natural loop analysis.</returns>
    public NaturalLoopAnalysis GetNaturalLoops(Closure closure)
    {
        if (!_naturalLoops.TryGetValue(closure, out var loops))
        {
            loops = new NaturalLoopAnalysis(closure);
            _naturalLoops[closure] = loops;
        }

        return loops;
    }

    /// <summary>
    /// The loop-nesting depths of <paramref name="closure"/>.
    /// </summary>
    /// <param name="closure">The closure to analyze.</param>
    /// <returns>The closure's loop nesting analysis.</returns>
    public LoopNestingAnalysis GetLoopNesting(Closure closure)
    {
        if (!_loopNesting.TryGetValue(closure, out var nesting))
        {
            nesting = new LoopNestingAnalysis(closure);
            _loopNesting[closure] = nesting;
        }

        return nesting;
    }

    private CallGraphAnalysis ResolveCallGraph()
    {
        if (_callGraph is null || _callGraphGeneration != Generation)
        {
            _callGraph = new CallGraphAnalysis(IR.RootClosure);
            _callGraphGeneration = Generation;
        }

        return _callGraph;
    }

    private ExecutionCostModel ResolveCost()
    {
        if (_cost is null || _costGeneration != Generation)
        {
            _cost = new ExecutionCostModel(this, Weights);
            _costGeneration = Generation;
        }

        return _cost;
    }

    /// <summary>
    /// Drops everything derived from <paramref name="closure"/> after a pass changed it.
    /// </summary>
    /// <param name="closure">The closure that changed.</param>
    public void Invalidate(Closure closure)
    {
        _dominators.Remove(closure);
        _postDominators.Remove(closure);
        _naturalLoops.Remove(closure);
        _loopNesting.Remove(closure);

        // The call graph spans the whole program, so any change can move an edge
        // or a block's frequency, and every closure's score can move with it.
        // Per-closure analyses of the other closures are still valid.
        Generation++;
    }

    /// <summary>
    /// Drops every cached analysis, for changes that add or remove closures or blocks.
    /// </summary>
    public void InvalidateAll()
    {
        _dominators.Clear();
        _postDominators.Clear();
        _naturalLoops.Clear();
        _loopNesting.Clear();
        Generation++;
    }
}