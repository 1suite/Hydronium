using System.Collections.ObjectModel;

namespace Hydronium.Core.Instructions;

// This interfaces declares that this instruction reads or write the variadic values,
// and writes to variables `Destinations`
/// <summary>
/// An instruction that reads or overflows the variadic values (<c>...</c>).
/// </summary>
public interface IVariadicInstruction
{
    /// <summary>
    /// Whether this instruction's results overflow into <c>...</c> (a tail call).
    /// </summary>
    public bool SetsVariadic { get; set; }

    /// <summary>
    /// Whether this instruction reads the caller's <c>...</c>.
    /// </summary>
    public bool UsesVariadic { get; set; }
}