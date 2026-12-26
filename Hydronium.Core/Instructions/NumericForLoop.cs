using System.Collections.ObjectModel;

namespace Hydronium.Core.Instructions;

/// <summary>
/// A numeric-for loop header; terminates the block.
/// </summary>
public sealed class NumericForLoopInstruction(
    Variable counter,
    Variable limit,
    Variable step,
    BasicBlock body,
    BasicBlock exit,
    BasicBlock parent) : Instruction(parent), ITerminatorInstruction
{
    /// <summary>
    /// The loop counter variable.
    /// </summary>
    public Variable Counter = counter;

    /// <summary>
    /// The upper limit variable.
    /// </summary>
    public Variable Limit = limit;

    /// <summary>
    /// The step variable.
    /// </summary>
    public Variable Step = step;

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
    protected override NumericForLoopInstruction CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        return new NumericForLoopInstruction(
            MapVariable(variables, Counter),
            MapVariable(variables, Limit),
            MapVariable(variables, Step),
            MapBlock(blocks, Body),
            MapBlock(blocks, Exit),
            parent);
    }

    /// <inheritdoc/>
    public override void PatchOperands(Variable old, Variable @new)
    {
        if (Counter == old)
        {
            Counter = @new;
            @new.AddReadLocation(this);
            old.RemoveReadLocation(this);
        }

        if (Limit == old)
        {
            Limit = @new;
            @new.AddReadLocation(this);
            old.RemoveReadLocation(this);
        }

        if (Step == old)
        {
            Step = @new;
            @new.AddReadLocation(this);
            old.RemoveReadLocation(this);
        }
    }

    /// <inheritdoc/>
    public override void RemoveAllReadLocations()
    {
        Counter.RemoveReadLocation(this);
        Limit.RemoveReadLocation(this);
        Step.RemoveReadLocation(this);
    }
}