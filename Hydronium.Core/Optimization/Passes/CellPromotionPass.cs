using Hydronium.Core.Analysis;
using Hydronium.Core.Instructions;

namespace Hydronium.Core.Optimization.Passes;


/// <summary>
/// Promotes captured cells that never escape into plain local variables.
/// </summary>
public class CellPromotionPass : IMutationPass
{
    /// <summary>
    /// Runs the pass on <paramref name="closure"/>; returns true when the IR changed.
    /// </summary>
    /// <param name="closure">The closure to optimize.</param>
    /// <returns>True when the pass changed the IR.</returns>
    public bool Run(Closure closure)
    {
        var changed = false;
        var cellInstructions = new Dictionary<Cell, List<Instruction>>();

        foreach (var block in closure.Blocks)
        {
            foreach (var instruction in block.Instructions)
            {
                Cell? cell = instruction switch
                {
                    SetCellInstruction store => store.Cell,
                    LoadCellInstruction load => load.Cell,
                    _ => null
                };

                if (cell is null)
                {
                    continue;
                }

                if (!cellInstructions.TryGetValue(cell, out var list))
                {
                    cellInstructions[cell] = list = [];
                }

                list.Add(instruction);
            }
        }

        foreach (var (cell, instructions) in cellInstructions)
        {
            // Only the declaring closure attempts promotion for its own cells.
            if (cell.DeclaringClosure != closure)
            {
                continue;
            }

            // If any reference lives in a different closure, it's a genuine
            // upvalue and cannot be promoted.
            if (cell.GetReferences().Any(reference => reference.Parent.AssociatedClosure != closure))
            {
                continue;
            }

            changed |= PromoteCell(closure, cell, instructions);
        }

        return changed;
    }

    private static bool PromoteCell(Closure closure, Cell cell, List<Instruction> instructions)
    {
        var setCellInstrutions = instructions.OfType<SetCellInstruction>().ToList();
        var loadCellInstructions = instructions.OfType<LoadCellInstruction>().ToList();

        // Only handle the single-write shape for now.
        if (setCellInstrutions.Count != 1)
        {
            return false;
        }

        var setCellInstruction = setCellInstrutions[0];
        var value = setCellInstruction.Value;

        var dominators = new DominatorAnalysis(closure);

        foreach (var loadCellInstruction in loadCellInstructions)
        {
            if (!dominators.Dominates(setCellInstruction.Parent, loadCellInstruction.Parent))
            {
                return false;
            }

            if (loadCellInstruction.Parent == setCellInstruction.Parent)
            {
                var setCellIndex = setCellInstruction.Parent.Instructions.IndexOf(setCellInstruction);
                var loadCellIndex = loadCellInstruction.Parent.Instructions.IndexOf(loadCellInstruction);

                if (setCellIndex > loadCellIndex)
                {
                    return false;
                }
            }
        }

        // Rewrite every load to read the stored value directly.
        foreach (var loadCellInstruction in loadCellInstructions)
        {
            foreach (var read in loadCellInstruction.Destination.GetReadLocations().ToArray())
            {
                read.PatchOperands(loadCellInstruction.Destination, value);
            }

            loadCellInstruction.Parent.RemoveInstruction(loadCellInstruction);
        }

        // Remove the store and allocation, the cell is no longer needed.
        setCellInstruction.Parent.RemoveInstruction(setCellInstruction);

        closure.Upvalues.Remove(cell);

        return true;
    }
}