using System.Runtime.CompilerServices;

using Hydronium.Core.Instructions;

namespace Hydronium.Core.Optimization.Passes;

// Fully tears down closures that have become unreachable
/// <summary>
/// Tears down closures that are no longer referenced from anywhere.
/// </summary>
public class OrphanedClosureCleanupPass : IMutationPass
{
    /// <summary>
    /// Runs the pass on <paramref name="closure"/>; returns true when the IR changed.
    /// </summary>
    /// <param name="closure">The closure to optimize.</param>
    /// <returns>True when the pass changed the IR.</returns>
    public bool Run(Closure closure)
    {
        var changed = false;

        foreach (var nested in closure.NestedClosures)
        {
            if (nested.IsTornDown || !nested.IsOrphaned)
            {
                continue;
            }

            Teardown(nested);
            changed = true;
        }

        return changed;
    }

    private static void Teardown(Closure orphan)
    {
        orphan.IsTornDown = true;

        foreach (var block in orphan.Blocks.ToList())
        {
            foreach (var instruction in block.Instructions.ToList())
            {
                instruction.RemoveAllReadLocations();
            }

            block.Instructions.Clear();

            if (block.Terminator is not null)
            {
                block.ClearTerminator();
            }
        }

        orphan.Blocks.Clear();

        // A closure nested inside an orphan is transitively dead too
        foreach (var nested in orphan.NestedClosures)
        {
            if (!nested.IsTornDown)
            {
                Teardown(nested);
            }
        }
    }
}