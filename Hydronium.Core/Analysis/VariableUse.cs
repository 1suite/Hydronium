namespace Hydronium.Core.Analysis;

/// <summary>
/// One operand occurrence, not merely one consuming instruction.
/// </summary>
/// <param name="Instruction">The consumer.</param>
/// <param name="Index">Zero-based operand or phi candidate position.</param>
/// <param name="Predecessor">Source of the incoming phi edge, otherwise null.</param>
/// <param name="IsLoopCarried">Whether that edge is a dominance back edge.</param>
public readonly record struct VariableUse(
    Instruction Instruction,
    int Index,
    BasicBlock? Predecessor,
    bool IsLoopCarried);