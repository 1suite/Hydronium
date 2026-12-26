namespace Hydronium.Core.Instructions;

/// <summary>
/// A unary operation: destination = operator operand.
/// </summary>
public sealed class UnaryInstruction(
    Variable operand,
    Operator @operator,
    Variable destination,
    BasicBlock block)
    : Instruction(block), IAssignationInstruction, ICseCandidateInstruction
{
    /// <summary>
    /// The operand.
    /// </summary>
    public Variable Operand = operand;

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
    protected override UnaryInstruction CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        return new UnaryInstruction(
            MapVariable(variables, Operand),
            Operator,
            MapVariable(variables, Destination),
            parent);
    }

    /// <inheritdoc/>
    public override void PatchOperands(Variable old, Variable @new)
    {
        if (Operand == old)
        {
            Operand = @new;
            @new.AddReadLocation(this);
            old.RemoveReadLocation(this);
        }
    }

    /// <inheritdoc/>
    public override void RemoveAllReadLocations()
    {
        Operand.RemoveReadLocation(this);
    }

    /// <summary>
    /// The CSE key identifying this computation.
    /// </summary>
    /// <returns>The CSE key identifying this instruction/constant.</returns>
    public CseKey GetCseKey()
    {
        return new(typeof(UnaryInstruction), Operand, Operator);
    }
}