# Semantic analyses

`Hydronium.Core.Analysis` describes a **stable SSA program**, not the legality of a particular rewrite. Facts are about normal completion unless stated otherwise. A known result is not proof of termination, purity, reachability, lack of exceptions, or freedom to change evaluation order. A possible effect is not proof that the effect happens. Unknown is never a negative answer.

## Query a program

The following is a complete .NET 10 console program with a reference to `Hydronium.Core`. It reads the lowered IR before SSA destruction. Query the actual SSA values at the point of interest, not names from source. Keep references to frequently used analyses instead of requesting them inside a tight loop.

```csharp
using System;
using System.Linq;

using Hydronium.Core;
using Hydronium.Core.Analysis;
using Hydronium.Core.Instructions;

using Loretta.CodeAnalysis.Lua;

const string source = """
    local values = { 7 }
    local first = values[1]

    for i = 1, 7, 2 do
        local scaledIndex = 3 * i + 4
    end

    return values, nil, first
    """;

var syntaxTree = LuaSyntaxTree.ParseText(source, LuauFrontend.ParseOptions);
var ir = LuauFrontend.Lower(syntaxTree.GetCompilationUnitRoot());

var root = ir.RootClosure;
var context = ir.Analysis ??= new AnalysisContext(ir);

var defUse = context.GetDefUse(root);
var read = defUse.Instructions
    .OfType<GetTableInstruction>()
    .Single();

var memory = context.GetMemorySsa(root);
var shape = context.GetTableShapes(root).Before(read.Table, read);

Console.WriteLine($"{shape.Kind}: {memory.Initialization(read)}");

foreach (var write in memory.ReachingDefinitions(read))
{
    Console.WriteLine(write.GetType().Name);
}

Console.WriteLine($"Entry also possible: {memory.MayReachEntry(read)}");
Console.WriteLine($"Uses of the result: {defUse.Uses(read.Destination).Count}");
Console.WriteLine($"Access effects: {context.GetEffects(root).Get(read)}");

var summary = context.Summaries.Get(root);
Console.WriteLine(
    $"Minimum results: {summary.MinimumReturnCount}, second: {summary.GetReturnType(1)}");

var loops = context.GetLoopDependences(root);
var scalarEvolution = context.GetScalarEvolution(root);

foreach (var header in loops.Headers)
{
    if (scalarEvolution.TryGetTripCount(header, out var tripCount))
    {
        Console.WriteLine($"Body entries per loop invocation: {tripCount}");
    }
}
```

A raw field can be known to be present while the general instruction classifier still reports possible dispatch. Inspect both. An empty reaching-definition list alone does not exclude live-on-entry memory. To compare locations in the same example, use the alias analysis rather than record equality:

```csharp
var field = MemoryLocation.Table(read.Table, read.Key);
var comparison = context.GetAliases(root).Compare(field, memory.Location(read));

Console.WriteLine(comparison);
```

## Ownership, trust and invalidation

* Use one `AnalysisContext` per program and trust contract. The original constructor is conservative. **Only** use `new AnalysisContext(ir, null, trustBuiltins: true)` if every `FastCallInstruction` is guaranteed to resolve to the original Luau builtin and lookup cannot fail or run user code. The name alone is not evidence. Ordinary globals, calls, method calls and callable tables remain untrusted. No source annotation is a runtime check.
* `OptimizationPipeline.Run` shares `ir.Analysis` and invalidates after a pass reports mutation. Outside that contract, finish the edit, repair SSA and CFG metadata, and call `context.Invalidate(changedClosure)` **before** the next query. This includes operands, tombstones, phi candidates, edges, captures, cell accesses and call targets. Use `context.InvalidateAll()` for structural edits, multiple changed closures or uncertain ownership. Raw edits are not watched. Invalidate each independent context. Discard old results, enumerators and position handles; some refer directly to IR objects.
* A changed closure loses its structural caches. Every invalidation drops all semantic results and advances `Generation` for the graph and cost model. This deliberately covers dependencies through nested closures, shared cells and indirect targets without a fragile reverse dependency registry. Only rebuilding is lazy. Cache keys use closure identity, not mutable structural hashes.
* Construction and lookup are synchronized per context. Cold construction serializes; published semantic facts support concurrent readers on unchanged IR. Per-header facts use thread-safe lazy publication. Treat returned collections as read-only. Do not edit, compact, emit destructively, invalidate, or run passes concurrently with readers. This is not a concurrency guarantee for existing consumers such as the cost model. Queries skip tombstones without compacting blocks. Virtual post-dominator edges never enter application successor sets.
* Require well-formed SSA with reciprocal CFG edges, current closure ownership, ordered instructions and consistent operand metadata. Consumer instructions must expose operands through `IOperandsInstruction`; unsupported shapes fail explicitly rather than hiding uses. Do not query after phi elimination or closure teardown. Use positions from the queried closure. Set membership, not enumeration order of an unordered set, is the contract.

## What the queries mean

The [structural analyses](analyses.md) already supply dominance, post-dominance, natural loops, nesting, call sites and costs. Operand metadata, variable read/write lists, `Cell` and capture scanning are existing inputs. Copy propagation, CSE, dead-store elimination, cell promotion, builtin specialization, loop unrolling and emitter liveness previously answered narrower questions for their own purposes. Cost-model trip estimates are not arithmetic proofs. None of the following queries runs a transformation.

| Entry on `AnalysisContext` | Principal dependencies and guarantees |
| --- | --- |
| `GetDefUse(c)` | `InstructionOperands` and dominance. `Definition`, all `Definitions`, `Operands`, and `Uses` preserve multiplicity and incoming phi edges. `Accesses(cell)` is separate from SSA. `ConsumesSpread` and `SpreadProducer` distinguish an implicit open tail from named destinations; no adjacent producer may mean `...`. |
| `GetTypes(c)` | Def-use. `Get` returns a `RuntimeTypes` union; `GetAt` also uses unique incoming guards, including truthiness, nil comparisons and trusted `type` checks. False is Boolean, not nil. Tags grow from bottom; unseeded components widen to unknown. Distinct integer-library, vector and binary64 tags. |
| `GetEffects(c)` | Types. `Get(instruction)`, `Get(block)` and `Total` union independent `Effects` flags. Memory includes globals, cells and buffers. Calls, allocation, possible metamethods, user code, errors, suspension, runtime observations and nondeterminism are separate. Unresolved dispatch includes all effects, including protected calls and timer, collector and random reads. `Throw` excludes resource exhaustion. |
| `GetAliases(c)` | Def-use, types and CFG cycles. `Compare` tracks possible origins through copies and phis within an invocation. It compares raw identities or primitive keys, not Luau `==`. A repeated allocation site does not name one object. Compare `MemoryLocation.Table`, `Captured`, `Global` or half-open `Buffer` extents separately. `MustAlias` requires identical regions; partial overlaps are `MayAlias`. Logical global bindings assume the same environment. |
| `GetEscapes(c)` | Def-use, types and nested live cell accesses. `IsAllocation`, `MayEscape` and `GetReasons` separate allocation from exposure. A flow-insensitive graph propagates sink flags through aliases, aggregate keys/values, cycles and captures; capture itself counts. Privacy never excludes observable allocation. |
| `GetRanges(c)` | Def-use and types. `Get` distinguishes unreachable, unknown, NaN-only and ordered ranges. Track both zero signs, possible fractions, infinities, integrality and exact integer operations. See numeric limits below. |
| `GetLiveness(c)` | Def-use and effects. `LiveIn`, `LiveOut`, `Before`, `After`, `OnEdge`, `AcrossCalls`, `AcrossSuspension`, `AcrossBackEdges` describe SSA variables. Phi groups are parallel; uses occur on selected incoming edges. Not object retention, implicit spread contents or cell lifetimes. |
| `GetMemorySsa(c)` | Def-use, types, aliases and effects. A single memory partition uses instruction versions and block entry joins. `Definitions`, `Uses`, `Joins`, `Location`, `MayClobber`, `ReachingDefinitions`, `MayReachEntry`, `Initialization` do not insert IR. Backward walks visit versions once, skip disjoint writes and stop at complete overwrites. Unknown callbacks are clobbers. Definite presence/deletion is limited to proven strong raw reads; weak tables can lose fields. |
| `Captures` | Program-wide def-use, dominance and escape. `GetCapturedCells`, `Get`, `ShareLogicalCell`, `MayEscape` and `IsCaptured` describe lexical slots, carriers and possible dynamic boxes. `GetCallbackSites` follows explicit references via copies, phis and cells, not every possible call through a heap load or spread. |
| `Summaries.Get(c)` | Call graph, def-use, types, effects and escape. `FunctionSummary` tracks named arguments, input variadicity, min/max actual returns, open tails, nil-padded types, returned arguments and fresh results, mutation/exposure and transitive effects. Positions start at zero. Fresh results may alias each other or be published. Any object write may mutate any aliased argument. |
| `GetLoopDependences(c)` | Natural loops, dominance, def-use, effects, types and Memory SSA. Headers, latches, exits, back edges, carried SSA, invariants and `LoopInduction` are relative to the selected loop. `GetCarriedMemory` streams possible dependence pairs, including nested accesses. Enumeration can be quadratic. A recurrence does not imply progress or execution. |
| `GetScalarEvolution(c)` | Loop dependences, ranges, effects, natural loops and dominance. `TryGetTripCount` and `TryGetAffine` prove a restricted numeric-for subset. Failure means unknown, not zero. |
| `GetTableShapes(c)` | Def-use, types and effects. `Before` and `After` follow fresh tables and direct aliases within one block, using persistent field maps. Inspect `TableField.Initialization` and `MayContainReference`; a recorded nil is a deletion. Dynamic writes discard previous keys, and uncertain dispatch, indirect writes or block boundaries can discard the shape. Metatables can invalidate even raw proofs. No assumption about `#`, holes or iteration order. |

## Convergence and precision

Value-flow worklists propagate finite sets of tags, origins, reasons and live variables. Recursive summaries use a reverse caller worklist across strongly connected components, not recursive cache initialization. A graph target is checked against the actual callee definition and possible cell stores. Unresolved calls remain opaque. A recursive result starts with no known normal return, not a fabricated zero-length return. The tracked prefix is bounded by the sum of maximum explicit return prefixes across closures; growing recursive tails become open. A missing slot is nil on a shorter closed path and unknown in an open tail. No summary proves termination.

Numeric propagation starts at unreachable definitions and adds executable edges. After two changes at a phi, moving endpoints widen to infinity, optionally first to a **fixed** numeric-for exit threshold. Every SSA cycle passes through a phi. Unsupported operations lose precision rather than assuming real arithmetic. `IsIntegral` does not mean exact: `2^53 + 1` can round to `2^53`. `IsExactInteger` describes the tracked expression, not a license to reassociate. Check signed zero and NaN separately. Ranges describe binary64 results, not distinct integer-library values.

Scalar evolution checks exact constant control values, monotone progress and the final failed-test update using wider integer arithmetic. It rejects early exits, possible calls, errors, suspension and internal cycles. It checks every supported affine intermediate against the consecutive binary64 integer domain. `AffineRecurrence` describes the mathematical integer on body iteration `k` when evaluated; it does not preserve zero signs or describe the final failed test. Fractional steps, nonlinear relations and general symbolic bounds are not certified.

## Measurement snapshot

One local Release measurement (SDK 10.0.404, tiered compilation disabled). The lowered workload contained 42 closures, 735 blocks and 4,347 instructions: a captured table, recursive multi-result call, two nested numeric loops with conditional writes and an unknown callback, 40 closures stored in the table, and 300 assignments of the form `t[k] = (t[k + 1] or k) + k` with literal indices. These are measurements of this workload, not thresholds or speedup claims.

| Operation | Median elapsed | Managed bytes allocated |
| --- | ---: | ---: |
| Parse, lower, default pipeline on `db7da41` | 22.582 ms | 14,962,864 |
| Same pipeline, new analyses unused | 21.554 ms | 14,962,904 |
| Same pipeline, then request all analyses for all closures | 39.941 ms | 26,560,568 |
| Fresh context, all closures on already lowered SSA | 18.891 ms | 14,090,856 |
| Warm root queries, per batch of 13 | 0.336 µs | 0 |
| Invalidate root, then requery all closures | 16.586 ms | 13,978,648 |
| 1,000 warm root batches, serial / four workers sharing cache | 0.339 / 0.931 ms | 0 / 2,032 |
| Four fresh contexts, root queries, serial / four workers | 66.255 / 42.672 ms | 51,141,016 / 51,143,320 |

Timing used `Stopwatch` and process-wide `GC.GetTotalAllocatedBytes(true)` deltas, three warmups, forced collection before sampling, then 11 samples. Warm latency is amortized over 1,000 batches. Each batch requests all 13 entries including program summaries and capture analysis, probing trip counts for each header, not enumerating every possible dependence or reaching-definition query. Compilation excludes emission. Median populated root invalidation alone was 0.3 µs over 21 samples. One extra fully populated context retained approximately 4,568,584 managed bytes by full-GC heap difference. Process peak working set during the benchmark was 124,977,152 bytes, including runtime and compilation. Shared lookup contention and parallel scheduling matter at these latencies; reuse published result objects on hot paths.
