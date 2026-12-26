namespace Hydronium.Core.Instructions;

/// <summary>
/// Creates a new table.
/// </summary>
public sealed class NewTableInstruction(
    Variable destination,
    int size,
    BasicBlock block
) : Instruction(block), IAssignationInstruction
{
    /// <summary>
    /// The variable receiving the table.
    /// </summary>
    public Variable Destination { get; set; } = destination;

    /// <summary>
    /// Array-size hint for the new table.
    /// </summary>
    public int Size = size;

    /// <inheritdoc/>
    public override int Cost => 10;

    /// <inheritdoc/>
    protected override NewTableInstruction CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        return new NewTableInstruction(MapVariable(variables, Destination), Size, parent);
    }

    /// <inheritdoc/>
    public override void PatchOperands(Variable old, Variable @new)
    {
        if (Destination == old)
        {
            Destination = @new;
            @new.AddReadLocation(this);
            old.RemoveReadLocation(this);
        }
    }

    /// <inheritdoc/>
    public override void RemoveAllReadLocations()
    {
        return;
    }
}