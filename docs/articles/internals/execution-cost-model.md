# The execution cost model

`Analysis/ExecutionCostModel.cs`, with `CostWeights.cs`, `CostGrade.cs`, `BlockCost.cs`, `ClosureCost.cs`, and `LoopTripCount.cs`.

The cost model answers one question (how expensive is this code expected to be at runtime) for every block and every closure, and it answers it the same way for every consumer. It is **signal, not policy**: it publishes graded numbers, and what a consumer does with them (inlining thresholds, protection floors, placement) belongs to that consumer.

The model is versioned: `ExecutionCostModel.Version` is stamped into every `BlockCost` and `ClosureCost`, and it is bumped whenever the formula or the meaning of a field changes. Consumers that depend on the scale can pin the version they were calibrated against.

## Block cost

A block's estimate has two factors:

- `Frequency`: how many times the block is expected to run per entry of its closure.
- `Cost`: the plain sum of `Instruction.Cost` over the block (the same weights every pass already uses).

`Value` is their product, and `Grade` is `Value` placed in one of the five bands.

`Frequency` is built from two independent signals:

- **Loops.** Every natural loop that contains the block multiplies the frequency by that loop's trip count, so nested loops compound. A count that is a compile-time constant comes from `LoopTripCount` (the same analysis the loop unroller uses, so the two always agree). A loop whose bounds are not constant (or that the unroller left behind for being too large) contributes `UnknownTripCount` (10 by default), a zero-step loop is capped at `MaxTripCount`, and a loop known to run zero times multiplies by zero. With `UseTripCounts` off, every loop contributes `DefaultLoopMultiplier` (10) instead, which is the old 10^depth heuristic.
- **Dominance.** A block that post-dominates the entry runs on every path from the entry to an exit, so it is weighted `AlwaysExecutedWeight` (1); a block behind a branch (a loop body, an `if` arm) is weighted `GuardedWeight` (0.5). This is what separates "runs once, always" from "runs once, maybe".

## Closure cost

`LocalCost` is the sum of the closure's block values: what the closure costs per entry, ignoring who calls it.

`Score` then amplifies it by how hot the closure is:

```
Score = LocalCost * clamp(1 + CallerHeatWeight * max(CallerHeat - 1, 0)
                            + IndirectHeatWeight * IndirectShare,
                          1, MaxAmplification)
```

- **`CallerHeat`** comes from the [call graph](analyses.md#callgraphanalysis). Heat is measured in entries of the closure relative to the program running once, so the root closure has heat 1 and a closure called once per root entry has heat 1 as well. The fixpoint (`MaxPropagationHops` iterations) recomputes every closure's heat from the frequency of its call sites times the heat of their callers, so heat flows through as many call layers as the graph has. A recursive edge is damped by `RecursionDamping`. Every closure is floored at one entry, because entry points the analysis cannot see (callbacks a host calls, a chunk loaded by a consumer) still run. Finally, `FanIn` (the number of resolved call sites) multiplies the heat by `min(1 + FanInStep * (fanIn - 1), FanInCap)`: several call sites are several reasons for a closure to be worth its cost, but the boost is capped.
- **`IndirectShare`** is the heat from call sites with no nameable target: a method call, a call through a phi, a parameter, or a reassigned cell. Such a call could reach any closure whose address escaped (the `AddressTakenClosures` of the call graph) so its heat is spread evenly over them and reported separately, rather than silently dropped or charged to nobody.

## Grades

`GradeThresholds` are four ascending numbers, the upper bounds of `Cold`, `Cool`, `Warm`, `Hot`; anything above the last one is `Critical`. Grades are absolute, so a grade means the same thing in every program. `CostWeights.Validate` rejects threshold lists that cannot produce five ordered bands.

## Weights

`CostWeights` holds every number in the formula. Its defaults are the model's own policy; `CostWeights.Legacy` reproduces the pre-existing local cost exactly (instruction costs times 10 per nesting level, no heat terms, no trip counts) and exists so a consumer calibrated against that scale can keep its decisions unchanged.

All weights are dyadic (powers of two and integers) so products and sums stay exact in double precision and do not depend on the order blocks are enumerated in.

## Where it is published

`AnalysisContext` (attached to a `LuauIR` as `ir.Analysis`) caches the analyses the model needs (dominators, post-dominators, natural loops, loop nesting) and owns one `CallGraphAnalysis` and one `ExecutionCostModel`. `OptimizationPipeline.Run` publishes a context before the first sweep and invalidates it after every pass that reports a change, so a consumer always reads a signal that matches the IR it is looking at, and no consumer has to rebuild the same heuristics on its own.

Passes that need the signal implement `IContextualMutationPass`, whose `Run(Closure, AnalysisContext)` overload receives the published context. `OptimizationPipeline.RunOnClosure(Closure)` without a context keeps the plain `IMutationPass.Run(Closure)` contract.

The inliner is the first consumer migrated onto the shared arithmetic: `InlineCostModel.GetClosureCost` now delegates to `ExecutionCostModel.GetLocalCost(closure, CostWeights.Legacy)`, so the frequency and cost math lives in one place while the inliner's own thresholds stay in `InlineCostModel`. Switching the inliner to the default weights is a policy change (it changes inlining decisions) and is deliberately not part of this.
