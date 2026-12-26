# Phi elimination

`Optimization/Passes/PhiEliminationPass.cs` (234 lines).

Two phases:

1. **Dead phi removal**, fixpoint liveness: a phi is live if it is read by anything that is not itself a dead phi. Dead phis are tombstoned.
2. **Simplification**, per phi back-to-front:
   - no candidates: replaced by a `LoadNilInstruction`;
   - all candidates self-references: removed;
   - all non-self candidates canonicalize (`GetCanonicalVariable`) to a single value: the phi becomes a `SetLocalInstruction(value, destination, block)` (or a `LoadNil` when the value is the destination itself).

Finally `ReorderPhis` re-groups the surviving phis at the top of their block.

Note that this pass removes phis **in place**; the actual parallel copies on predecessor edges are only inserted later, by `SsaDestructor` at emission time (see [SSA destruction and emission](../emission.md)).
