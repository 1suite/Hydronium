using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;

namespace Hydronium.Core;

/// <summary>
/// Tracks which instructions read a value, so dead definitions can be found and removed.
/// </summary>
public interface IReadLocations<T>
{
    // We set the ret type to `T` so that we can use LINQ methods like Select
    /// <summary>
    /// Registers <paramref name="instruction"/> as a reader of this value.
    /// </summary>
    /// <param name="instruction">The instruction that reads this object.</param>
    /// <param name="callerMemberName">The caller member name, recorded for diagnostics.</param>
    /// <returns>This instance, for chaining.</returns>
    public T AddReadLocation(Instruction instruction, [CallerMemberName] string callerMemberName = "");

    /// <summary>
    /// Unregisters <paramref name="instruction"/> as a reader of this value.
    /// </summary>
    /// <param name="instruction">The instruction that no longer reads this object.</param>
    /// <returns>This instance, for chaining.</returns>
    public T RemoveReadLocation(Instruction instruction);

    /// <summary>
    /// Every instruction currently reading this value.
    /// </summary>
    /// <returns>The instructions currently reading this object.</returns>
    public ReadOnlyCollection<Instruction> GetReadLocations();
}