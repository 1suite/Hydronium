namespace Hydronium.Core.Instructions;

/// <summary>
/// Loads a function argument by index.
/// </summary>
public sealed class LoadArgumentInstruction(
    int index,
    Variable destination,
    BasicBlock parent
) : Instruction(parent), IAssignationInstruction
{
    /// <summary>
    /// The argument index.
    /// </summary>
    public readonly int Index = index;

    /// <summary>
    /// The variable receiving the argument.
    /// </summary>
    public Variable Destination { get; set; } = destination;

    /// <inheritdoc/>
    protected override LoadArgumentInstruction CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        return new LoadArgumentInstruction(Index, MapVariable(variables, Destination), parent);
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