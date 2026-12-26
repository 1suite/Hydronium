using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Hydronium.Core.Instructions;

/// <summary>
/// A call of a closure-valued variable.
/// </summary>
public sealed class CallInstruction(
    Variable callee,
    List<Variable> arguments,
    List<Variable> destinations,
    bool usesVariadic,
    bool setsVariadic,
    BasicBlock block)
    : Instruction(block), ICallInstruction
{
    /// <summary>
    /// The function value being called.
    /// </summary>
    public Variable Callee = callee;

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
    public override int Cost => 50;

    /// <inheritdoc/>
    protected override CallInstruction CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        return new CallInstruction(
            MapVariable(variables, Callee),
            MapVariables(variables, Arguments),
            MapVariables(variables, Destinations),
            UsesVariadic,
            SetsVariadic,
            parent);
    }

    // Callee can either be a LoadClosureInstruction or a SetLocalInstruction with
    // source LoadClosureInstruction
    /// <summary>
    /// The closure this call targets, when the callee is a known closure value.
    /// </summary>
    /// <returns>The closure this call targets, when the callee is a known closure value; otherwise null.</returns>
    public Closure? GetCalleeClosure()
    {
        var writeLocation = Callee.GetRootWriteLocation();

        return writeLocation is LoadClosureInstruction loadClosureInstruction
            ? loadClosureInstruction.Value
            : null;
    }

    /// <inheritdoc/>
    public override void PatchOperands(Variable old, Variable @new)
    {
        if (Callee == old)
        {
            Callee = @new;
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
        Callee.RemoveReadLocation(this);

        foreach (var argument in Arguments)
        {
            argument.RemoveReadLocation(this);
        }
    }
}