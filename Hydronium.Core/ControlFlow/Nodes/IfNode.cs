namespace Hydronium.Core.ControlFlow.Nodes;

/// <summary>
/// A conditional with an optional else branch.
/// </summary>
public sealed class IfNode(Variable condition, StructuredNode then, StructuredNode? @else) : StructuredNode
{
    /// <summary>
    /// The condition variable.
    /// </summary>
    public Variable Condition = condition;

    /// <summary>
    /// The then branch.
    /// </summary>
    public StructuredNode Then = then;

    /// <summary>
    /// The else branch, if any.
    /// </summary>
    public StructuredNode? Else = @else;
}