namespace Hydronium.Core.Instructions;

// This interfaces declares that this instruction assigns multiples values to multiple variables `Destinations`
/// <summary>
/// An instruction that writes several variables at once, like a call.
/// </summary>
public interface IMultiAssignationInstruction
{
    /// <summary>
    /// The variables this instruction defines.
    /// </summary>
    public List<Variable> Destinations { get; }
}