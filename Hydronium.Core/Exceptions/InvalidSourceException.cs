using Loretta.CodeAnalysis;

namespace Hydronium.Core.Exceptions;

/// <summary>
/// The Luau source failed to parse or lower; carries the compiler diagnostics.
/// </summary>
public class InvalidSourceException(string message, IEnumerable<Diagnostic> diagnostics) : Exception(message)
{
    /// <summary>
    /// The diagnostics reported for the invalid source.
    /// </summary>
    public readonly IEnumerable<Diagnostic> Diagnostics = diagnostics;
}