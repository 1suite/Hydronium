namespace Hydronium.Core.Optimization;

/// <summary>
/// A single mutation of one closure. Passes are typically optimizations, but nothing requires it:
/// they are also the way to instrument or reshape the IR.
/// </summary>
public interface IMutationPass
{
    /// <summary>
    /// Runs the pass on <paramref name="closure"/>; returns true when the IR changed.
    /// </summary>
    /// <param name="closure">The closure to mutate.</param>
    /// <returns>True when the pass changed the IR.</returns>
    bool Run(Closure closure);
}