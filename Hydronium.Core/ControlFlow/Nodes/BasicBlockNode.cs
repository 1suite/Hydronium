namespace Hydronium.Core.ControlFlow.Nodes;

/// <summary>
/// A plain basic block in the structured tree.
/// </summary>
public sealed class BasicBlockNode(BasicBlock block) : StructuredNode
{
    /// <summary>
    /// The wrapped block.
    /// </summary>
    public BasicBlock Block = block;
}