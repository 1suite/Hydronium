namespace Hydronium.Core.ControlFlow.Nodes;

/// <summary>
/// An ordered list of structured nodes executed in sequence.
/// </summary>
public sealed class SequenceNode(List<StructuredNode> children) : StructuredNode
{
    /// <summary>
    /// The child nodes.
    /// </summary>
    public List<StructuredNode> Children = children;
}