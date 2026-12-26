namespace Hydronium.Core.Instructions;

/// <summary>
/// Writes a global variable.
/// </summary>
public sealed class SetGlobalInstruction(Variable source, string global, BasicBlock block)
    : Instruction(block)
{
    /// <summary>
    /// The value written.
    /// </summary>
    public Variable Source = source;

    /// <summary>
    /// The global's name.
    /// </summary>
    public string Global = global;

    /// <inheritdoc/>
    public override int Cost => 5;

    /// <inheritdoc/>
    protected override SetGlobalInstruction CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        return new SetGlobalInstruction(MapVariable(variables, Source), Global, parent);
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