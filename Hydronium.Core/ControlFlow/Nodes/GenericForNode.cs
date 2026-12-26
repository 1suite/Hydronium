namespace Hydronium.Core.ControlFlow.Nodes;

/// <summary>
/// A generic-for loop (iterator, state, control) with its body and exit blocks.
/// </summary>
public sealed class GenericForNode(
    Variable iterator,
    Variable state,
    Variable control,
    List<Variable> loopVariables,
    StructuredNode body,
    BasicBlock bodyBlock,
    BasicBlock exitBlock) : StructuredNode
{
    /// <summary>
    /// The iterator function variable.
    /// </summary>
    public Variable Iterator = iterator;

    /// <summary>
    /// The state variable.
    /// </summary>
    public Variable State = state;

    /// <summary>
    /// The control variable.
    /// </summary>
    public Variable Control = control;

    /// <summary>
    /// Variables bound per iteration.
    /// </summary>
    public List<Variable> LoopVariables = loopVariables;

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