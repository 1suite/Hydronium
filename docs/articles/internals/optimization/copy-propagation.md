# Copy propagation

`Optimization/Passes/CopyPropagationPass.cs` (119 lines).

Runs a fixpoint. For each `SetLocalInstruction` (the IR's copy), iterated back-to-front over a snapshot so removals tombstone cleanly:

- If source and destination differ and the source is finalized, every read of the destination whose parent block is **dominated by the source definition's block** (`DominatorAnalysis.Dominates`) is patched to read the source instead.
- Phi reads and reads in other closures are skipped.
- The copy is removed only if **all** reads were patched; otherwise it stays.
- Self-copies (`source == destination`) are removed outright.

Dominance is what makes this safe: a copy cannot be observed before its source is defined, so rewriting reads in dominated blocks never changes semantics.
