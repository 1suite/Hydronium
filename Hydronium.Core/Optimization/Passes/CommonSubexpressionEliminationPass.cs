using System.Linq;

using Hydronium.Core.Analysis;
using Hydronium.Core.Instructions;

namespace Hydronium.Core.Optimization.Passes;

/// <summary>
/// Replaces repeated identical pure computations with the first result (CSE).
/// </summary>
public class CommonSubexpressionEliminationPass : IMutationPass
{
    /// <summary>
    /// Runs the pass on <paramref name="closure"/>; returns true when the IR changed.
    /// </summary>
    /// <param name="closure">The closure to optimize.</param>
    /// <returns>True when the pass changed the IR.</returns>
    public bool Run(Closure closure)
    {
        var dominators = new DominatorAnalysis(closure);
        var changed = false;
        var available = new Dictionary<CseKey, AvailableExpression>();

        foreach (var block in dominators.GetPreorder(closure))
        {
            foreach (var instruction in block.Instructions.ToList())
            {
                // Table contents may have been rewritten, so any length read before is stale
                if (MayChangeTableContents(instruction))
                {
                    InvalidateTableDependentExpressions(available);
                }

                // Must be both a candidate and produce a destination
                if (instruction is not ICseCandidateInstruction candidate
                    || instruction is not IAssignationInstruction assignation)
                {
                    continue;
                }

                var key = candidate.GetCseKey();

                if (available.TryGetValue(key, out var existing))
                {
                    if (dominators.Dominates(existing.Destination.GetWriteLocation().Parent, block))
                    {
                        foreach (var read in assignation.Destination.GetReadLocations().ToArray())
                        {
                            read.PatchOperands(assignation.Destination, existing.Destination);
                        }

                        block.RemoveInstructionIfUnused(instruction); // already exists on BasicBlock
                        changed = true;
                        continue;
                    }
                }

                available[key] = new AvailableExpression(assignation.Destination, DependsOnTableContents(candidate));
            }
        }

        return changed;
    }

    private static bool MayChangeTableContents(Instruction instruction)
    {
        // A call or an indexed read can run a metamethod that writes to any table
        return instruction is SetTableInstruction or SetCellInstruction or GetTableInstruction or ICallInstruction;
    }

    private static bool DependsOnTableContents(ICseCandidateInstruction candidate)
    {
        // Only the length operator observes table contents; arithmetic operands are immutable values
        return candidate is UnaryInstruction { Operator: Operator.Length };
    }

    private static void InvalidateTableDependentExpressions(Dictionary<CseKey, AvailableExpression> available)
    {
        foreach (var key in available
            .Where(expression => expression.Value.DependsOnTableContents)
            .Select(expression => expression.Key)
            .ToList())
        {
            available.Remove(key);
        }
    }

    private readonly record struct AvailableExpression(Variable Destination, bool DependsOnTableContents);
}