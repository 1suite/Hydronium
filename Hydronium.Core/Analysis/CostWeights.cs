namespace Hydronium.Core.Analysis;

// Every number the cost model uses, in one place. `Legacy` reproduces the plain
// instruction-cost-times-10^depth figure the inliner was calibrated against.
// All weights are dyadic, so sums stay exact in double precision.
/// <summary>
/// Configuration of <see cref="ExecutionCostModel"/>: frequencies, heat weights and grade thresholds.
/// </summary>
public sealed record CostWeights
{
    /// <summary>
    /// The model's default weights: loop nesting, guarded-block discount, and interprocedural heat.
    /// </summary>
    public static CostWeights Default { get; } = new();

    /// <summary>
    /// Weights reproducing the pre-existing local cost (instruction costs times 10 per nesting level) with no heat terms.
    /// </summary>
    public static CostWeights Legacy { get; } = new()
    {
        UseTripCounts = false,
        AlwaysExecutedWeight = 1,
        GuardedWeight = 1,
        FanInStep = 0,
        FanInCap = 1,
        CallerHeatWeight = 0,
        IndirectHeatWeight = 0
    };

    /// <summary>
    /// Trip count assumed for a loop whose count is not a compile-time constant.
    /// </summary>
    public long UnknownTripCount { get; init; } = 10;

    /// <summary>
    /// Ceiling applied to every trip count, so an infinite or huge loop cannot dominate the score.
    /// </summary>
    public long MaxTripCount { get; init; } = 1024;

    /// <summary>
    /// Whether enclosing loops are weighted by their trip count instead of by <see cref="DefaultLoopMultiplier"/>.
    /// </summary>
    public bool UseTripCounts { get; init; } = true;

    /// <summary>
    /// Multiplier contributed by an enclosing loop when <see cref="UseTripCounts"/> is false.
    /// </summary>
    public double DefaultLoopMultiplier { get; init; } = 10;

    /// <summary>
    /// Frequency weight of a block executed on every path from the entry to an exit.
    /// </summary>
    public double AlwaysExecutedWeight { get; init; } = 1;

    /// <summary>
    /// Frequency weight of a block whose execution is guarded by a branch.
    /// </summary>
    public double GuardedWeight { get; init; } = 0.5;

    /// <summary>
    /// Extra heat per call site beyond the first.
    /// </summary>
    public double FanInStep { get; init; } = 0.25;

    /// <summary>
    /// Ceiling on the fan-in multiplier.
    /// </summary>
    public double FanInCap { get; init; } = 4;

    /// <summary>
    /// How strongly caller heat raises a closure's score.
    /// </summary>
    public double CallerHeatWeight { get; init; } = 0.5;

    /// <summary>
    /// How strongly heat from unresolved call sites raises a closure's score.
    /// </summary>
    public double IndirectHeatWeight { get; init; } = 0.25;

    /// <summary>
    /// Multiplier applied to heat crossing a recursive call edge.
    /// </summary>
    public double RecursionDamping { get; init; } = 0.5;

    /// <summary>
    /// How many call-graph hops heat propagates through before stopping.
    /// </summary>
    public int MaxPropagationHops { get; init; } = 8;

    /// <summary>
    /// Ceiling on the factor caller and indirect heat apply to a closure's local cost.
    /// </summary>
    public double MaxAmplification { get; init; } = 8;

    /// <summary>
    /// Ascent thresholds of the four cheapest grades, in ascending order; a score above all of them is <see cref="CostGrade.Critical"/>.
    /// </summary>
    public IReadOnlyList<double> GradeThresholds { get; init; } = [16, 256, 4096, 65536];

    /// <summary>
    /// The grade of a cost value, using <see cref="GradeThresholds"/>.
    /// </summary>
    /// <param name="value">The cost to grade.</param>
    /// <returns>The grade of <paramref name="value"/>.</returns>
    public CostGrade GetGrade(double value)
    {
        for (var index = 0; index < GradeThresholds.Count; index++)
        {
            if (value <= GradeThresholds[index])
            {
                return (CostGrade)index;
            }
        }

        return CostGrade.Critical;
    }

    // Bad configuration would silently flatten every grade into one band.
    /// <summary>
    /// Throws when the thresholds cannot produce <see cref="CostGrade"/>'s five bands in order.
    /// </summary>
    /// <exception cref="ArgumentException">The thresholds are not four ascending values.</exception>
    public void Validate()
    {
        if (GradeThresholds.Count != 4)
        {
            throw new ArgumentException(
                "Grade thresholds must have exactly four entries, one per grade below Critical.",
                nameof(GradeThresholds));
        }

        for (var index = 1; index < GradeThresholds.Count; index++)
        {
            if (GradeThresholds[index] <= GradeThresholds[index - 1])
            {
                throw new ArgumentException("Grade thresholds must be strictly ascending.", nameof(GradeThresholds));
            }
        }
    }
}