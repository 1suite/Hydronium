namespace Hydronium.Core.Analysis;

// A closure's cost: its own weighted body cost, amplified by caller heat and by
// the indirect heat of call sites that could not be resolved.
/// <summary>
/// The estimated execution cost of one closure.
/// </summary>
/// <param name="Version">Cost formula version.</param>
/// <param name="Grade">Graded cost of <see cref="Score"/>.</param>
/// <param name="Score">Local cost amplified by caller and indirect heat.</param>
/// <param name="LocalCost">Weighted cost of the closure's own blocks.</param>
/// <param name="CallerHeat">Heat inherited from resolved callers.</param>
/// <param name="IndirectShare">Heat from unresolved sites, spread over address-taken closures.</param>
/// <param name="FanIn">Resolved call sites targeting this closure.</param>
/// <param name="UnresolvedSites">Call sites in this closure with no named target.</param>
public sealed record ClosureCost(
    int Version,
    CostGrade Grade,
    double Score,
    double LocalCost,
    double CallerHeat,
    double IndirectShare,
    int FanIn,
    int UnresolvedSites);