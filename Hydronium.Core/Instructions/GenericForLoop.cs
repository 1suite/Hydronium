using System.Collections.ObjectModel;

namespace Hydronium.Core.Instructions;

/// <summary>
/// A generic-for loop header; terminates the block.
/// </summary>
public sealed class GenericForLoopInstruction(
    Variable iterator,
    Variable state,
    Variable control,
    List<Variable> loopVariables,
    BasicBlock body,
    BasicBlock exit,
    BasicBlock parent) : Instruction(parent), ITerminatorInstruction
{
    /// <summary>
    /// The iterator function.
    /// </summary>
    public Variable Iterator = iterator;

    /// <summary>
    /// The state variable.
    /// </summary>
    public Variable State = state;

    /// <summary>
    /// The control variable.
    /// </summary>
    public Variable Control = control;

    /// <summary>
    /// The variables bound per iteration.
    /// </summary>
    public List<Variable> LoopVariables = loopVariables;

    /// <summary>
    /// The loop body block.
    /// </summary>
    public BasicBlock Body = body;

    /// <summary>
    /// The block the loop exits to.
    /// </summary>
    public BasicBlock Exit = exit;

    /// <inheritdoc/>
    public override int Cost => 5;

    /// <inheritdoc/>
    protected override GenericForLoopInstruction CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        return new GenericForLoopInstruction(
            MapVariable(variables, Iterator),
            MapVariable(variables, State),
            MapVariable(variables, Control),
            MapVariables(variables, LoopVariables),
            MapBlock(blocks, Body),
            MapBlock(blocks, Exit),
            parent);
    }

    /// <inheritdoc/>
    public override void PatchOperands(Variable old, Variable @new)
    {
        if (Iterator == old)
        {
            Iterator = @new;
            @new.AddReadLocation(this);
            old.RemoveReadLocation(this);
        }

        if (State == old)
        {
            State = @new;
            @new.AddReadLocation(this);
            old.RemoveReadLocation(this);
        }

        if (Control == old)
        {
            Control = @new;
            @new.AddReadLocation(this);
            old.RemoveReadLocation(this);
        }
    }

    /// <inheritdoc/>
    public override void RemoveAllReadLocations()
    {
        Iterator.RemoveReadLocation(this);
        State.RemoveReadLocation(this);
        Control.RemoveReadLocation(this);
    }
}