using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Hydronium.Core.Instructions;

/// <summary>
/// Returns values from the closure; terminates the block.
/// </summary>
public sealed class ReturnInstruction(List<Variable> arguments, bool usesVariadic, BasicBlock block)
    : Instruction(block), ITerminatorInstruction
{
    /// <summary>
    /// The returned values.
    /// </summary>
    public List<Variable> Arguments { get; } = arguments;

    /// <summary>
    /// Whether the last argument spreads the variadic values.
    /// </summary>
    public bool UsesVariadic { get; set; } = usesVariadic;

    /// <inheritdoc/>
    public override int Cost => 5;

    /// <inheritdoc/>
    protected override ReturnInstruction CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        return new ReturnInstruction(MapVariables(variables, Arguments), UsesVariadic, parent);
    }

    /// <inheritdoc/>
    public override void PatchOperands(Variable old, Variable @new)
    {
        for (var i = 0; i < Arguments.Count; i++)
        {
            if (Arguments[i] == old)
            {
                Arguments[i] = @new;
                @new.AddReadLocation(this);
                old.RemoveReadLocation(this);
            }
        }
    }

    /// <inheritdoc/>
    public override void RemoveAllReadLocations()
    {
        foreach (var argument in Arguments)
        {
            argument.RemoveReadLocation(this);
        }
    }
}