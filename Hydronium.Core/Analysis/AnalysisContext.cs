namespace Hydronium.Core.Analysis;

// The one place analyses are built and cached per program. Derived signals are
// dropped when a pass reports its closure changed: the cache is only ever
// dropped, never repaired, since everything here is a pure function of the IR.
/// <summary>
/// Per-program cache of analyses, including the call graph and the execution cost model.
/// </summary>
public sealed class AnalysisContext
{
    private readonly object _gate = new();
    private Dictionary<(Type Analysis, Closure Target), object>? _semantic;

    private sealed class CacheKeyComparer : IEqualityComparer<(Type Analysis, Closure Target)>
    {
        public bool Equals((Type Analysis, Closure Target) x, (Type Analysis, Closure Target) y)
        {
            return x.Analysis == y.Analysis && ReferenceEquals(x.Target, y.Target);
        }

        public int GetHashCode((Type Analysis, Closure Target) key)
        {
            return HashCode.Combine(
                key.Analysis,
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(key.Target));
        }
    }

    private T GetLocal<T>(Closure closure, Func<AnalysisContext, Closure, T> build) where T : class
    {
        lock (_gate)
        {
            _semantic ??= new(new CacheKeyComparer());

            var key = (typeof(T), closure);

            if (!_semantic.TryGetValue(key, out var result))
            {
                result = build(this, closure);
                _semantic.Add(key, result);
            }

            return (T)result;
        }
    }

    private readonly Dictionary<Closure, DominatorAnalysis> _dominators = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Closure, PostDominatorAnalysis> _postDominators = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Closure, NaturalLoopAnalysis> _naturalLoops = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Closure, LoopNestingAnalysis> _loopNesting = new(ReferenceEqualityComparer.Instance);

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
        : this(ir, weights, false)
    {
    }

    /// <summary>
    /// Creates a context with an explicit trust contract for builtin calls.
    /// Ordinary calls and global reads remain untrusted.
    /// </summary>
    /// <param name="ir">The program the analyses describe.</param>
    /// <param name="weights">The cost model weights, or null for <see cref="CostWeights.Default"/>.</param>
    /// <param name="trustBuiltins">
    /// Set to true only if every FastCall resolves to the original Luau builtin and looking it up
    /// cannot invoke user code or fail.
    /// </param>
    public AnalysisContext(LuauIR ir, CostWeights? weights, bool trustBuiltins)
    {
        TrustBuiltins = trustBuiltins;
        IR = ir;
        Weights = weights ?? CostWeights.Default;
        Weights.Validate();
    }

    /// <summary>
    /// Whether the caller guarantees immutable FastCall bindings.
    /// </summary>
    public bool TrustBuiltins { get; }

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
        lock (_gate)
        {
            if (!_dominators.TryGetValue(closure, out var dominators))
            {
                dominators = new DominatorAnalysis(closure);
                _dominators[closure] = dominators;
            }

            return dominators;
        }
    }

    /// <summary>
    /// The post-dominator tree of <paramref name="closure"/>.
    /// </summary>
    /// <param name="closure">The closure to analyze.</param>
    /// <returns>The closure's post-dominator analysis.</returns>
    public PostDominatorAnalysis GetPostDominators(Closure closure)
    {
        lock (_gate)
        {
            if (!_postDominators.TryGetValue(closure, out var postDominators))
            {
                postDominators = new PostDominatorAnalysis(closure);
                _postDominators[closure] = postDominators;
            }

            return postDominators;
        }
    }

    /// <summary>
    /// The natural loops of <paramref name="closure"/>.
    /// </summary>
    /// <param name="closure">The closure to analyze.</param>
    /// <returns>The closure's natural loop analysis.</returns>
    public NaturalLoopAnalysis GetNaturalLoops(Closure closure)
    {
        lock (_gate)
        {
            if (!_naturalLoops.TryGetValue(closure, out var loops))
            {
                loops = new NaturalLoopAnalysis(closure, GetDominators(closure));
                _naturalLoops[closure] = loops;
            }

            return loops;
        }
    }

    /// <summary>
    /// The loop-nesting depths of <paramref name="closure"/>.
    /// </summary>
    /// <param name="closure">The closure to analyze.</param>
    /// <returns>The closure's loop nesting analysis.</returns>
    public LoopNestingAnalysis GetLoopNesting(Closure closure)
    {
        lock (_gate)
        {
            if (!_loopNesting.TryGetValue(closure, out var nesting))
            {
                nesting = new LoopNestingAnalysis(closure, GetDominators(closure));
                _loopNesting[closure] = nesting;
            }

            return nesting;
        }
    }

    private CallGraphAnalysis ResolveCallGraph()
    {
        lock (_gate)
        {
            if (_callGraph is null || _callGraphGeneration != Generation)
            {
                _callGraph = new CallGraphAnalysis(IR.RootClosure);
                _callGraphGeneration = Generation;
            }

            return _callGraph;
        }
    }

    private ExecutionCostModel ResolveCost()
    {
        lock (_gate)
        {
            if (_cost is null || _costGeneration != Generation)
            {
                _cost = new ExecutionCostModel(this, Weights);
                _costGeneration = Generation;
            }

            return _cost;
        }
    }

    /// <summary>
    /// Drops everything derived from <paramref name="closure"/> after a pass changed it.
    /// </summary>
    /// <param name="closure">The closure that changed.</param>
    public void Invalidate(Closure closure)
    {
        lock (_gate)
        {
            _dominators.Remove(closure);
            _postDominators.Remove(closure);
            _naturalLoops.Remove(closure);
            _loopNesting.Remove(closure);

            // The call graph spans the whole program, so any change can move an edge
            // or a block's frequency, and every closure's score can move with it.
            // Only structural CFG facts for other closures can be retained.
            // Shared cells, nested closures and call targets can change facts in other closures.
            _semantic = null;
            Generation++;
        }
    }

    /// <summary>
    /// Drops every cached analysis, for changes that add or remove closures or blocks.
    /// </summary>
    public void InvalidateAll()
    {
        lock (_gate)
        {
            _dominators.Clear();
            _postDominators.Clear();
            _naturalLoops.Clear();
            _loopNesting.Clear();

            // Shared cells, nested closures and call targets can change facts in other closures.
            _semantic = null;
            Generation++;
        }
    }

    /// <summary>
    /// SSA definitions, operand positions and incoming phi edges.
    /// </summary>
    /// <param name="closure">The closure to analyze.</param>
    /// <returns>The cached <see cref="DefUseAnalysis"/> for the current SSA generation.</returns>
    public DefUseAnalysis GetDefUse(Closure closure)
    {
        return GetLocal(closure, static (context, target) => new DefUseAnalysis(context, target));
    }

    /// <summary>
    /// Possible runtime types at definitions and guarded uses.
    /// </summary>
    /// <param name="closure">The closure to analyze.</param>
    /// <returns>The cached <see cref="TypeAnalysis"/> for the current SSA generation.</returns>
    public TypeAnalysis GetTypes(Closure closure)
    {
        return GetLocal(closure, static (context, target) => new TypeAnalysis(context, target));
    }

    /// <summary>
    /// Numeric bounds and binary64 properties.
    /// </summary>
    /// <param name="closure">The closure to analyze.</param>
    /// <returns>The cached <see cref="NumericRangeAnalysis"/> for the current SSA generation.</returns>
    public NumericRangeAnalysis GetRanges(Closure closure)
    {
        return GetLocal(closure, static (context, target) => new NumericRangeAnalysis(context, target));
    }

    /// <summary>
    /// Possible effects of instructions, blocks and the closure.
    /// </summary>
    /// <param name="closure">The closure to analyze.</param>
    /// <returns>The cached <see cref="SideEffectAnalysis"/> for the current SSA generation.</returns>
    public SideEffectAnalysis GetEffects(Closure closure)
    {
        return GetLocal(closure, static (context, target) => new SideEffectAnalysis(context, target));
    }

    /// <summary>
    /// Reference identity and raw storage overlap.
    /// </summary>
    /// <param name="closure">The closure to analyze.</param>
    /// <returns>The cached <see cref="AliasAnalysis"/> for the current SSA generation.</returns>
    public AliasAnalysis GetAliases(Closure closure)
    {
        return GetLocal(closure, static (context, target) => new AliasAnalysis(context, target));
    }

    /// <summary>
    /// Allocation exposure and the paths through which references escape.
    /// </summary>
    /// <param name="closure">The closure to analyze.</param>
    /// <returns>The cached <see cref="EscapeAnalysis"/> for the current SSA generation.</returns>
    public EscapeAnalysis GetEscapes(Closure closure)
    {
        return GetLocal(closure, static (context, target) => new EscapeAnalysis(context, target));
    }

    /// <summary>
    /// Logical cells, closure environments and callback references reachable from the root.
    /// </summary>
    public CaptureAnalysis Captures =>
        GetLocal(IR.RootClosure, static (context, _) => new CaptureAnalysis(context));

    /// <summary>
    /// Conservative transitive summaries over the current call graph.
    /// </summary>
    public FunctionSummaryAnalysis Summaries =>
        GetLocal(IR.RootClosure, static (context, _) => new FunctionSummaryAnalysis(context));

    /// <summary>
    /// Memory versions, reaching definitions and field initialization.
    /// </summary>
    /// <param name="closure">The closure to analyze.</param>
    /// <returns>The cached <see cref="MemorySsaAnalysis"/> for the current SSA generation.</returns>
    public MemorySsaAnalysis GetMemorySsa(Closure closure)
    {
        return GetLocal(closure, static (context, target) => new MemorySsaAnalysis(context, target));
    }

    /// <summary>
    /// SSA liveness at instructions, block boundaries and incoming edges.
    /// </summary>
    /// <param name="closure">The closure to analyze.</param>
    /// <returns>The cached <see cref="LivenessAnalysis"/> for the current SSA generation.</returns>
    public LivenessAnalysis GetLiveness(Closure closure)
    {
        return GetLocal(closure, static (context, target) => new LivenessAnalysis(context, target));
    }

    /// <summary>
    /// Natural loop structure, invariants and possible loop-carried dependences.
    /// </summary>
    /// <param name="closure">The closure to analyze.</param>
    /// <returns>The cached <see cref="LoopDependenceAnalysis"/> for the current SSA generation.</returns>
    public LoopDependenceAnalysis GetLoopDependences(Closure closure)
    {
        return GetLocal(closure, static (context, target) => new LoopDependenceAnalysis(context, target));
    }

    /// <summary>
    /// Proven trip counts and affine recurrences.
    /// </summary>
    /// <param name="closure">The closure to analyze.</param>
    /// <returns>The cached <see cref="ScalarEvolutionAnalysis"/> for the current SSA generation.</returns>
    public ScalarEvolutionAnalysis GetScalarEvolution(Closure closure)
    {
        return GetLocal(closure, static (context, target) => new ScalarEvolutionAnalysis(context, target));
    }

    /// <summary>
    /// Raw table shapes before and after individual instructions.
    /// </summary>
    /// <param name="closure">The closure to analyze.</param>
    /// <returns>The cached <see cref="TableShapeAnalysis"/> for the current SSA generation.</returns>
    public TableShapeAnalysis GetTableShapes(Closure closure)
    {
        return GetLocal(closure, static (context, target) => new TableShapeAnalysis(context, target));
    }
}