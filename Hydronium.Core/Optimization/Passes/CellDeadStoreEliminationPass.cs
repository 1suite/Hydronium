using Hydronium.Core.Instructions;

namespace Hydronium.Core.Optimization.Passes;

/// <summary>
/// Removes stores to captured cells that are never read afterwards.
/// </summary>
public class CellDeadStoreEliminationPass : IMutationPass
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
            changed |= EliminateDeadStores(block);
        }

        return changed;
    }

    private static bool EliminateDeadStores(BasicBlock block)
    {
        var changed = false;

        var stores = new Dictionary<Cell, SetCellInstruction>();

        foreach (var instruction in block.Instructions.ToList())
        {
            switch (instruction)
            {
                case SetCellInstruction store:
                    if (stores.TryGetValue(store.Cell, out var previousStore))
                    {
                        block.RemoveInstruction(previousStore);
                        changed = true;
                    }

                    stores[store.Cell] = store;
                    break;

                case LoadCellInstruction load:
                    stores.Remove(load.Cell);
                    break;

                // A call may invoke a closure holding any live cell as an upvalue, so we must clear the store map to avoid eliminating stores that may be live.
                case CallInstruction:
                case NameCallInstruction:
                case GenericForLoopInstruction:
                case NumericForLoopInstruction:
                    stores.Clear();
                    break;
            }
        }

        return changed;
    }
}