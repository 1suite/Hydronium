namespace Hydronium.Core.ControlFlow.Nodes;

// A `break` in a loop body lands right after the loop statement, so it would run
// the statements the loop's exit block holds even though the CFG jumps past them.
// The flag records that the body broke out, and the exit chain only runs when it
// was not set.
/// <summary>
/// A loop paired with a flag that records whether a `break` left it, guarding its exit chain.
/// </summary>
public sealed class FlaggedLoopNode(Variable flag, StructuredNode loop, StructuredNode exit) : StructuredNode
{
    /// <summary>
    /// The flag variable set when the loop is left by `break`.
    /// </summary>
    public Variable Flag = flag;

    /// <summary>
    /// The loop itself.
    /// </summary>
    public StructuredNode Loop = loop;

    /// <summary>
    /// The exit chain guarded by the flag.
    /// </summary>
    public StructuredNode Exit = exit;
}