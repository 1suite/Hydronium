using Hydronium.Core.Instructions;

namespace Hydronium.Core.Optimization.Passes;

/// <summary>
/// Removes assignments to variables that are never read afterwards.
/// </summary>
/// <param name="shouldAggressivelyOptimize">
/// Whether a read of a table whose value nothing uses may go too. Reading a table can run an
/// <c>__index</c> metamethod, which may write anywhere or raise, so such a read still does
/// something; only aggressive output trades that away.
/// </param>
public class DeadStoreEliminationPass(bool shouldAggressivelyOptimize = false) : IMutationPass
{
    /// <summary>
    /// Runs the pass on <paramref name="closure"/>; returns true when the IR changed.
    /// </summary>
    /// <param name="closure">The closure to optimize.</param>
    /// <returns>True when the pass changed the IR.</returns>
    public bool Run(Closure closure)
    {
        var changed = false;

        foreach (var block in closure.Blocks)
        {
            // Read the instruction list once so removals only tombstone: the
            // block then compacts a single time instead of once per removal.
            var instructions = block.Instructions;

            for (var i = instructions.Count - 1; i >= 0; i--)
            {
                var instruction = instructions[i];

                if (instruction.IsDead)
                {
                    continue;
                }

                // Do not optimize Phi instructions
                // Will be done in PhiEliminationPass
                if (instruction is PhiInstruction)
                {
                    continue;
                }

                if (instruction is IAssignationInstruction assignationInstruction)
                {
                    if (assignationInstruction.Destination.GetReadLocations().Count != 0)
                    {
                        continue;
                    }

                    // The value of a table read (or of a global, which reads the environment
                    // table) goes unused, but the read itself may run a metamethod, so it stays
                    // unless the IR was built for aggressive output.
                    if (ReadsATable(instruction) && !shouldAggressivelyOptimize)
                    {
                        continue;
                    }

                    block.RemoveInstruction(instruction);
                    changed = true;
                }

                if (instruction is IMultiAssignationInstruction multiAssignationInstruction)
                {
                    var destinations = multiAssignationInstruction.Destinations;

                    // Destinations are positional: destinations[i] receives return value i.
                    // Only a trailing run of dead destinations can be dropped, since removing
                    // one before a live destination would shift it onto an earlier return value.
                    for (int j = destinations.Count - 1; j >= 0; j--)
                    {
                        var destination = destinations[j];

                        if (destination.GetReadLocations().Count != 0)
                        {
                            break;
                        }

                        destinations.Remove(destination);
                        changed = true;
                    }
                }
            }
        }

        return changed;
    }

    // A global read reads the environment table, so it answers to a metatable the same way
    // an indexed read does.
    private static bool ReadsATable(Instruction instruction)
    {
        return instruction is GetTableInstruction or GetGlobalInstruction;
    }
}