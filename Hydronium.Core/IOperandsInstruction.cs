namespace Hydronium.Core;

/// The SSA verifier matches the instructions the core ships with by type. An instruction defined
/// elsewhere, by a consumer of the core, describes the operands the verifier has to check here
/// instead, so that it is verified like any other instruction rather than rejected as unknown.
public interface IOperandsInstruction
{
    /// <summary>
    /// The variables this instruction defines.
    /// </summary>
    public IReadOnlyList<Variable> DefinedVariables { get; }

    /// <summary>
    /// The variables this instruction reads.
    /// </summary>
    public IReadOnlyList<Variable> UsedVariables { get; }
}