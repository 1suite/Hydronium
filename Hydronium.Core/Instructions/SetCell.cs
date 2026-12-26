namespace Hydronium.Core.Instructions;

/// <summary>
/// Stores a value into a captured cell.
/// </summary>
public sealed class SetCellInstruction(Cell cell, Variable value, BasicBlock block) : Instruction(block)
{
    /// <summary>
    /// The captured cell being written.
    /// </summary>
    public Cell Cell { get; } = cell;

    /// <summary>
    /// The value stored.
    /// </summary>
    public Variable Value { get; set; } = value;

    /// <inheritdoc/>
    public override int Cost => 3;

    /// <inheritdoc/>
    protected override Instruction? CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        return new SetCellInstruction(Cell, MapVariable(variables, Value), parent);
    }

    /// <inheritdoc/>
    public override void PatchOperands(Variable old, Variable @new)
    {
        if (Value == old)
        {
            Value = @new;
            @new.AddReadLocation(this);
            old.RemoveReadLocation(this);
        }
    }

    /// <inheritdoc/>
    public override void RemoveAllReadLocations()
    {
        Value.RemoveReadLocation(this);
        Cell.RemoveReference(this);
    }
}