namespace Hydronium.Core.ControlFlow.Nodes;

// Marks the loop of a <see cref="FlaggedLoopNode"/> as left by a `break`.
/// <summary>
/// Sets a loop's exit flag, marking the loop as left by `break`.
/// </summary>
public sealed class SetFlagNode(Variable flag) : StructuredNode
{
    /// <summary>
    /// The flag variable to set.
    /// </summary>
    public Variable Flag = flag;
}