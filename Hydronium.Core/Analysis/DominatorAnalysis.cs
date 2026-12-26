namespace Hydronium.Core.Analysis;

/// <summary>
/// Dominator relationships between a closure's blocks, answered in O(1) via dominator-tree stamps.
/// </summary>
public class DominatorAnalysis
{
    // A block dominates another when the other sits inside its subtree of the dominator
    // tree, which the entry and exit stamps of a walk over that tree answer in constant
    // time. Materializing the dominator set of every block instead costs a quadratic
    // amount of memory on the deep control flow of obfuscated sources.
    private readonly Dictionary<BasicBlock, int> _subtreeEntry = [];
    private readonly Dictionary<BasicBlock, int> _subtreeExit = [];
    private readonly Dictionary<BasicBlock, BasicBlock> _immediateDominators = [];
    private readonly BasicBlock _entryBlock;

    /// <summary>
    /// Builds the dominator tree of <paramref name="closure"/>'s blocks.
    /// </summary>
    /// <param name="closure">The closure whose blocks are analyzed.</param>
    public DominatorAnalysis(Closure closure)
    {
        _entryBlock = closure.AssociatedBlock;
        ComputeDominators(closure);
        ComputeDominatorTreeStamps(closure);
    }

    /// <summary>
    /// Whether every path from the entry block to <paramref name="block"/> goes through <paramref name="dominator"/>
    /// </summary>
    /// <param name="dominator">The candidate dominator.</param>
    /// <param name="block">The block to test.</param>
    /// <returns>True when every path from the entry to <paramref name="block"/> goes through <paramref name="dominator"/>.</returns>
    public bool Dominates(BasicBlock dominator, BasicBlock block)
    {
        return _subtreeEntry.TryGetValue(dominator, out var dominatorEntry)
            && _subtreeEntry.TryGetValue(block, out var blockEntry)
            && dominatorEntry <= blockEntry
            && _subtreeExit[block] <= _subtreeExit[dominator];
    }

    // Returns blocks in dominator-tree preorder. 
    // Every block is guaranteed to appear before any block it dominates.
    /// <summary>
    /// Blocks in dominator-tree preorder: each block appears before any block it dominates.
    /// </summary>
    /// <param name="closure">The closure whose entry block roots the tree.</param>
    /// <returns>The blocks in dominator-tree preorder.</returns>
    public IEnumerable<BasicBlock> GetPreorder(Closure closure)
    {
        var children = new Dictionary<BasicBlock, List<BasicBlock>>();

        foreach (var (block, idom) in _immediateDominators)
        {
            if (block == idom)
            {
                continue; // entry block has no parent in the tree
            }

            if (!children.TryGetValue(idom, out var list))
            {
                children[idom] = list = [];
            }

            list.Add(block);
        }

        var visited = new HashSet<BasicBlock>();
        var stack = new Stack<BasicBlock>();
        stack.Push(_entryBlock);

        while (stack.Count > 0)
        {
            var block = stack.Pop();

            if (!visited.Add(block))
            {
                continue;
            }

            yield return block;

            if (children.TryGetValue(block, out var kids))
            {
                foreach (var kid in kids)
                {
                    stack.Push(kid);
                }
            }
        }

        foreach (var block in closure.Blocks)
        {
            if (visited.Add(block))
            {
                yield return block;
            }
        }
    }

    // https://www.cs.tufts.edu/~nr/cs257/archive/keith-cooper/dom14.pdf
    private void ComputeDominators(Closure closure)
    {
        var entryBlock = closure.AssociatedBlock;

        var postOrder = new List<BasicBlock>();
        var visited = new HashSet<BasicBlock>();
        var stack = new Stack<(BasicBlock Block, IEnumerator<BasicBlock> Successors)>();

        stack.Push((entryBlock, entryBlock.Successors.GetEnumerator()));
        visited.Add(entryBlock);

        while (stack.Count > 0)
        {
            var (current, successors) = stack.Peek();

            if (successors.MoveNext())
            {
                var next = successors.Current;

                if (visited.Add(next))
                {
                    stack.Push((next, next.Successors.GetEnumerator()));
                }
            }
            else
            {
                postOrder.Add(current);
                stack.Pop();
            }
        }

        // Reverse post order and map indexes
        var reversePostOrder = new List<BasicBlock>(postOrder);
        reversePostOrder.Reverse();

        var postIndex = new Dictionary<BasicBlock, int>();

        for (int i = 0; i < postOrder.Count; i++)
        {
            postIndex[postOrder[i]] = i;
        }

        _immediateDominators.Clear();

        foreach (var kv in ComputeImmediateDominators(
            entryBlock,
            reversePostOrder,
            postIndex))
        {
            _immediateDominators[kv.Key] = kv.Value;
        }
    }

    // Numbers the dominator tree in depth-first order: a block's entry stamp lands inside
    // the stamps of every block dominating it, and its exit stamp after them.
    private void ComputeDominatorTreeStamps(Closure closure)
    {
        var children = new Dictionary<BasicBlock, List<BasicBlock>>();

        foreach (var (block, immediateDominator) in _immediateDominators)
        {
            if (block == immediateDominator)
            {
                continue; // the entry block is the root of the tree
            }

            if (!children.TryGetValue(immediateDominator, out var list))
            {
                children[immediateDominator] = list = [];
            }

            list.Add(block);
        }

        var stamp = 0;
        var visited = new HashSet<BasicBlock>();

        // Each block is visited twice: once on the way down, which stamps its entry, and
        // once on the way up, which stamps its exit after every block it dominates.
        var stack = new Stack<(BasicBlock Block, bool Leaving)>();
        stack.Push((_entryBlock, false));

        while (stack.TryPop(out var frame))
        {
            if (frame.Leaving)
            {
                _subtreeExit[frame.Block] = stamp++;
                continue;
            }

            if (!visited.Add(frame.Block))
            {
                continue;
            }

            _subtreeEntry[frame.Block] = stamp++;
            stack.Push((frame.Block, true));

            if (children.TryGetValue(frame.Block, out var kids))
            {
                foreach (var kid in kids)
                {
                    stack.Push((kid, false));
                }
            }
        }

        // A block the entry cannot reach belongs to no dominator tree: it only ever
        // dominates itself, so it gets stamps of its own.
        foreach (var block in closure.Blocks)
        {
            if (visited.Contains(block))
            {
                continue;
            }

            _subtreeEntry[block] = stamp++;
            _subtreeExit[block] = stamp++;
        }
    }


    private static Dictionary<BasicBlock, BasicBlock> ComputeImmediateDominators(
        BasicBlock entry,
        List<BasicBlock> reversePostorder,
        Dictionary<BasicBlock, int> postIndex)
    {
        var immediateDominator = new Dictionary<BasicBlock, BasicBlock> { [entry] = entry };
        bool changed;

        do
        {
            changed = false;

            foreach (var block in reversePostorder)
            {
                if (block == entry)
                {
                    continue;
                }

                BasicBlock? newImmediateDominator = null;

                foreach (var predecessor in block.Predecessors)
                {
                    if (!immediateDominator.ContainsKey(predecessor))
                    {
                        continue;
                    }

                    newImmediateDominator = newImmediateDominator == null
                        ? predecessor
                        : Intersect(predecessor, newImmediateDominator, immediateDominator, postIndex);
                }

                if (newImmediateDominator == null)
                {
                    continue;
                }

                if (!immediateDominator.TryGetValue(block, out var current)
                    || current != newImmediateDominator)
                {
                    immediateDominator[block] = newImmediateDominator;
                    changed = true;
                }
            }
        } while (changed);

        return immediateDominator;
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