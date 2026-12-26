namespace Hydronium.Core.Analysis;

// Natural loops via dominance-based back edges: an edge u -> v is a back
// edge when v dominates u; v is the header, and the body is every block
// that can reach u by walking predecessors without going through v.
/// <summary>
/// Natural loops of a closure: a back edge u -> v is one where v dominates u; v is the header.
/// </summary>
public sealed class NaturalLoopAnalysis
{
    private readonly Dictionary<BasicBlock, HashSet<BasicBlock>> _loopBodies = [];
    private readonly Dictionary<BasicBlock, List<BasicBlock>> _latches = [];

    /// <summary>
    /// All natural-loop header blocks.
    /// </summary>
    public IEnumerable<BasicBlock> Headers => _loopBodies.Keys;

    /// <summary>
    /// Finds natural loops of <paramref name="closure"/>, computing dominators itself.
    /// </summary>
    /// <param name="closure">The closure to analyze.</param>
    public NaturalLoopAnalysis(Closure closure)
        : this(closure, new DominatorAnalysis(closure))
    {
    }

    /// <summary>
    /// Finds natural loops of <paramref name="closure"/> using precomputed <paramref name="dominators"/>.
    /// </summary>
    /// <param name="closure">The closure to analyze.</param>
    /// <param name="dominators">Precomputed dominator analysis of <paramref name="closure"/>.</param>
    public NaturalLoopAnalysis(Closure closure, DominatorAnalysis dominators)
    {
        var entry = closure.AssociatedBlock;

        foreach (var block in closure.Blocks)
        {
            if (!dominators.Dominates(entry, block))
            {
                continue;
            }

            foreach (var successor in block.Successors)
            {
                if (dominators.Dominates(successor, block))
                {
                    RecordBackEdge(header: successor, latch: block);
                }
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="block"/> heads a natural loop.
    /// </summary>
    /// <param name="block">The block to test.</param>
    /// <returns>Whether <paramref name="block"/> heads a natural loop.</returns>
    public bool IsHeader(BasicBlock block)
    {
        return _loopBodies.ContainsKey(block);
    }

    /// <summary>
    /// All blocks in the natural loop for <paramref name="header"/>, including the header itself.
    /// </summary>
    /// <param name="header">The loop header.</param>
    /// <returns>The blocks of the natural loop, header included.</returns>
    public IReadOnlySet<BasicBlock> GetBody(BasicBlock header)
    {
        return _loopBodies.TryGetValue(header, out var body)
            ? body
            : (IReadOnlySet<BasicBlock>)ImmutableHashSetEmpty;
    }

    /// <summary>
    /// Blocks with a back edge to <paramref name="header"/>; empty if it is not a header.
    /// </summary>
    /// <param name="header">The loop header.</param>
    /// <returns>The latch blocks with a back edge to <paramref name="header"/>.</returns>
    public IReadOnlyList<BasicBlock> GetLatches(BasicBlock header)
    {
        return _latches.TryGetValue(header, out var latches) ? latches : [];
    }

    private static readonly HashSet<BasicBlock> ImmutableHashSetEmpty = [];

    private void RecordBackEdge(BasicBlock header, BasicBlock latch)
    {
        if (!_loopBodies.TryGetValue(header, out var body))
        {
            _loopBodies[header] = body = [header];
            _latches[header] = [];
        }

        _latches[header].Add(latch);

        if (body.Contains(latch))
        {
            return;
        }

        var stack = new Stack<BasicBlock>();
        stack.Push(latch);
        body.Add(latch);

        while (stack.TryPop(out var block))
        {
            foreach (var predecessor in block.Predecessors)
            {
                if (body.Add(predecessor))
                {
                    stack.Push(predecessor);
                }
            }
        }
    }
}