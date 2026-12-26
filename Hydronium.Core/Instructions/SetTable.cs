namespace Hydronium.Core.Instructions;

/// <summary>
/// Writes table[key] = value.
/// </summary>
public sealed class SetTableInstruction(
    Variable table,
    Variable key,
    Variable value,
    BasicBlock block
) : Instruction(block)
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
    /// The value stored.
    /// </summary>
    public Variable Value = value;

    /// <inheritdoc/>
    public override int Cost => 8;

    /// <inheritdoc/>
    protected override SetTableInstruction CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        return new SetTableInstruction(
            MapVariable(variables, Table),
            MapVariable(variables, Key),
            MapVariable(variables, Value),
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
        Table.RemoveReadLocation(this);
        Key.RemoveReadLocation(this);
        Value.RemoveReadLocation(this);
    }
}