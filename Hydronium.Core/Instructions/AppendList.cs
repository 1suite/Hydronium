using System.Diagnostics;

namespace Hydronium.Core.Instructions;

// This shall only be emitted by the optimizer, hence why the InstructionEmitter does not have this instruction available.
/// <summary>
/// Appends a list of values onto a table.
/// </summary>
public sealed class AppendListInstruction(
    Variable table,
    List<Variable> sources,
    BasicBlock block
) : Instruction(block)
{
    /// <summary>
    /// The table to append to.
    /// </summary>
    public Variable Table = table;

    /// <summary>
    /// The values to append.
    /// </summary>
    public List<Variable> Sources = sources;

    /// <inheritdoc/>
    public override int Cost => 5;

    /// <inheritdoc/>
    protected override AppendListInstruction CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        return new AppendListInstruction(MapVariable(variables, Table), MapVariables(variables, Sources), parent);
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
    }

    /// <inheritdoc/>
    public override void RemoveAllReadLocations()
    {
        Table.RemoveReadLocation(this);
    }
}