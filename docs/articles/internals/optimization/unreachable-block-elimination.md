# Unreachable block elimination

`Optimization/Passes/UnreachableBlockEliminationPass.cs` (52 lines).

Breadth-first search from `closure.AssociatedBlock` over `Successors`; every block not reached is `Prune()`d (which clears its instructions and terminator and unregisters it from the closure; the entry block can never be pruned). Ends with `PruneStalePhiCandidates` so phi candidates pointing at pruned blocks disappear.
