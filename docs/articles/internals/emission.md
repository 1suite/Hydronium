# SSA destruction and emission

The emitters live in `Hydronium.Emitters` and implement `IEmitter<TContext>` (`string Emit(TContext)`).

## PseudoEmitter: read-only IR dump

`Emitters/IR/PseudoEmitter.cs` prints the whole closure tree as pseudo-Lua. It discovers nested closures through a queue while emitting, so each closure is printed exactly once, and it appends leftover unreachable blocks at the end so nothing is silently dropped. It never mutates the IR, which is why the CLI uses it to preview the IR both before and after optimization.

The format (`PseudoWriter.cs`): each closure is printed as `function Closure_C{id}(Args, VarArg)` with `Args = ...`, `VarArg = ...`, `Upvalues = { ... }` headers; each block as `--; Block B{id} (Entry|Basic)` followed by a `do ... end` body with one `Op(args)` line per instruction (`LoadNumber(0, temp_...)`, `Binary(a, b, Plus, c)`, `Phi({ B0:v1, B7:v2 }, d)`, `NumericForLoop(cnt, limit, step, B2, B3)`, ...). Repeated variable names get `#1`, `#2` suffixes.

## LuauEmitter: destructive Luau emission

`Emitters/Luau/LuauEmitter.cs` lowers an optimized closure tree back to executable Luau. Emission is destructive, so it runs **exactly once per closure, last** on still-SSA IR. Per closure, the preparation phase is:

1. `SsaDestructor.DestructClosure(closure)` (see below).
2. `new ControlFlowBuilder(closure).Structure()` turns the CFG into a structured node tree.
3. Planning passes over the structured tree: `CollectWriteCounts`, `PlanCells`, `PlanLoopHeaders`, `PlanExpressions`, `CollectHoistedVariables`, `PlanSlots`, `PlanDoRanges`.

All of this happens before any printing, so the writer never sees a half-prepared closure.

## SSA destruction

`Ssa/SsaDestructor.cs` exits SSA form in two steps:

**1. Critical-edge splitting.** For every block containing phis, each predecessor with more than one successor gets an empty block inserted between them: the terminator is retargeted to the new block, the phi candidates keyed by the old predecessor are re-keyed to the new one, and the new block ends with a `Jump` to the phi block.

```mermaid
flowchart LR
    subgraph before["before"]
        P[predecessor with 2 successors] --> Q[other successor]
        P --> F[phi block]
    end
    subgraph after["after splitting"]
        P2[predecessor] --> Q2[other successor]
        P2 --> S[empty split block: Jump to phi block]
        S --> F2[phi block: candidate now keyed by split block]
    end
```

**2. Parallel copy insertion.** For each phi block and each (now non-critical) predecessor, a copy `(phi.Destination, candidate.Value)` is emitted on that edge as a raw `SetLocal` before the terminator. Copies are sequentialized cycle-safe (Kahn-style): a copy whose source is not used by any pending copy goes first; otherwise a fresh `temp_SSADestructor_{guid}` breaks the cycle. Finally every phi is removed.

## Structuring the CFG

`ControlFlow/ControlFlowBuilder.cs` recovers a structured tree from the CFG using dominator and natural-loop analysis. Node types (`ControlFlow/Nodes/`): `SequenceNode`, `BasicBlockNode`, `IfNode`, `LoopNode`, `NumericForNode`, `GenericForNode`, `BreakNode`, `ContinueNode`, `FlaggedLoopNode` + `SetFlagNode`.

`StructureRegion` walks blocks linearly; a natural-loop header becomes a loop node, a for-terminator becomes a for node, a `JumpIf` becomes an if node whose merge is the lowest reverse-postorder block reachable from both arms. Inside loops, arms that leave the loop become `BreakNode`s and arms that restart the loop become `ContinueNode`s. When a `break` skips the loop's exit chain, the loop is wrapped in a `FlaggedLoopNode`: the arm sets a flag variable before breaking, and the exit chain is guarded by `if not flag then ... end`, because a source-level `break` lands right after the loop, not on the exit chain blocks.

## Printing: folding, slots, and the 200-local cap

The emitter plans before printing:

- **Inline kinds** decide how far a folded value may travel from its definition to where it is printed again. `Constant` (literals) can repeat anywhere; `Stable` (single-use, position-independent: arguments, pure `Binary`/`Unary`, copies of those) may fold into a later block; `Local` (single-use but observing mutable state: globals, cells, table reads, calls, impure ops) may only fold into a later instruction **of the same block**. `SetLocal` copies become aliases instead of expressions. Table constructors fold their immediately-following `SetTable`/`AppendList` stores back into a literal (`{ 1, 2, x = 3 }`).
- **Loop headers** absorb the preheader copies: `for i = 1, n, 1` instead of `i = 1; for i = i, n do`, and a generic-for's `(iterator, state, control)` call moves into the header (`for k, v in ipairs(t) do`). A loop variable read after the loop keeps a fresh internal name synced to the outer variable each iteration.
- **Slots**: an interference-graph coloring over printed variables, so values never alive at the same time share one `local` declaration at the closure top. Variables whose first write does not dominate all their reads are hoisted to the top. Generated names (`v0`, `a0`, `c0`) are reserved against every global the program touches.
- **The 200 active locals cap**: `LuauWriter.MaxLocalsPerClosure = 200`. If a closure would exceed it, cell live ranges are wrapped in extra `do ... end` scopes (`PlanDoRanges`) so each captured register is freed when its cell dies. `LuauWriter.CheckLocalLimit` throws rather than emit something Luau would reject.

`BlockComments` (default `true`; the CLI's `-b` flag) controls whether blocks are annotated with `--; Bn` markers. A surviving `PhiInstruction` at print time throws: SSA destruction must have run first.

`Minify` (default `false`; the CLI's `-m` flag) changes how the writer prints, not what it prints: indentation and comment lines are dropped, `,`/`=` and bare operators replace `, `/` = `, and `IWriter.ToString` compacts the written lines into one, putting back only the separators two adjacent tokens need (`IWriter.NeedsSeparator`). Names come from the frame's pool instead of `v0`/`a0`: `a`, `b`, …, `z`, `A`, …, `aa`, skipping the program's globals and the keywords, and a name returns to the pool when the scope that declared it closes, so sibling scopes reuse it. Captured locals keep a program-wide `c0`, `c1`, … name, since a nested closure reads them by it.
