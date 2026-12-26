namespace Hydronium.Core.Optimization.Passes;

/// <summary>
/// Removes blocks not reachable from the closure's entry block.
/// </summary>
public class UnreachableBlockEliminationPass : IMutationPass
{
    /// <summary>
    /// Runs the pass on <paramref name="closure"/>; returns true when the IR changed.
    /// </summary>
    /// <param name="closure">The closure to optimize.</param>
    /// <returns>True when the pass changed the IR.</returns>
    public bool Run(Closure closure)
    {
        var changed = false;

        var reachable = new HashSet<BasicBlock>();
        var worklist = new Queue<BasicBlock>();
        worklist.Enqueue(closure.AssociatedBlock);

        while (worklist.Count > 0)
        {
            var block = worklist.Dequeue();

            if (!reachable.Add(block))
            {
                continue;
            }

            foreach (var successor in block.Successors)
            {
                worklist.Enqueue(successor);
            }
        }

        foreach (var block in closure.Blocks.ToList())
        {
            if (reachable.Contains(block))
            {
                continue;
            }

            block.Prune();
            changed = true;
        }

        if (changed)
        {
            closure.PruneStalePhiCandidates();
        }

        return changed;
    }
}