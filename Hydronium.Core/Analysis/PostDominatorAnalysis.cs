using Hydronium.Core.Instructions;

namespace Hydronium.Core.Analysis;


/// <summary>
/// Post-dominator relationships between a closure's blocks.
/// </summary>
public class PostDominatorAnalysis
{
    private readonly BasicBlock _virtualExit;

    private readonly Dictionary<BasicBlock, HashSet<BasicBlock>> _postDominators = [];
    private readonly Dictionary<BasicBlock, BasicBlock> _immediatePostDominators = [];

    /// <summary>
    /// Builds the post-dominator tree of <paramref name="closure"/>'s blocks.
    /// </summary>
    /// <param name="closure">The closure whose blocks are analyzed.</param>
    public PostDominatorAnalysis(Closure closure)
    {
        // The virtual exit is a scratch block: it must not join the closure's
        // block set, or analysing a closure would mutate the IR being analysed.
        _virtualExit = new BasicBlock(closure, null, register: false);

        // AddPredecessor also edits the real successor sets, invalidating active readers.
        // Keep both halves of each synthetic edge entirely inside this analysis.
        _virtualExit.Predecessors.UnionWith(FindExitBlocks(closure));
        _postDominators = ComputePostDominators(closure);
    }

    /// <summary>
    /// Whether every path from <paramref name="block"/> to an exit goes through <paramref name="postDominator"/>.
    /// </summary>
    /// <param name="postDominator">The candidate post-dominator.</param>
    /// <param name="block">The block to test.</param>
    /// <returns>True when every path from <paramref name="block"/> to an exit goes through <paramref name="postDominator"/>.</returns>
    public bool PostDominates(BasicBlock postDominator, BasicBlock block)
    {
        return _postDominators.TryGetValue(block, out var set) && set.Contains(postDominator);
    }

    /// <summary>
    /// The immediate post-dominator of <paramref name="block"/>, if any.
    /// </summary>
    /// <param name="block">The block to query.</param>
    /// <returns>The immediate post-dominator of <paramref name="block"/>, if any.</returns>
    public BasicBlock? GetImmediatePostDominator(BasicBlock block)
    {
        return !_immediatePostDominators.TryGetValue(block, out var idom) || idom == block
            ? null
            : idom == _virtualExit ? null : idom;
    }

    private static List<BasicBlock> FindExitBlocks(Closure closure)
    {
        var exits = new List<BasicBlock>();

        foreach (var block in closure.Blocks)
        {
            if (block.Terminator is ReturnInstruction || block.Successors.Count == 0)
            {
                exits.Add(block);
            }
        }

        return exits;
    }

    private Dictionary<BasicBlock, HashSet<BasicBlock>> ComputePostDominators(Closure closure)
    {
        var postOrder = new List<BasicBlock>();
        var visited = new HashSet<BasicBlock> { _virtualExit };
        var stack = new Stack<(BasicBlock Block, IEnumerator<BasicBlock> Predecessors)>();

        stack.Push((_virtualExit, _virtualExit.Predecessors.GetEnumerator()));

        while (stack.Count > 0)
        {
            var (current, predecessors) = stack.Peek();

            if (predecessors.MoveNext())
            {
                var next = predecessors.Current;

                if (visited.Add(next))
                {
                    stack.Push((next, next.Predecessors.GetEnumerator()));
                }
            }
            else
            {
                postOrder.Add(current);
                stack.Pop();
            }
        }

        var reversePostOrder = new List<BasicBlock>(postOrder);
        reversePostOrder.Reverse();

        var postIndex = new Dictionary<BasicBlock, int>();

        for (int i = 0; i < postOrder.Count; i++)
        {
            postIndex[postOrder[i]] = i;
        }

        var immediatePostDominator = new Dictionary<BasicBlock, BasicBlock> { [_virtualExit] = _virtualExit };
        bool changed;

        do
        {
            changed = false;

            foreach (var block in reversePostOrder)
            {
                if (block == _virtualExit)
                {
                    continue;
                }

                BasicBlock? candidate = _virtualExit.Predecessors.Contains(block) ? _virtualExit : null;

                foreach (var successor in block.Successors)
                {
                    if (!immediatePostDominator.ContainsKey(successor))
                    {
                        continue;
                    }

                    candidate = candidate == null
                        ? successor
                        : Intersect(successor, candidate, immediatePostDominator, postIndex);
                }

                if (candidate == null)
                {
                    continue;
                }

                if (!immediatePostDominator.TryGetValue(block, out var current) || current != candidate)
                {
                    immediatePostDominator[block] = candidate;
                    changed = true;
                }
            }
        } while (changed);

        _immediatePostDominators.Clear();

        foreach (var kv in immediatePostDominator)
        {
            _immediatePostDominators[kv.Key] = kv.Value;
        }

        // The post-dominator set of a block is its chain of immediate
        // post-dominators, so it is read off the tree directly instead of being
        // built in an order the tree does not guarantee for cyclic control flow.
        // Walking the chain also keeps the answer total: a block with no
        // immediate post-dominator (an endless loop) post-dominates only itself.
        var dominator = new Dictionary<BasicBlock, HashSet<BasicBlock>>();

        foreach (var block in closure.Blocks)
        {
            var chain = new HashSet<BasicBlock> { block };
            var current = block;

            while (immediatePostDominator.TryGetValue(current, out var immediate)
                && immediate != current
                && chain.Add(immediate))
            {
                current = immediate;
            }

            chain.Remove(_virtualExit);
            dominator[block] = chain;
        }

        dominator.Remove(_virtualExit);

        return dominator;
    }

    private static BasicBlock Intersect(
        BasicBlock a,
        BasicBlock b,
        Dictionary<BasicBlock, BasicBlock> idom,
        Dictionary<BasicBlock, int> postIndex)
    {
        while (a != b)
        {
            while (postIndex[a] < postIndex[b])
            {
                a = idom[a];
            }

            while (postIndex[b] < postIndex[a])
            {
                b = idom[b];
            }
        }

        return a;
    }
}