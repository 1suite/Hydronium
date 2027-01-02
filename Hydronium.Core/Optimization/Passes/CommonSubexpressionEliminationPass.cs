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
        // Track length expressions separately so table-mutating instructions invalidate in O(1)
        // instead of scanning the entire available dictionary on every call/table access.
        HashSet<CseKey>? tableDependentKeys = null;

        foreach (var block in dominators.GetPreorder(closure))
        {
            foreach (var instruction in block.Instructions.ToList())
            {
                // Table contents may have been rewritten, so any length read before is stale
                if (tableDependentKeys is { Count: > 0 } && MayChangeTableContents(instruction))
                {
                    foreach (var staleKey in tableDependentKeys)
                    {
                        available.Remove(staleKey);
                    }

                    tableDependentKeys.Clear();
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
                        var readsBefore = assignation.Destination.GetReadLocations().Count;
                        foreach (var read in assignation.Destination.GetReadLocations().ToArray())
                        {
                            read.PatchOperands(assignation.Destination, existing.Destination);
                        }

                        block.RemoveInstructionIfUnused(instruction); // already exists on BasicBlock
                        if (assignation.Destination.GetReadLocations().Count < readsBefore || instruction.IsDead)
                        {
                            changed = true;
                            continue;
                        }
                    }
                }

                var dependsOnTable = DependsOnTableContents(candidate);
                available[key] = new AvailableExpression(assignation.Destination, dependsOnTable);
                if (dependsOnTable)
                {
                    tableDependentKeys ??= [];
                    tableDependentKeys.Add(key);
                }
                else
                {
                    tableDependentKeys?.Remove(key);
                }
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

    private readonly record struct AvailableExpression(Variable Destination, bool DependsOnTableContents);
}