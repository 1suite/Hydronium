# Cell promotion

`Optimization/Passes/CellPromotionPass.cs` (120 lines).

The inverse of the frontend's capture promotion: when a `Cell` turns out not to need boxing, turn it back into a plain SSA variable. Conditions, for a cell declared by the current closure (`DeclaringClosure == closure`): all references are in the same closure, and there is exactly **one** `SetCellInstruction`. Additionally every `LoadCellInstruction` must be dominated by that store, with a same-block ordering check when they share a block. The pass then patches all reads of each load's destination to the stored value, tombstones the loads and the store, and removes the cell from the closure's `Upvalues`.
