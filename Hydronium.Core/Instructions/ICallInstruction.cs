namespace Hydronium.Core.Instructions;

// This interfaces declares that this instruction calls a function with a list of `Arguments` to a list of `Destinations`.
/// <summary>
/// An instruction that calls a function with a list of arguments and writes the results.
/// </summary>
public interface ICallInstruction : IVariadicInstruction, IMultiAssignationInstruction
{
    /// <summary>
    /// The arguments passed to the call, in order.
    /// </summary>
    public List<Variable> Arguments { get; }
}