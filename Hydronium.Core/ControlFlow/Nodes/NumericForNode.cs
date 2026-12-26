namespace Hydronium.Core.ControlFlow.Nodes;

/// <summary>
/// A numeric-for loop (counter, limit, step) with its body and exit blocks.
/// </summary>
public sealed class NumericForNode(
    Variable counter,
    Variable limit,
    Variable step,
    StructuredNode body,
    BasicBlock bodyBlock,
    BasicBlock exitBlock) : StructuredNode
{
    /// <summary>
    /// The loop counter variable.
    /// </summary>
    public Variable Counter = counter;

    /// <summary>
    /// The upper limit variable.
    /// </summary>
    public Variable Limit = limit;

    /// <summary>
    /// The step variable.
    /// </summary>
    public Variable Step = step;

    /// <summary>
    /// The loop body.
    /// </summary>
    public StructuredNode Body = body;

    /// <summary>
    /// The block holding the loop body.
    /// </summary>
    public BasicBlock BodyBlock = bodyBlock;

    /// <summary>
    /// The block the loop exits to.
    /// </summary>
    public BasicBlock ExitBlock = exitBlock;
}