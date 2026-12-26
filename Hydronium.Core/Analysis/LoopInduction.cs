using Hydronium.Core.Instructions;

namespace Hydronium.Core.Analysis;

/// <summary>
/// A numeric SSA recurrence with the same update on every backedge. The step is loop
/// invariant, not necessarily constant, finite or nonzero. This does not imply progress,
/// exact arithmetic, a particular trip count or even that the body executes.
/// </summary>
/// <param name="Phi">Header merge defining the counter.</param>
/// <param name="Initial">Incoming counter value from outside the loop.</param>
/// <param name="Step">Invariant operand of the addition or subtraction, before any sign change.</param>
/// <param name="Update">The binary operation feeding every latch, possibly through copies.</param>
public readonly record struct LoopInduction(
    PhiInstruction Phi,
    Variable Initial,
    Variable Step,
    BinaryInstruction Update)
{
    /// <summary>
    /// Header containing the counter phi.
    /// </summary>
    public BasicBlock Header => Phi.Parent;

    /// <summary>
    /// Value at the start of an iteration.
    /// </summary>
    public Variable Counter => Phi.Destination;

    /// <summary>
    /// True for counter minus step, false for addition in either order.
    /// </summary>
    public bool Subtract => Update.Operator == Operator.Minus;
}