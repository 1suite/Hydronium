namespace Hydronium.Core.Instructions;

// This interfaces declares that this instruction assigns a value to a variable `Destination`
/// <summary>
/// An instruction that writes exactly one variable.
/// </summary>
public interface IAssignationInstruction
{
    /// <summary>
    /// The variable this instruction defines.
    /// </summary>
    public Variable Destination { get; set; }
}