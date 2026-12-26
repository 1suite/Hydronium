using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Hydronium.Core.Instructions;

/// <summary>
/// A direct call to a built-in function.
/// </summary>
public sealed class FastCallInstruction(
    BuiltIn builtin,
    List<Variable> arguments,
    List<Variable> destinations,
    bool usesVariadic,
    bool setsVariadic,
    BasicBlock block)
    : Instruction(block), ICallInstruction
{
    /// <summary>
    /// The built-in being called.
    /// </summary>
    public BuiltIn BuiltIn = builtin;

    /// <summary>
    /// The call arguments.
    /// </summary>
    public List<Variable> Arguments { get; } = arguments;

    /// <summary>
    /// The variables receiving the call results.
    /// </summary>
    public List<Variable> Destinations { get; } = destinations;

    /// <summary>
    /// Whether the call passes the variadic arguments along.
    /// </summary>
    public bool UsesVariadic { get; set; } = usesVariadic;

    /// <summary>
    /// Whether the call results fill the variadic slots.
    /// </summary>
    public bool SetsVariadic { get; set; } = setsVariadic;

    /// <inheritdoc/>
    public override int Cost => 25;

    /// <inheritdoc/>
    protected override FastCallInstruction CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        return new FastCallInstruction(
            BuiltIn,
            MapVariables(variables, Arguments),
            MapVariables(variables, Destinations),
            UsesVariadic,
            SetsVariadic,
            parent);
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