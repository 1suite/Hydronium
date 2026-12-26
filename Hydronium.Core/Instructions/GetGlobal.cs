namespace Hydronium.Core.Instructions;

/// <summary>
/// Reads a global variable.
/// </summary>
public sealed class GetGlobalInstruction(string global, Variable destination, BasicBlock block)
    : Instruction(block), IAssignationInstruction
{
    /// <summary>
    /// The global's name.
    /// </summary>
    public string Global = global;

    /// <summary>
    /// The variable receiving the value.
    /// </summary>
    public Variable Destination { get; set; } = destination;

    /// <inheritdoc/>
    public override int Cost => 5;

    /// <inheritdoc/>
    protected override GetGlobalInstruction CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        return new GetGlobalInstruction(Global, MapVariable(variables, Destination), parent);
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