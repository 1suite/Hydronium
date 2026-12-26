namespace Hydronium.Core.Instructions;

/// <summary>
/// Reads table[key].
/// </summary>
public sealed class GetTableInstruction(
    Variable table,
    Variable key,
    Variable destination,
    BasicBlock block
) : Instruction(block), IAssignationInstruction
{
    /// <summary>
    /// The table being indexed.
    /// </summary>
    public Variable Table = table;

    /// <summary>
    /// The key.
    /// </summary>
    public Variable Key = key;

    /// <summary>
    /// The variable receiving the value.
    /// </summary>
    public Variable Destination { get; set; } = destination;

    /// <inheritdoc/>
    public override int Cost => 8;

    /// <inheritdoc/>
    protected override GetTableInstruction CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        return new GetTableInstruction(
            MapVariable(variables, Table),
            MapVariable(variables, Key),
            MapVariable(variables, Destination),
            parent);
    }

    /// <inheritdoc/>
    public override void PatchOperands(Variable old, Variable @new)
    {
        if (Table == old)
        {
            Table = @new;
            @new.AddReadLocation(this);
            old.RemoveReadLocation(this);
        }

        if (Key == old)
        {
            Key = @new;
            @new.AddReadLocation(this);
            old.RemoveReadLocation(this);
        }
    }

    /// <inheritdoc/>
    public override void RemoveAllReadLocations()
    {
        Table.RemoveReadLocation(this);
        Key.RemoveReadLocation(this);
    }
}