namespace Hydronium.Core.Instructions;

/// <summary>
/// An unconditional jump; terminates the block.
/// </summary>
public sealed class JumpInstruction(
    BasicBlock target,
    BasicBlock parent
) : Instruction(parent), ITerminatorInstruction
{
    /// <summary>
    /// The target block.
    /// </summary>
    public BasicBlock Target = target;

    /// <inheritdoc/>
    public override int Cost => 1;

    /// <inheritdoc/>
    protected override JumpInstruction CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        return new JumpInstruction(MapBlock(blocks, Target), parent);
    }


    /// <inheritdoc/>
    public override void PatchOperands(Variable old, Variable @new)
    {
        return;
    }

    /// <inheritdoc/>
    public override void RemoveAllReadLocations()
    {
        return;
    }
}