namespace Hydronium.Core.Instructions;

/// <summary>
/// A binary operation: destination = left operator right.
/// </summary>
public sealed class BinaryInstruction(
    Variable left,
    Variable right,
    Operator @operator,
    Variable destination,
    BasicBlock block
)
    : Instruction(block), IAssignationInstruction, ICseCandidateInstruction
{
    /// <summary>
    /// The left operand.
    /// </summary>
    public Variable Left = left;

    /// <summary>
    /// The right operand.
    /// </summary>
    public Variable Right = right;

    /// <summary>
    /// The operator applied.
    /// </summary>
    public Operator Operator = @operator;

    /// <summary>
    /// The variable receiving the result.
    /// </summary>
    public Variable Destination { get; set; } = destination;

    /// <inheritdoc/>
    public override int Cost => 2;

    /// <inheritdoc/>
    protected override BinaryInstruction CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        return new BinaryInstruction(
            MapVariable(variables, Left),
            MapVariable(variables, Right),
            Operator,
            MapVariable(variables, Destination),
            parent);
    }

    /// <inheritdoc/>
    public override void PatchOperands(Variable old, Variable @new)
    {
        if (Left == old)
        {
            Left = @new;
            @new.AddReadLocation(this);
            old.RemoveReadLocation(this);
        }

        if (Right == old)
        {
            Right = @new;
            @new.AddReadLocation(this);
            old.RemoveReadLocation(this);
        }
    }

    /// <inheritdoc/>
    public override void RemoveAllReadLocations()
    {
        Left.RemoveReadLocation(this);
        Right.RemoveReadLocation(this);
    }

    /// <summary>
    /// The CSE key identifying this computation.
    /// </summary>
    /// <returns>The CSE key identifying this instruction/constant.</returns>
    public CseKey GetCseKey()
    {
        return new(typeof(BinaryInstruction), Operator, Left, Right);
    }
}