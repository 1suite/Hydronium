# Loop unrolling

`Optimization/Passes/LoopUnrollingPass.cs` (457 lines).

Fully unrolls a `NumericForLoopInstruction` when the loop has exactly the shape the frontend produces and everything is known:

- The CFG shape: preheader to header; header to `{body, exit}`; body to latch; latch back to header. The header contains only phis plus the for terminator, and the counter phi has exactly the preheader and latch candidates.
- Start, limit, and step are constants (`GetRootWriteLocation` resolves to `LoadInteger`/`LoadNumber`), read through `LoopTripCount` (see [Analyses](../analyses.md#looptripcount)), the same definition the execution cost model weights loop bodies with.
- The trip count is between 0 and `MaxTripCount` (16), computed with Luau semantics: step > 0 gives `floor((limit - start) / step) + 1`, step < 0 is mirrored, step 0 gives -1 (zero iterations).
- The body has at most `MaxBodyInstructions` (64) instructions and contains no `Phi` and no `LoadClosure`.

Each iteration becomes a cloned copy of the body in fresh blocks (`Clone` plus manual re-registration of read locations, definitions, and cell references via `InstructionOperands.Of`). The counter is emitted as a `LoadInteger`/`LoadNumber` constant in each copy; loop-carried phis chain from one copy to the next; the preheader jumps to the first copy and the last copy jumps to the exit. Exit phis are retargeted from the header to the last body, and reads of header phis outside the loop are patched (`PatchExitReads`). The header, body, and latch are then torn down (`Disconnect` + `Prune`). The zero-trip case just rewires the preheader straight to the exit. The pass finishes with `closure.PruneStalePhiCandidates()`. Loops it leaves behind keep their trip count for [the execution cost model](../execution-cost-model.md), which weights them by their known count when it is a constant.