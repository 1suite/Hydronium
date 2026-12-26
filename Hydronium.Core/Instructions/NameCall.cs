using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Hydronium.Core.Instructions;

/// <summary>
/// A method call userdata:method(arguments).
/// </summary>
public sealed class NameCallInstruction(
    Variable userdata,
    string method,
    List<Variable> arguments,
    List<Variable> destinations,
    bool usesVariadic,
    bool setsVariadic,
    BasicBlock block)
    : Instruction(block), ICallInstruction
{
    /// <summary>
    /// The object the method is called on.
    /// </summary>
    public Variable Userdata = userdata;

    /// <summary>
    /// The method name.
    /// </summary>
    public string Method = method;

    /// <summary>
    /// The call arguments (excluding the object).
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
    public override int Cost => 50;

    /// <inheritdoc/>
    protected override NameCallInstruction CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        return new NameCallInstruction(
            MapVariable(variables, Userdata),
            Method,
            MapVariables(variables, Arguments),
            MapVariables(variables, Destinations),
            UsesVariadic,
            SetsVariadic,
            parent);
    }

    /// <inheritdoc/>
    public override void PatchOperands(Variable old, Variable @new)
    {
        if (Userdata == old)
        {
            Userdata = @new;
            @new.AddReadLocation(this);
            old.RemoveReadLocation(this);
        }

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
        Userdata.RemoveReadLocation(this);

        foreach (var argument in Arguments)
        {
            argument.RemoveReadLocation(this);
        }
    }
}