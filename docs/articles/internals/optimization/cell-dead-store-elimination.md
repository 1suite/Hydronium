# Cell dead store elimination

`Optimization/Passes/CellDeadStoreEliminationPass.cs` (61 lines).

Per block, a forward scan tracks the pending `SetCellInstruction` per cell in a dictionary. A new store to the same cell tombstones the previous one, **unless** a `LoadCellInstruction` of that cell appeared in between (the load may have observed the earlier store). Any `CallInstruction`, `NameCallInstruction`, or for-loop terminator clears the whole map, because a call may run a closure holding the cell. This is the cell counterpart of [dead store elimination](dead-store-elimination.md), with aliasing through the cell making it conservative.
