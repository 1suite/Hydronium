using Hydronium.Core.Instructions;

namespace Hydronium.Core.Analysis;

// Shared by the loop unroller and the cost model so both agree on what a known
// trip count is, including the zero-step case (an infinite loop, unbounded).
/// <summary>
/// Compile-time trip counts of numeric-for loops, shared by the loop unroller and the cost model.
/// </summary>
public static class LoopTripCount
{
    // Constants reach the loop bounds as either of these two loads.
    /// <summary>
    /// Reads the constant value written by <paramref name="variable"/>, when it is a constant load.
    /// </summary>
    /// <param name="variable">The variable to read.</param>
    /// <param name="value">The constant value, when this returns true.</param>
    /// <returns>True when <paramref name="variable"/> is written by a constant load.</returns>
    public static bool TryGetConstant(Variable variable, out double value)
    {
        switch (variable.GetRootWriteLocation())
        {
            case LoadIntegerInstruction integer:
                value = integer.Value;
                return true;

            case LoadNumberInstruction number:
                value = number.Value;
                return true;

            default:
                value = 0;
                return false;
        }
    }

    // Luau semantics: with a positive step the loop runs while counter <= limit,
    // with a negative step while counter >= limit. Returns -1 for a zero step.
    /// <summary>
    /// Trip count of a loop running from <paramref name="start"/> to <paramref name="limit"/> by <paramref name="step"/>.
    /// </summary>
    /// <param name="start">The counter's initial value.</param>
    /// <param name="limit">The loop's limit.</param>
    /// <param name="step">The loop's step.</param>
    /// <returns>The number of iterations, or -1 when the step is zero (an infinite loop).</returns>
    public static long FromBounds(double start, double limit, double step)
    {
        return step == 0
            ? -1
            : step > 0
                ? limit < start ? 0 : (long)Math.Floor((limit - start) / step) + 1
                : start < limit ? 0 : (long)Math.Floor((start - limit) / -step) + 1;
    }

    /// <summary>
    /// Trip count of <paramref name="loop"/>, when its bounds and initial counter value are constant.
    /// </summary>
    /// <param name="loop">The loop to evaluate.</param>
    /// <param name="tripCount">The trip count, or -1 when the step is zero (an infinite loop).</param>
    /// <returns>True when the trip count is known.</returns>
    public static bool TryGet(NumericForLoopInstruction loop, out long tripCount)
    {
        if (!TryGetConstant(loop.Limit, out var limit)
            || !TryGetConstant(loop.Step, out var step)
            || !TryGetStart(loop, out var start))
        {
            tripCount = 0;
            return false;
        }

        tripCount = FromBounds(start, limit, step);

        return true;
    }

    /// <summary>
    /// Trip count of the loop that <paramref name="header"/> heads, when it is a numeric-for with constant bounds.
    /// </summary>
    /// <param name="header">The loop header block.</param>
    /// <param name="tripCount">The trip count, or -1 when the step is zero (an infinite loop).</param>
    /// <returns>True when <paramref name="header"/> heads a numeric-for loop with a known trip count.</returns>
    public static bool TryGet(BasicBlock header, out long tripCount)
    {
        if (header.Terminator is NumericForLoopInstruction loop)
        {
            return TryGet(loop, out tripCount);
        }

        tripCount = 0;
        return false;
    }

    // The counter's initial value arrives as the header phi's candidate from the
    // preheader. A candidate whose predecessor is reachable from the header comes
    // from a latch (the back edge), so it is not the initial value; anything else
    // must be the preheader. Without a phi the counter is still the preheader's
    // constant, reachable through copy propagation.
    private static bool TryGetStart(NumericForLoopInstruction loop, out double start)
    {
        var header = loop.Parent;
        var counterPhi = header.LiveInstructions
            .OfType<PhiInstruction>()
            .FirstOrDefault(phi => phi.Destination == loop.Counter);

        if (counterPhi is null)
        {
            return TryGetConstant(loop.Counter, out start);
        }

        var initialCandidates = counterPhi.Candidates
            .Where(candidate => !header.CanReach(candidate.Predecessor))
            .ToList();

        if (initialCandidates.Count is not 1)
        {
            start = 0;
            return false;
        }

        return TryGetConstant(initialCandidates[0].Value, out start);
    }
}