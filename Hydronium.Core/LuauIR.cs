using System.Collections;

using Hydronium.Core.Analysis;
using Hydronium.Core.Instructions;

using Loretta.CodeAnalysis.Lua;

namespace Hydronium.Core;

/// <summary>
/// The whole lowered program: an entry block and the root closure.
/// </summary>
public sealed class LuauIR(
    BasicBlock entryBlock,
    Closure rootClosure,
    LuaSyntaxNode? node = null) : IMappedToNode
{
    /// <summary>
    /// The entry block of the program.
    /// </summary>
    public readonly BasicBlock EntryBlock = entryBlock;

    /// <summary>
    /// The top-level (main) closure.
    /// </summary>
    public readonly Closure RootClosure = rootClosure;

    /// <summary>
    /// The syntax node the program was lowered from, usually the compilation unit.
    /// </summary>
    public LuaSyntaxNode? Node { get; } = node;

    // Attached by the optimization pipeline before the first sweep, and kept
    // current as passes report changes, so consumers read one shared signal.
    /// <summary>
    /// Analyses of this program, published before the first optimization sweep.
    /// </summary>
    public AnalysisContext? Analysis { get; set; }

    /// <summary>
    /// Every closure in the program, root first, including nested ones.
    /// </summary>
    /// <returns>Every closure in the program, root first.</returns>
    public IEnumerable<Closure> GetAllClosures()
    {
        var visited = new HashSet<Closure>();
        var queue = new Queue<Closure>();
        queue.Enqueue(RootClosure);

        while (queue.Count > 0)
        {
            var closure = queue.Dequeue();

            if (!visited.Add(closure))
            {
                continue;
            }

            yield return closure;

            foreach (var nested in closure.NestedClosures)
            {
                queue.Enqueue(nested);
            }
        }
    }

    /// <summary>
    /// Every block of every closure in the program.
    /// </summary>
    /// <returns>Every block of every closure in the program.</returns>
    public IEnumerable<BasicBlock> GetAllBlocks()
    {
        return GetAllClosures().SelectMany(c => c.Blocks);
    }
}