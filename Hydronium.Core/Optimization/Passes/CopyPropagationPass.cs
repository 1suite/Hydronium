using Hydronium.Core.Analysis;
using Hydronium.Core.Instructions;

namespace Hydronium.Core.Optimization.Passes;

// we reduce all copies of variables (therefore all SetLocalInstructions)
/// <summary>
/// Replaces uses of a copied variable with its source where the copy is still valid.
/// </summary>
public class CopyPropagationPass : IMutationPass
{
    /// <summary>
    /// Runs the pass on <paramref name="closure"/>; returns true when the IR changed.
    /// </summary>
    /// <param name="closure">The closure to optimize.</param>
    /// <returns>True when the pass changed the IR.</returns>
    public bool Run(Closure closure)
    {
        var changed = false;
        var dominators = new DominatorAnalysis(closure);

        bool anyChanged;

        do
        {
            anyChanged = false;

            foreach (var block in closure.Blocks)
            {
                // Read the instruction list once so removals only tombstone: the
                // block then compacts a single time instead of once per removal.
                var instructions = block.Instructions;

                for (var i = instructions.Count - 1; i >= 0; i--)
                {
                    var instruction = instructions[i];

                    if (instruction.IsDead || instruction is not SetLocalInstruction setLocalInstruction)
                    {
                        continue;
                    }

                    anyChanged |= OptimizeAssignment(dominators, block, setLocalInstruction);
                }
            }

            changed |= anyChanged;
        } while (anyChanged);

        return changed;
    }

    private static bool OptimizeAssignment(
        DominatorAnalysis dominators,
        BasicBlock block,
        SetLocalInstruction setLocalInstruction)
    {
        var source = setLocalInstruction.Source;
        var destination = setLocalInstruction.Destination;

        if (source == destination) // no-op
        {
            block.RemoveInstruction(setLocalInstruction);
            return true;
        }

        if (!source.IsFinalized)
        {
            return false;
        }


        var sourceDefinitionBlock = source.GetWriteLocation()?.Parent;

        if (sourceDefinitionBlock is null)
        {
            return false;
        }

        var readLocations = destination.GetReadLocations().ToArray();

        if (readLocations.Length == 0)
        {
            return false;
        }

        var propagatable = new List<Instruction>();

        foreach (var readInstruction in readLocations)
        {
            // Phi candidates read along a specific predecessor edge
            if (readInstruction is PhiInstruction)
            {
                continue;
            }

            // Only propagate if the read is in the same closure.
            if (readInstruction.Parent.AssociatedClosure != block.AssociatedClosure)
            {
                continue;
            }

            if (dominators.Dominates(sourceDefinitionBlock, readInstruction.Parent))
            {
                propagatable.Add(readInstruction);
            }
        }

        if (propagatable.Count == 0)
        {
            return false;
        }

        foreach (var readInstruction in propagatable)
        {
            readInstruction.PatchOperands(destination, source);
        }

        // Only drop the copy if every reader got patched.
        if (propagatable.Count == readLocations.Length)
        {
            block.RemoveInstruction(setLocalInstruction);
        }

        return true;
    }
}