using Loretta.CodeAnalysis.Lua;

namespace Hydronium.Core;

/// <summary>
/// Implemented by IR elements that remember the Luau syntax node they were lowered from,
/// so that the IR can be observed alongside the source it originates from.
/// </summary>
public interface IMappedToNode
{
    /// <summary>
    /// The syntax node this element was lowered from, or <see langword="null"/> when it has none:
    /// elements created by an optimization pass, and elements of IR that was not lowered from source.
    /// </summary>
    public LuaSyntaxNode? Node { get; }
}