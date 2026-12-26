namespace Hydronium.Core.Instructions;

/// <summary>
/// Loads a boolean constant.
/// </summary>
public sealed class LoadBooleanInstruction(bool value, Variable destination, BasicBlock block)
    : Instruction(block), IConstantInstruction, IAssignationInstruction, ICseCandidateInstruction
{
    object? IConstantInstruction.Value => value;

    /// <summary>
    /// The constant value.
    /// </summary>
    public bool Value => value;

    /// <summary>
    /// The variable receiving the value.
    /// </summary>
    public Variable Destination { get; set; } = destination;

    /// <inheritdoc/>
    protected override LoadBooleanInstruction CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        return new LoadBooleanInstruction(Value, MapVariable(variables, Destination), parent);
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

    /// <summary>
    /// The CSE key identifying this constant.
    /// </summary>
    /// <returns>The CSE key identifying this instruction/constant.</returns>
    public CseKey GetCseKey()
    {
        return new(typeof(LoadBooleanInstruction), Value);
    }
}