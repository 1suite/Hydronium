using System.Diagnostics;

namespace Hydronium.Core.Instructions;

/// <summary>
/// Loads a closure value.
/// </summary>
public sealed class LoadClosureInstruction(Closure value, Variable destination, BasicBlock block)
    : Instruction(block), IConstantInstruction, IAssignationInstruction
{
    object? IConstantInstruction.Value => value;

    /// <summary>
    /// The closure being loaded.
    /// </summary>
    public Closure Value => value;

    /// <summary>
    /// The variable receiving the closure.
    /// </summary>
    public Variable Destination { get; set; } = destination;

    /// <inheritdoc/>
    public override int Cost => 5;

    /// <inheritdoc/>
    protected override LoadClosureInstruction CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        var cloned = new LoadClosureInstruction(Value, MapVariable(variables, Destination), parent);
        Value.AddReadLocation(cloned);
        return cloned;
    }

    /// <inheritdoc/>
    public override void PatchOperands(Variable old, Variable @new)
    {
        return;
    }

    /// <inheritdoc/>
    public override void RemoveAllReadLocations()
    {
        Value.RemoveReadLocation(this);
    }
}