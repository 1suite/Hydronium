using Hydronium.Core;

namespace Hydronium.Emitters.Luau;

/// <summary>
/// An argument of the call an extension instruction prints. The IR carries values, but a call
/// may also need text the program is emitted with, such as a key baked into it.
/// </summary>
public readonly record struct LuauArgument(Variable? Variable, string? Text)
{
    /// <summary>
    /// Wraps a variable as a call argument.
    /// </summary>
    /// <param name="variable">The variable to pass.</param>
    /// <returns>The argument.</returns>
    public static LuauArgument Value(Variable variable)
    {
        return new(variable, null);
    }

    // Printed as is, so the caller owns the quoting of a string literal.
    /// <summary>
    /// Wraps pre-rendered text as a call argument; the caller owns quoting.
    /// </summary>
    /// <param name="text">The literal text.</param>
    /// <returns>The argument.</returns>
    public static LuauArgument Literal(string text)
    {
        return new(null, text);
    }

    /// <summary>
    /// Converts a variable to a call argument.
    /// </summary>
    /// <param name="variable">The variable to pass.</param>
    /// <returns>The argument.</returns>
    public static implicit operator LuauArgument(Variable variable) => Value(variable);
}