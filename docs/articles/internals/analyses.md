# Analyses

`Hydronium.Core/Analysis/` provides the graph and syntax algorithms that lowering, the optimization passes, and the emitters rely on. For SSA value, memory, loop and interprocedural queries, see [Semantic analyses](semantic-analyses.md).

## DominatorAnalysis

`DominatorAnalysis.cs` computes immediate dominators with the Cooper, Harvey, and Kennedy iterative algorithm: DFS postorder from the entry block, reversed into reverse postorder, then a fixpoint where `idom(b)` is the intersection of the already-processed predecessors, using postorder indexes. It then stamps the dominator tree with entry/exit DFS numbers, so `Dominates(a, b)` is an O(1) interval check instead of a set lookup. It deliberately never materializes full dominator sets (that would be quadratic memory).

API: construct with a `Closure`; `bool Dominates(BasicBlock dominator, BasicBlock block)`; `GetPreorder(closure)` yields blocks in dominator-tree preorder (unreachable blocks appended at the end), which is the order CSE walks blocks in.

## PostDominatorAnalysis

`PostDominatorAnalysis.cs` runs the same iterative algorithm on the **reversed** graph, from a virtual exit block linked to every exit block (blocks with a `Return` terminator or no successors). The virtual block is a scratch block: it is created with `register: false`, so analysing a closure never mutates the closure's block set, and building the analysis while enumerating `closure.Blocks` stays safe. Unlike the dominator analysis, it materializes full post-dominator sets, each read off the chain of immediate post-dominators; that keeps the sets correct for cyclic control flow and keeps the queries total (a block with no immediate post-dominator, such as the body of an endless loop, post-dominates only itself). API: `PostDominates(a, b)`, `GetImmediatePostDominator(block)`.

`PostDominates(block, entry)` is the "always executed" test the cost model uses: it answers whether every path from the entry to an exit goes through the block.

## NaturalLoopAnalysis

`NaturalLoopAnalysis.cs` finds natural loops the classic way: an edge u to v is a back edge iff v dominates u; the loop header is v, and the body is the header plus every block that can reach the latch walking predecessors backward. API: `Headers`, `IsHeader(block)`, `GetBody(header)`, `GetLatches(header)`.

## LoopNestingAnalysis

`LoopNestingAnalysis.cs` computes per-block nesting depth with the Wu-Larus localNesting idea: the depth of a block is the number of natural loops containing it. It exposes `GetNestingDepth(block)`, `GetBlockFrequencyCost(block)` = 10^depth, and `GetBlockCost(block)` = sum of instruction costs times 10^depth. That flat heuristic is still exactly what `CostWeights.Legacy` reproduces; the graded signal lives in the [execution cost model](execution-cost-model.md).

## LoopTripCount

`LoopTripCount.cs` is the single definition of "known trip count", shared by the loop unroller (which only duplicates a loop whose count is a small constant) and the cost model, which weights a loop body by how often it runs. `TryGetConstant(variable, out double value)` reads a constant load through `GetRootWriteLocation`; `FromBounds(start, limit, step)` applies Luau semantics (a positive step counts up to `limit`, a negative one down to it, a zero step is unbounded and reports -1); either overload, `TryGet(NumericForLoopInstruction loop, out long tripCount)` or `TryGet(BasicBlock header, out long tripCount)`, resolves the counter's initial value from the header phi candidate whose predecessor is not reachable from the header (every candidate that *is* reachable comes from a latch), falling back to the counter's own constant for a loop that no longer has a phi.

## CalleeResolution

`CalleeResolution.cs` names the target of a call in one place, so the inliner and the call graph cannot drift apart. `ResolveLocal(caller, call)` is the inliner's strict predicate: non-variadic, and the callee's root write is a `LoadClosureInstruction` in the caller's own closure: the condition that keeps the callee's captured cells valid once its body is cloned.

`Resolve(caller, call)` is the wider view used for the graph: it follows the callee through a closure load in an enclosing scope, and through a cell whose only closure-valued store is one closure (a `nil` store alongside it is how a recursive local is pre-initialised, and calling that `nil` would fail, so the closure is still the only reachable target). Everything else comes back as a `ResolvedCallee` carrying an `UnresolvedCalleeReason`: `NotFinalized`, `Dead`, `CalleeIsCell`, `CalleeIsParameter`, `CalleeIsGlobal`, `CalleeIsMethod`, `CalleeIsPhi`, `CalleeIsTornDown`, `CalleeIsOther`. A call that forwards variadic values still names its target (the edge is real) but carries `CalleeIsVariadic` to say it cannot be inlined.

## CallGraphAnalysis

`CallGraphAnalysis.cs` builds the call graph of the whole program from the root closure, so a closure called from a sibling (a callback handed to an enclosing function) still has visible callers. Every live call instruction becomes a `CallSite` with its closure, its block, its `CallSiteKind` (`Direct`, `Builtin`, `Method`, `Unresolved`), the resolved callee if any, the reason if not, and whether the target is read from another closure's scope. Dead instructions are the only ones skipped: a removed instruction cannot run.

Queries: `CallSites`, `GetCallSites(caller)`, `GetCallees(caller)`, `GetCallers(callee)`, `GetFanIn(callee)` (resolved call sites), `GetCallerCount(callee)`, `UnresolvedSites`, `GetUnresolvedSiteCount(caller)`, `HasRecursiveEdge(closure)`, `IsAddressTaken(closure)` and `AddressTakenClosures`.

`IsAddressTaken` walks each closure load's uses: a call's callee slot keeps the closure callable, a copy or a single-closure cell is followed, and anything else (an argument, a table store, a return) means the address escaped. That set is what the cost model spreads indirect heat over: an unresolved call can reach any of them, so assuming it reaches all of them evenly is the documented conservative treatment, and the resulting heat is reported as a separate `IndirectShare` instead of being folded into caller heat.

A closure outside the root's nesting tree cannot be part of the graph, so building the analysis from a nested closure under-reports callers.

## CaptureScanner

`CaptureScanner.cs` works on the **syntax tree**, not the IR. `Scan(parameterNames, body, out capturedLocalNames, out escapingNames)` walks a function body with a stack of bound names: any identifier that is not bound is "escaping"; nested function bodies are scanned recursively and their escaping names are merged upward, becoming `capturedLocalNames` of that nested function if they are bound in an outer scope, otherwise propagating outward. It understands if/elseif/else arms, while, repeat-until (whose condition sees the body's locals), do blocks, numeric and generic for (loop variables are bound in the body scope), local declarations (values are scanned before the names are bound), and local function / function declarations including the implicit `self` of method names.

A second entry point, `CollectAssignedLocalNames(node, assignedNames)`, adds names assigned without a local declaration inside a statement list to a caller-provided `HashSet<string>`. The frontend uses it on loop bodies to find loop-carried variables that need phis at the header.

During lowering, `CapturedLocalNames` is what turns a local into a `Cell` (see [Lowering to SSA IR](lowering.md)).

## AnalysisContext

`AnalysisContext.cs` is the per-program cache: dominators, post-dominators, natural loops and loop nesting per closure, plus a program-wide `CallGraphAnalysis`, `ExecutionCostModel`, and lazy [semantic analyses](semantic-analyses.md). `OptimizationPipeline.Run` publishes it on the IR (`ir.Analysis`) before the first sweep and invalidates it after every pass that reports a change, per closure or wholesale when the set of closures changes, so consumers query one signal instead of rebuilding heuristics. See [the execution cost model](execution-cost-model.md).
