# Dead code elimination

`Optimization/Passes/DeadCodeEliminationPass.cs` (228 lines).

Fixpoint over blocks with `JumpIfInstruction` terminators:

1. **Degenerate branch**: if both targets are the same block, replace the `JumpIf` with a plain `Jump`.
2. **Known condition**: if the condition's truthiness is statically known (`Variable.IsTruthy`, e.g. a constant or a `NewTable`), remove the branch and disconnect/prune the dead side. A guard (`DefinesVariablesReadOnOtherEdges`) prevents pruning a dead block whose defined variables are read by phis on other edges. The known side is then either spliced directly into the current block (`SpliceInstructions`) or, when it starts with phis or has other predecessors, kept as a plain `Jump`. Phi candidates in successors are retargeted (`FixPhiNodes`).

Ends with `PruneStalePhiCandidates`.
