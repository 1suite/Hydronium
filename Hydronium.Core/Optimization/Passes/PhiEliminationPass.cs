using Hydronium.Core.Instructions;

namespace Hydronium.Core.Optimization.Passes;

/// <summary>
/// Removes phi instructions by inserting copies on the corresponding predecessor edges.
/// </summary>
public class PhiEliminationPass : IMutationPass
{
    /// <summary>
    /// Runs the pass on <paramref name="closure"/>; returns true when the IR changed.
    /// </summary>
    /// <param name="closure">The closure to optimize.</param>
    /// <returns>True when the pass changed the IR.</returns>
    public bool Run(Closure closure)
    {
        var changed = RemoveDeadPhis(closure);

        foreach (var block in closure.Blocks)
        {
            var instructions = block.Instructions;
            var blockChanged = false;

            for (var i = instructions.Count - 1; i >= 0; i--)
            {
                var instruction = instructions[i];

                if (instruction.IsDead || instruction is not PhiInstruction phiInstruction)
                {
                    continue;
                }

                blockChanged |= Simplify(block, phiInstruction);
            }

            if (blockChanged)
            {
                ReorderPhis(block);
                changed = true;
            }
        }

        return changed;
    }

    // A phi is live once something that is not itself a dead phi reads its
    // destination, so mutually feeding phis (a loop's usual shape) stay dead until
    // a real instruction reads one. Orphans keep their feeding stores alive and
    // make the SSA destructor emit an unread copy.
    private static bool RemoveDeadPhis(Closure closure)
    {
        var phis = closure.Blocks.SelectMany(block => block.Instructions.OfType<PhiInstruction>()).ToList();

        if (phis.Count == 0)
        {
            return false;
        }

        var live = new HashSet<PhiInstruction>();
        var grew = true;

        while (grew)
        {
            grew = false;

            foreach (var phi in phis)
            {
                if (live.Contains(phi))
                {
                    continue;
                }

                foreach (var read in phi.Destination.GetReadLocations())
                {
                    if (read is not PhiInstruction reader || live.Contains(reader))
                    {
                        live.Add(phi);
                        grew = true;
                        break;
                    }
                }
            }
        }

        var changed = false;

        foreach (var phi in phis)
        {
            if (live.Contains(phi) || phi.IsDead)
            {
                continue;
            }

            phi.Parent.RemoveInstruction(phi);
            changed = true;
        }

        return changed;
    }

    private static bool Simplify(BasicBlock block, PhiInstruction phiInstruction)
    {
        // If it has no candidates, we emit a Loadnil
        if (phiInstruction.Candidates.Count == 0)
        {
            var loadNilInstruction = new LoadNilInstruction(phiInstruction.Destination, block);
            phiInstruction.Destination.ReplaceWriteLocation(loadNilInstruction);

            block.PatchInstruction(phiInstruction, loadNilInstruction);
            return true;
        }

        Variable? value = null;
        bool allSelfReferences = true;

        foreach (var candidate in phiInstruction.Candidates)
        {
            if (IsSelfReference(candidate.Value, phiInstruction.Destination))
            {
                continue;
            }

            allSelfReferences = false;

            var canonical = candidate.Value.GetCanonicalVariable();

            if (canonical == phiInstruction.Destination)
            {
                continue; // it canonicalizes to itself, so we can't use it
            }

            if (value is null)
            {
                value = canonical;
            }
            else if (value != canonical)
            {
                return false;
            }
        }

        if (allSelfReferences)
        {
            block.RemoveInstruction(phiInstruction);
            return true;
        }

        if (value is null)
        {
            return false;
        }

        if (value == phiInstruction.Destination)
        {
            var loadNilInstruction = new LoadNilInstruction(phiInstruction.Destination, block);
            phiInstruction.Destination.ReplaceWriteLocation(loadNilInstruction);

            block.PatchInstruction(phiInstruction, loadNilInstruction); // handles RemoveAllReadLocations
            return true;
        }

        var setLocalInstruction = new SetLocalInstruction(value, phiInstruction.Destination, block);
        phiInstruction.Destination.ReplaceWriteLocation(setLocalInstruction);

        block.PatchInstruction(phiInstruction, setLocalInstruction);
        value.AddReadLocation(setLocalInstruction);

        return true;
    }

    private static bool IsSelfReference(
        Variable candidate,
        Variable phiDestination,
        HashSet<Variable>? visited = null)
    {
        if (candidate == phiDestination)
        {
            return true;
        }

        visited ??= [];

        if (!visited.Add(candidate))
        {
            return true;
        }

        try
        {
            if (!candidate.IsFinalized)
            {
                return true;
            }

            var writeLocation = candidate.GetWriteLocation();

            if (writeLocation is SetLocalInstruction setLocal)
            {
                return IsSelfReference(setLocal.Source, phiDestination, visited);
            }

            if (writeLocation is PhiInstruction phi)
            {
                foreach (var innerCandidate in phi.Candidates)
                {
                    if (!IsSelfReference(innerCandidate.Value, phiDestination, visited))
                    {
                        return false;
                    }
                }

                return true;
            }

            return false;
        }
        finally
        {
            visited.Remove(candidate);
        }
    }

    private static void ReorderPhis(BasicBlock block)
    {
        var instructions = block.Instructions; // re-read so tombstones are compacted

        int firstNonPhi = instructions.FindIndex(i => i is not PhiInstruction);

        if (firstNonPhi < 0 || !instructions.Skip(firstNonPhi).Any(i => i is PhiInstruction))
        {
            return; // already grouped
        }

        var reordered = instructions.Where(i => i is PhiInstruction)
            .Concat(instructions.Where(i => i is not PhiInstruction))
            .ToList();

        instructions.Clear();
        instructions.AddRange(reordered);
    }
}