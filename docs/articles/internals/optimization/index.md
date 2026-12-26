# The optimization pipeline

## The pass contract

An `IMutationPass` is a single transformation over one closure. The name is deliberate: the pipeline is where optimizations live, but a pass is only required to mutate the IR, so the same contract carries instrumentation or reshaping passes that do not optimize anything:

```csharp
namespace Hydronium.Core.Optimization;

public interface IMutationPass
{
    bool Run(Closure closure);
}
```

`Run` returns whether the IR changed and keeps no state beyond a single `Run` call. Conventions every pass follows:

- Iterate a snapshot of `block.Instructions` before removing; removals tombstone (`IsDead`) and the block compacts lazily on the next read.
- Replace instructions with `PatchInstruction` / `PatchInstructionWithRange` and rebind destinations with `ReplaceWriteLocation`.
- Keep phi candidates in sync with edges (`RetargetPhiCandidates`, `PruneStalePhiCandidates`).
- Insert new instructions relative to the owning block of the instruction being modified, not necessarily the block being iterated.

## The fixpoint loop

`OptimizationPipeline` holds the ordered `Passes` list. `Run(ir)` sweeps every pass over every closure of the IR, repeating until a full sweep changes nothing, then runs one extra clean sweep to confirm:

```mermaid
flowchart TD
    A[Run: verify SSA if enabled] --> B[Sweep: run all passes on all closures]
    B --> C{any pass changed something?}
    C -->|yes| B
    C -->|no, first clean sweep| D[one extra clean sweep]
    D --> E{changed?}
    E -->|yes| B
    E -->|no| F[done]
```

```csharp
using Hydronium.Core;
using Hydronium.Core.Optimization;

using Loretta.CodeAnalysis.Lua;

const string source = "return 1 + 2";

var syntaxTree = LuaSyntaxTree.ParseText(source, LuauFrontend.ParseOptions);
var ir = LuauFrontend.Lower(syntaxTree.GetCompilationUnitRoot());

var pipeline = OptimizationPipeline.CreateDefault();
pipeline.Run(ir);
```

`CreateDefault()` registers the standard 15 passes in an order shared by the CLI and the fuzzer so they cannot drift. To customize, create your own pipeline instance, `new OptimizationPipeline()`, and add the passes you want to its `Passes` list. Passes are always registered on an `OptimizationPipeline` instance like this; they never run standalone and never get their own pipeline subclass. See [Write a custom optimization pass](../../tutorials/custom-pass.md) for a full walkthrough.

`CreateDefault(bool shouldAggressivelyOptimize = false)` takes one option and hands it to the passes that have a choice. `false`, the default the CLI and the fuzzer use, keeps behavior the language can still observe: [dead store elimination](dead-store-elimination.md) keeps a read of a table that nothing uses, because the read can run an `__index` metamethod. `true` lets such a pass drop it, for callers who trade that away for smaller output.

## SSA verification

`pipeline.VerifySsa` is on by default in debug builds. `SsaVerifier.Verify(closure, stage)` then runs after lowering and after **every pass on every closure**, and throws `SsaVerificationException` listing every violation. The verifier checks, per closure:

1. Every block has a terminator, and it is the last entry of `Instructions`; `Successors` exactly matches the terminator's targets; predecessor/successor sets are symmetric.
2. Phis appear only before any non-phi instruction; every predecessor has exactly one candidate; no candidate from a non-predecessor.
3. Every variable is defined exactly once (via `InstructionOperands.Of`) and its write location points at that instruction.
4. Every use is registered in the variable's read locations, is defined in the closure, and is dominated by its definition (same-block uses must come after the definition; phi candidates count as used at the end of their predecessor).

## The cost model

`InlineCostModel` decides whether inlining a closure pays off. `GetClosureCost` delegates to `ExecutionCostModel.GetLocalCost(closure, CostWeights.Legacy)`, which sums each block's cost as `sum(instruction.Cost) * 10^loopDepth` (see [The execution cost model](../execution-cost-model.md)); the thresholds below stay in `InlineCostModel`, because they are policy rather than signal. A call saves `call.Cost - 1`. `ShouldInline` requires `callee.CanInline()` (at most 25 instructions, no variadic use if variadic), then inlines if the cost is at most `AlwaysInlineCost` (25), or at most `MaxInlineCost` (300) when `cost * callSiteCount <= MaxTotalGrowth` (2000).

## The 15 default passes

In pipeline order, each with its own page:

1. [Constant folding](constant-folding.md)
2. [Builtin optimization](builtin-optimization.md)
3. [Loop unrolling](loop-unrolling.md)
4. [Copy propagation](copy-propagation.md)
5. [Local function inlining](local-function-inlining.md)
6. [Dead store elimination](dead-store-elimination.md)
7. [Dead code elimination](dead-code-elimination.md)
8. [Orphaned closure cleanup](orphaned-closure-cleanup.md)
9. [Cell dead store elimination](cell-dead-store-elimination.md)
10. [Block folding](block-folding.md)
11. [Constant substitution](constant-substitution.md)
12. [Unreachable block elimination](unreachable-block-elimination.md)
13. [Cell promotion](cell-promotion.md)
14. [Phi elimination](phi-elimination.md)
15. [Common subexpression elimination](common-subexpression-elimination.md)

## Writing a new pass

Follow the shape of the existing passes: no state beyond one `Run`, snapshot before removing, `PatchInstruction`/`ReplaceWriteLocation` for replacements, and call `closure.PruneStalePhiCandidates()` if you changed edges. Keep custom passes in your project and test them from your own test project. The [custom pass tutorial](../../tutorials/custom-pass.md) shows how to exercise a pass directly using the public API.

One requirement is not optional: **your pass must reach a fixpoint**. `Run` sweeps every pass until a full sweep changes nothing, with no iteration cap. Return `true` only when you actually changed the IR, and make sure each change strictly decreases some measurable quantity (instruction count, number of matching patterns), so repeated runs converge. A pass that keeps changing the IR forever, or returns `true` without changing anything, leaves the program stuck in a cycle of optimization.