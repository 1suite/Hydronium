namespace Hydronium.Core.Optimization;

// Optional extension of IMutationPass for passes that need analyses. The pipeline
// hands them the published context and invalidates whatever they touched; a pass
// that does not implement this keeps the plain Run(Closure) contract.
/// <summary>
/// A mutation pass that also accepts the program's shared <see cref="Analysis.AnalysisContext"/>.
/// </summary>
public interface IContextualMutationPass : IMutationPass
{
    /// <summary>
    /// Runs the pass on <paramref name="closure"/> with the shared analyses.
    /// </summary>
    /// <param name="closure">The closure to optimize.</param>
    /// <param name="context">The program's analysis context.</param>
    /// <returns>True when the pass changed the IR.</returns>
    public bool Run(Closure closure, Analysis.AnalysisContext context);
}