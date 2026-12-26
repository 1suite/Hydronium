namespace Hydronium.Core.Instructions;

/// <summary>
/// Loads the value of a captured cell.
/// </summary>
public sealed class LoadCellInstruction(Cell cell, Variable destination, BasicBlock block)
    : Instruction(block), IAssignationInstruction
{
    /// <summary>
    /// The captured cell being read.
    /// </summary>
    public Cell Cell { get; } = cell;

    /// <summary>
    /// The variable receiving the value.
    /// </summary>
    public Variable Destination { get; set; } = destination;

    /// <inheritdoc/>
    public override int Cost => 3;

    /// <inheritdoc/>
    protected override Instruction? CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        return new LoadCellInstruction(Cell, MapVariable(variables, Destination), parent);
    }

    /// <inheritdoc/>
    public override void PatchOperands(Variable old, Variable @new)
    {
    }

    /// <inheritdoc/>
    public override void RemoveAllReadLocations()
    {
        Cell.RemoveReference(this);
    }
}