namespace Hydronium.Core.Instructions;

// SetLocal is for explicitly replacing a variable's contents with another's.
/// <summary>
/// Copies a value into a local variable.
/// </summary>
public sealed class SetLocalInstruction(Variable source, Variable destination, BasicBlock block)
    : Instruction(block), IAssignationInstruction
{
    /// <summary>
    /// The value copied.
    /// </summary>
    public Variable Source = source;

    /// <summary>
    /// The local receiving the value.
    /// </summary>
    public Variable Destination { get; set; } = destination;

    /// <inheritdoc/>
    protected override SetLocalInstruction CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        return new SetLocalInstruction(MapVariable(variables, Source), MapVariable(variables, Destination), parent);
    }

    /// <inheritdoc/>
    public override void PatchOperands(Variable old, Variable @new)
    {
        if (Source == old)
        {
            Source = @new;
            @new.AddReadLocation(this);
            old.RemoveReadLocation(this);
        }
    }

    /// <inheritdoc/>
    public override void RemoveAllReadLocations()
    {
        Source.RemoveReadLocation(this);
    }
}