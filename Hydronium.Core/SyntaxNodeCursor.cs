using Loretta.CodeAnalysis.Lua;

namespace Hydronium.Core;

/// <summary>
/// Tracks the syntax node currently being lowered, so that the closures, blocks and instructions
/// created while it is active record it as their <see cref="IMappedToNode.Node"/>.
/// Every closure of one lowering shares the same cursor.
/// </summary>
internal sealed class SyntaxNodeCursor
{
    /// <summary>
    /// The node currently being lowered, if any.
    /// </summary>
    internal LuaSyntaxNode? Node;
}