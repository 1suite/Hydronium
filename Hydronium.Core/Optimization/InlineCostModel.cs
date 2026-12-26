using Hydronium.Core.Analysis;

namespace Hydronium.Core.Optimization;

// Cost model driving inlining decisions: the shared cost model's weights plus
// call-site-count-aware growth accounting on top.
/// <summary>
/// Cost model driving inlining decisions: instruction costs x loop-nesting frequency, plus call-site growth caps.
/// </summary>
public static class InlineCostModel
{
    // A callee at or below this weighted cost is always worth inlining,
    // however many call sites it has: the body is paid for at runtime anyway,
    // only the call overhead is saved, and tiny bodies barely grow the code.
    /// <summary>
    /// Weighted cost at or below which a callee is always inlined.
    /// </summary>
    public const long AlwaysInlineCost = 25;

    /// <summary>
    /// Hard cap on the weighted cost of one inlined body.
    /// </summary>
    public const long MaxInlineCost = 300;

    // Cap on total growth when a callee has several call sites:
    // cost * callSiteCount must stay below this unless the callee is tiny.
    /// <summary>
    /// Cap on cost x call-site count for multi-site callees.
    /// </summary>
    public const long MaxTotalGrowth = 2000;

    // Per-instruction costs times loop-nesting frequency, so a small body in a
    // hot loop is not mistaken for a cheap one.
    /// <summary>
    /// Weighted cost of <paramref name="closure"/>'s body: per-instruction costs times loop-nesting frequency.
    /// </summary>
    /// <param name="closure">The closure to cost.</param>
    /// <returns>The weighted cost of <paramref name="closure"/>'s body.</returns>
    public static long GetClosureCost(Closure closure)
    {
        return (long)ExecutionCostModel.GetLocalCost(closure, CostWeights.Legacy);
    }

    // Runtime cost removed per inlined site: the call is replaced by a jump.
    /// <summary>
    /// Runtime cost removed per inlined site (the call becomes a jump).
    /// </summary>
    /// <param name="callInstruction">The call instruction being inlined.</param>
    /// <returns>The runtime cost removed per inlined site.</returns>
    public static int GetCallSavings(Instruction callInstruction)
    {
        return callInstruction.Cost - 1;
    }

    /// <summary>
    /// Whether to inline <paramref name="callee"/> at <paramref name="callSiteCount"/> call site(s).
    /// </summary>
    /// <param name="callee">The closure considered for inlining.</param>
    /// <param name="callSiteCount">How many call sites target it.</param>
    /// <param name="cost">A precomputed cost, or null to compute it from <paramref name="callee"/>.</param>
    /// <returns>Whether to inline <paramref name="callee"/>.</returns>
    public static bool ShouldInline(Closure callee, int callSiteCount, long? cost = null)
    {
        // Existing size + variadic gate, kept as the first check.
        if (!callee.CanInline())
        {
            return false;
        }

        cost ??= GetClosureCost(callee);

        return cost <= AlwaysInlineCost
            || (cost <= MaxInlineCost && cost * callSiteCount <= MaxTotalGrowth);
    }
}