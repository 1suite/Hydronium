# Block folding

`Optimization/Passes/BlockFoldingPass.cs` (316 lines). Fixpoint that restarts on any change, with two transformations:

**Collapse a trampoline.** A block whose only non-phi instruction is a `Jump` is folded into its target. Phi candidates in the target that were keyed by the trampoline are expanded to one candidate per trampoline predecessor, resolving trampoline-phi indirection with `ValueAlongEdge`. Guards: no self-loops, no missing candidates, no escaping trampoline phis when the target has other predecessors, no conflicting direct edges. Predecessor terminators are rewritten directly (deliberately not via `RedirectInstruction`) to keep phi candidates intact.

**Inline a single-predecessor block.** A non-entry block whose only predecessor ends in a `Jump` to it is spliced into the predecessor. First all its phis are resolved: a phi with more than one distinct canonical value makes the pass bail on that block; zero candidates become a `LoadNil`; a single candidate has all reads patched to it. Then `SpliceInstructions` moves the body, edges and phi candidates are retargeted, and the emptied block is pruned. Self-loops are guarded against. Ends with `PruneStalePhiCandidates`.
