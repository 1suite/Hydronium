namespace Hydronium.Core.Instructions;

/// <summary>
/// Loads nil.
/// </summary>
public sealed class LoadNilInstruction(Variable destination, BasicBlock block)
    : Instruction(block), IConstantInstruction, IAssignationInstruction, ICseCandidateInstruction
{
    object? IConstantInstruction.Value => null;

    /// <summary>
    /// Always null.
    /// </summary>
    public static object? Value => null;

    /// <summary>
    /// The variable receiving nil.
    /// </summary>
    public Variable Destination { get; set; } = destination;

    /// <inheritdoc/>
    protected override LoadNilInstruction CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        return new LoadNilInstruction(MapVariable(variables, Destination), parent);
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
        return new(typeof(LoadNilInstruction));
    }
}