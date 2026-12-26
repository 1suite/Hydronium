using System.Collections.ObjectModel;
using System.Diagnostics;

namespace Hydronium.Core.Instructions;

/// <summary>
/// Loads all variadic arguments into fresh variables.
/// </summary>
public sealed class LoadVariadicInstruction(
    List<Variable> destinations,
    BasicBlock parent
) : Instruction(parent), IVariadicInstruction
{
    // Placeholder fields to satisfy IVariadicInstruction interface
    /// <summary>
    /// Always true; this instruction produces the variadic slots.
    /// </summary>
    public bool SetsVariadic
    {
        get => true;
        set => throw new UnreachableException("'SetsVariadic' is not supposed to be altered on LoadVariadicInstruction.");
    }

    /// <summary>
    /// Always false; this instruction does not read them.
    /// </summary>
    public bool UsesVariadic
    {
        get => false;
        set => throw new UnreachableException("'UsesVariadic' is not supposed to be altered on LoadVariadicInstruction.");
    }

    /// <summary>
    /// The variables receiving the variadic arguments.
    /// </summary>
    public List<Variable> Destinations { get; } = destinations;

    /// <inheritdoc/>
    public override int Cost => 3;

    /// <inheritdoc/>
    protected override LoadVariadicInstruction CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        return new LoadVariadicInstruction(MapVariables(variables, Destinations), parent);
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