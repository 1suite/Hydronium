namespace Hydronium.Core.Instructions;

/// <summary>
/// A conditional jump; terminates the block.
/// </summary>
public sealed class JumpIfInstruction(
    Variable condition,
    BasicBlock truthyTarget,
    BasicBlock falsyTarget,
    BasicBlock parent
) : Instruction(parent), ITerminatorInstruction
{
    /// <summary>
    /// The condition variable.
    /// </summary>
    public Variable Condition = condition;

    /// <summary>
    /// The block jumped to when the condition is truthy.
    /// </summary>
    public BasicBlock TruthyTarget = truthyTarget;

    /// <summary>
    /// The block jumped to when the condition is falsy.
    /// </summary>
    public BasicBlock FalsyTarget = falsyTarget;

    /// <inheritdoc/>
    public override int Cost => 3;

    /// <inheritdoc/>
    protected override JumpIfInstruction CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        return new JumpIfInstruction(
            MapVariable(variables, Condition),
            MapBlock(blocks, TruthyTarget),
            MapBlock(blocks, FalsyTarget),
            parent);
    }

    /// <inheritdoc/>
    public override void PatchOperands(Variable old, Variable @new)
    {
        if (Condition == old)
        {
            Condition = @new;
            @new.AddReadLocation(this);
            old.RemoveReadLocation(this);
        }
    }

    /// <inheritdoc/>
    public override void RemoveAllReadLocations()
    {
        Condition.RemoveReadLocation(this);
    }
}