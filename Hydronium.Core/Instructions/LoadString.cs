namespace Hydronium.Core.Instructions;

/// <summary>
/// Loads a string constant.
/// </summary>
public sealed class LoadStringInstruction(string value, Variable destination, BasicBlock block)
    : Instruction(block), IConstantInstruction, IAssignationInstruction, ICseCandidateInstruction
{
    object? IConstantInstruction.Value => Value;

    /// <summary>
    /// The constant value.
    /// </summary>
    public string Value => value;

    /// <summary>
    /// The variable receiving the value.
    /// </summary>
    public Variable Destination { get; set; } = destination;

    /// <inheritdoc/>
    protected override LoadStringInstruction CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        return new LoadStringInstruction(Value, MapVariable(variables, Destination), parent);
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
        return new(typeof(LoadStringInstruction), Value);
    }
}