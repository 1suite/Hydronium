# The IR model

All IR types live in `Hydronium.Core`. A whole program is one `LuauIR`; everything else hangs off it.

## The container types

- **`LuauIR`** (`LuauIR.cs`): `EntryBlock` (the main chunk's entry `BasicBlock`) and `RootClosure`. `GetAllClosures()` enumerates every closure breadth-first, root first; `GetAllBlocks()` is all closures' blocks.
- **`Closure`** (`Closure.cs`): one function. `ArgumentCount`, `VariadicArgumentPresent`, the entry block `AssociatedBlock`, `NestedClosures`, `Upvalues` (the cells it reads), `CapturedLocalNames`, and `Blocks`. Helpers: `CanInline(threshold = 25)` (instruction count at most 25, and no variadic use if variadic), `GetAllCells()`, `GetAllInstructions()`, `PatchVariables(old, new)`, `PruneStalePhiCandidates()`, `RedirectBlockReferences(old, dest)`, `IsOrphaned` (no `LoadClosure` reads it). A closure tracks its own read locations and throws if a second `LoadClosure` tries to read it (cloning during constant folding may temporarily bend this rule).
- **`BasicBlock`** (`BasicBlock.cs`): `AssociatedClosure`, a fluent `InstructionEmitter`, a `VariableEmitter` scope (shared or own), `Predecessors`/`Successors` (kept symmetric by `AddSuccessor`/`RemoveSuccessor`/...), an optional `Terminator`, and a `Comments` list the emitters print as block-header comments. `GetAllInstructions()` walks the CFG breadth-first from this block; `CanReach(target)` answers reachability.

## Instructions: tombstones and lazy compaction

Removing an instruction does not delete it in place. `RemoveInstruction` sets `Instruction.IsDead`, eagerly unregisters its read locations and clears the destination's write location, and sets a `_needsCompaction` flag. The `Instructions` getter physically removes dead instructions the next time the list is read, so a pass that removes k instructions in a loop pays one O(n) compaction instead of k in-place removals. Always iterate a snapshot (`var snapshot = block.Instructions.ToArray();`) before mutating.

Replacement goes through `PatchInstruction` / `PatchInstructionWithRange`, which swap entries in place and rebind write locations.

Every instruction subtype implements `CloneCore(variableMap, blockMap, parent)` and `PatchOperands(old, new)`, because optimization clones whole closures (inlining, constant folding through `LoadClosure`). `Clone` itself is the non-virtual wrapper: it calls `CloneCore` and copies `Node`, so clones stay mapped to the source construct they came from.

## Variables, cells, and scopes

- **`Variable`** (`Variable.cs`): an SSA value, written exactly once. `Finalize(instruction)` sets the single write location and throws if set twice. Read locations are tracked on the variable (`IReadLocations`), so `GetReadLocations()` tells you every instruction that reads it. `GetCanonicalVariable()` follows `SetLocal` copies and phi candidates to the underlying value; `IsTruthy(out evaluated)` answers constant truthiness (nil and false are falsy).
- The doc comment on `Variable` defines three scope kinds: **block-scoped**, **block-shared** (one closure), and **upvalue** (shared across closures, i.e. a cell).
- **`VariableEmitter`** (same file): the per-closure lexical scope with a parent chain. `Use(name)` resolves a name walking outward (throwing if the name is a cell), `UseCell(name)` resolves cells (returning null if a local shadows the name), `Snapshot()` freezes the chain (used for break/continue exit scopes), `Rebind` re-points a name after a merge.
- **`Cell`** (`Cell.cs`): storage for a captured local. `Name`, `DeclaringClosure`, and a reference list of the `LoadCell`/`SetCell` instructions touching it.

## Instruction kinds

One file per kind in `Hydronium.Core/Instructions/`, all rooted at the abstract `Instruction` (`Cost`, `Parent`, `IsDead`, `Clone`, `PatchOperands`, `RemoveAllReadLocations`):

| Group | Instructions | Cost |
| --- | --- | --- |
| Constants | `LoadNil`, `LoadString`, `LoadNumber` (double), `LoadInteger` (long), `LoadBoolean` | 1 |
| Closures | `LoadClosure` (holds a `Closure` value) | 5 |
| Locals and cells | `SetLocal` (the IR "copy"), `LoadCell`, `SetCell`, `LoadArgument`, `LoadVariadic` | 1 / 3 / 3 / 1 / 3 |
| Globals and tables | `GetGlobal`, `SetGlobal`, `GetTable`, `SetTable`, `NewTable`, `AppendList` (optimizer-only), `AppendListVariadic` | 5 / 5 / 8 / 8 / 10 / 5 / 8 |
| Arithmetic | `Binary`, `Unary` (CSE candidates via `GetCseKey()`) | 2 |
| Calls | `Call`, `NameCall` (`obj:m(...)`), `FastCall` (a builtin, produced by the builtin pass) | 50 / 50 / 25 |
| Terminators | `Jump`, `JumpIf`, `Return`, `NumericForLoop`, `GenericForLoop` | 1 / 3 / 5 / 5 / 5 |
| SSA | `Phi` with `PhiCandidate(value, predecessor)` | 3 |

`InstructionOperands.Of(instruction)` is the single source of truth mapping each instruction to its defined and used variables; `SsaVerifier` and the inliner both rely on it. `InstructionEmitter` (in `Instruction.cs`) is the fluent factory the frontend uses: `Emit<T>` plus one-shot placement modifiers `EmitFirst()`, `EmitAt(i)`, `EmitBeforeTerminator()`; every factory registers read locations on operands and finalizes destinations, and terminators call `block.Terminate(...)`.

## A concrete CFG example

This Luau:

```luau
local x = 1

if x > 0 then
    x = x + 1
else
    x = 0
end

return x
```

lowers to a diamond where the merge block holds a phi for `x`:

```mermaid
flowchart LR
    B0["B0 (entry): LoadNumber(1, t0); SetLocal(t0, x); Binary(x, 0, GreaterThan, t1)"]
    B1["B1: Binary(x, 1, Plus, t2); SetLocal(t2, x'); Jump B3"]
    B2["B2: LoadNumber(0, t3); SetLocal(t3, x''); Jump B3"]
    B3["B3: Phi({B1: x', B2: x''}, x'''); Return({x'''}, false)"]

    B0 -->|"JumpIf(t1)"| B1
    B0 -->|falsy| B2
    B1 --> B3
    B2 --> B3
```

## Source mapping

`IMappedToNode` (`IMappedToNode.cs`) is implemented by `LuauIR`, `Closure`, `BasicBlock` and every `Instruction`. Its single member, `LuaSyntaxNode? Node`, is the Loretta node the element was lowered from, so you can walk the IR and read the source that produced each piece of it:

```csharp
using System;

using Hydronium.Core;

using Loretta.CodeAnalysis.Lua;

const string source = "return 1 + 2";

var syntaxTree = LuaSyntaxTree.ParseText(source, LuauFrontend.ParseOptions);
var ir = LuauFrontend.Lower(syntaxTree.GetCompilationUnitRoot());

foreach (var instruction in ir.EntryBlock.GetAllInstructions())
{
    Console.WriteLine($"{instruction.GetType().Name} <- {instruction.Node}");
}
```

`Node` is `null` when there is no single source node: elements created by an optimization pass, and elements of IR built without going through the frontend. A block maps to the construct that created it (the `while` statement, the `if` statement, the compilation unit for the entry block); an instruction maps to the most precise node being lowered when it was emitted, which is the literal for a `LoadNumber`, the whole expression for a `Binary`, the target for a `SetLocal`, the parameter for a `LoadArgument`, and the enclosing statement for control flow and phis.

## Bookkeeping interfaces

`IReadLocations<T>` (`AddReadLocation`/`RemoveReadLocation`/`GetReadLocations`) and `IWriteLocation` (`GetWriteLocation()`) are what make "who reads this value" a cheap query, and what `SsaVerifier` cross-checks after every pass. Keep them consistent when you mutate the IR: patch operands, re-register read locations, and keep phi candidates in sync with edges (`RemoveSuccessor`, `RetargetPhiCandidates`, `PruneStalePhiCandidates`).
