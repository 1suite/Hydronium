using System.Diagnostics;

namespace Hydronium.Core.Instructions;

/// <summary>
/// Appends the trailing variadic arguments onto a table.
/// </summary>
public sealed class AppendListVariadicInstruction(
    Variable table,
    BasicBlock block
) : Instruction(block), IVariadicInstruction
{
    /// <summary>
    /// The table to append to.
    /// </summary>
    public Variable Table = table;

    /// <summary>
    /// Always false; this instruction only reads the variadic arguments.
    /// </summary>
    public bool SetsVariadic
    {
        get => false;
        set => throw new UnreachableException("'SetsVariadic' is not supposed to be altered on LoadVariadicInstruction.");
    }

    /// <summary>
    /// Always true; this instruction reads the variadic arguments.
    /// </summary>
    public bool UsesVariadic
    {
        get => true;
        set => throw new UnreachableException("'UsesVariadic' is not supposed to be altered on LoadVariadicInstruction.");
    }

    /// <inheritdoc/>
    public override int Cost => 8;

    /// <inheritdoc/>
    protected override AppendListVariadicInstruction CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        return new AppendListVariadicInstruction(MapVariable(variables, Table), parent);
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