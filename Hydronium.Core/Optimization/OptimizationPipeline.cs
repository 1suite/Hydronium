using Hydronium.Core.Analysis;
using Hydronium.Core.Optimization.Passes;
using Hydronium.Core.Ssa;

namespace Hydronium.Core.Optimization;

/// <summary>
/// Runs a list of passes over a whole IR until a fixpoint.
/// </summary>
public class OptimizationPipeline
{
    /// <summary>
    /// The passes to run, in order.
    /// </summary>
    public readonly List<IMutationPass> Passes = [];

    /// <summary>
    /// Creates the pipeline with the standard passes, in the order every consumer uses.
    /// </summary>
    /// <param name="shouldAggressivelyOptimize">Whether passes may drop work the language still observes.</param>
    /// <returns>The pipeline, ready for <see cref="Run"/>.</returns>
    public static OptimizationPipeline CreateDefault(bool shouldAggressivelyOptimize = false)
    {
        var pipeline = new OptimizationPipeline();

        pipeline.Passes.Add(new ConstantFoldingPass());
        pipeline.Passes.Add(new BuiltInOptimizationPass());
        pipeline.Passes.Add(new LoopUnrollingPass());
        pipeline.Passes.Add(new CopyPropagationPass());
        pipeline.Passes.Add(new LocalFunctionInliningPass());
        pipeline.Passes.Add(new DeadStoreEliminationPass(shouldAggressivelyOptimize));
        pipeline.Passes.Add(new DeadCodeEliminationPass());
        pipeline.Passes.Add(new OrphanedClosureCleanupPass());
        pipeline.Passes.Add(new CellDeadStoreEliminationPass());
        pipeline.Passes.Add(new BlockFoldingPass());
        pipeline.Passes.Add(new ConstantSubstitutionPass());
        pipeline.Passes.Add(new UnreachableBlockEliminationPass());
        pipeline.Passes.Add(new CellPromotionPass());
        pipeline.Passes.Add(new PhiEliminationPass());
        pipeline.Passes.Add(new CommonSubexpressionEliminationPass());

        return pipeline;
    }

    // Debug tool: costs a dominator computation per pass per closure per sweep.
    /// <summary>
    /// Whether to run the SSA verifier after lowering and after every pass (debug aid).
    /// </summary>
    public bool VerifySsa { get; set; }
#if DEBUG
        = true;
#endif

    /// <summary>
    /// Runs all passes over every closure of <paramref name="ir"/> until no pass changes anything.
    /// </summary>
    /// <param name="ir">The IR to optimize.</param>
    public void Run(LuauIR ir)
    {
        // Published before the first sweep, so every consumer — including passes —
        // reads one shared signal instead of rebuilding its own heuristic.
        ir.Analysis ??= new AnalysisContext(ir);

        if (VerifySsa)
        {
            foreach (var closure in ir.GetAllClosures())
            {
                SsaVerifier.Verify(closure, "after lowering, before any pass");
            }
        }

        var changed = false;
        var isLastSweep = false;

        do
        {
            changed = false;
            var closures = ir.GetAllClosures().ToList();
            closures.ForEach(closure => changed |= RunOnClosure(closure, ir.Analysis));

            // Passes can add or drop closures, which changes the program the
            // analyses describe rather than just one closure in it.
            if (ir.GetAllClosures().Count() != closures.Count)
            {
                ir.Analysis.InvalidateAll();
            }

            isLastSweep = !changed && !isLastSweep;
        } while (changed || isLastSweep);
    }

    /// <summary>
    /// Runs every pass once on <paramref name="closure"/>; returns true if any pass changed it.
    /// </summary>
    /// <param name="closure">The closure to run the passes on.</param>
    /// <returns>True if any pass changed <paramref name="closure"/>.</returns>
    public bool RunOnClosure(Closure closure)
    {
        return RunOnClosure(closure, null);
    }

    /// <summary>
    /// Runs every pass once on <paramref name="closure"/> with <paramref name="context"/>, invalidating it after each pass that changed something.
    /// </summary>
    /// <param name="closure">The closure to run the passes on.</param>
    /// <param name="context">The program's analyses, or null when there are none.</param>
    /// <returns>True if any pass changed <paramref name="closure"/>.</returns>
    public bool RunOnClosure(Closure closure, AnalysisContext? context)
    {
        var changed = false;

        foreach (var pass in Passes)
        {
            var passChanged = pass is IContextualMutationPass contextual && context is not null
                ? contextual.Run(closure, context)
                : pass.Run(closure);

            changed |= passChanged;

            if (passChanged)
            {
                context?.Invalidate(closure);
            }

            // WARN: I think this is running every time, so make sure to disable
            // it in production (this might be a config issue)
            if (VerifySsa)
            {
                SsaVerifier.Verify(closure, $"after {pass.GetType().Name}");
            }
        }

        return changed;
    }
}