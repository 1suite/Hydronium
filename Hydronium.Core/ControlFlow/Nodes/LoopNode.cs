namespace Hydronium.Core.ControlFlow.Nodes;

/// <summary>
/// An unstructured `while`-style loop with a body.
/// </summary>
public sealed class LoopNode(StructuredNode body) : StructuredNode
{
    /// <summary>
    /// The loop body.
    /// </summary>
    public StructuredNode Body = body;
}