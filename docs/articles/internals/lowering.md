# Lowering to SSA IR

`LuauFrontend.Lower` (in `Hydronium.Core/LuauFrontend.cs`, about 2200 lines) takes the parsed compilation unit and returns a `LuauIR`:

```csharp
using System;

using Hydronium.Core;

using Loretta.CodeAnalysis.Lua;

const string source = "return 1 + 2";

var syntaxTree = LuaSyntaxTree.ParseText(source, LuauFrontend.ParseOptions);

var ir = LuauFrontend.Lower(syntaxTree.GetCompilationUnitRoot());
Console.WriteLine($"Root arguments: {ir.RootClosure.ArgumentCount}");
```

## Top level

`Lower` creates the **root closure** as `new Closure(0, true, null, nodeCursor)`: the main chunk has 0 declared arguments and is variadic. Its entry block is the IR's `EntryBlock`. The frontend then:

1. Runs `CaptureScanner.Scan` on the top-level statements to know which names the main chunk captures (none can escape upward, but nested functions may capture main-chunk locals, which matters for cell promotion).
2. Lowers each top-level statement in order into the current block.
3. If the current block is still unterminated, appends `Return([], false)`.
4. Returns `new LuauIR(entryBlock, rootClosure, root)`, the root node being the compilation unit.
5. Clears the node cursor, so anything created afterwards (by an optimization pass) has no source node.

## Frontend state

Lowering is a single pass with mutable cursor state: `_currentClosure`, `_currentBlock`, `_currentScope` (a `VariableEmitter`), plus three stacks:

- `Stack<ContextFrame>`: a `(Closure, BasicBlock, VariableEmitter)` triple saved when descending into a branch body, loop body, or closure and restored afterward.
- `Stack<LoopFrame>`: per-loop `ContinueTarget`/`BreakTarget` blocks, plus the lists of `(block, scope snapshot)` recorded at each `break`/`continue`, used later to build phi candidates.
- `Stack<HashSet<string>>`: per-branch sets of outer-scope names assigned in the branch. When any enclosing branch or loop merge happens, one phi is built per recorded name.

A `SyntaxNodeCursor` completes that state: it holds the syntax node currently being lowered, and every closure, block and instruction created meanwhile records it as its `IMappedToNode.Node`. `At(node)` returns a scope that sets the node and restores the enclosing one on disposal, so the dispatchers (`LowerStatement`, `LowerExpression`, table fields, assignment targets, parameters) only have to wrap their own body, and instructions emitted after a nested call (a `JumpIf` after a lowered condition, a phi at a branch merge) still map to the enclosing statement.

Block helpers: `NewBlock()` shares the current scope; `NewChildBlock()` creates a child `VariableEmitter` chained to the current one (a new lexical scope); `CreateAndLinkChildBlock()` also adds the CFG edge; `MergeBlock(merge, branchExits)` adds a `Jump` from the current block to the merge block if it is unterminated.

## Control flow becomes blocks and phis

Every compound statement follows the same pattern: pre-create blocks, wire edges, lower the sub-statements in a pushed frame, merge, then emit phis at the merge.

An `if/elseif/else` lowers to a diamond:

```mermaid
flowchart LR
    B0[B0: condition in temp] -->|JumpIf cond| B1[then arm]
    B0 -->|falsy| B2[else arm]
    B1 --> B3[merge]
    B2 --> B3
    B3[B3: Phi per overwritten local]
```

Each arm is lowered in its own frame. At the merge block, `EmitBranchPhiNodes` inserts one `Phi` per local that was assigned in an outer scope by any arm, with one `PhiCandidate(value, exitBlock)` per branch exit. If only one branch reaches the merge, the name is simply rebound to that branch's variable, no phi.

Loops are similar but with more moving parts. A numeric for evaluates init/limit/step to temporaries (default step 1), then builds `preheader -> header -> {body, exit}`, with `body -> latch -> header`. The header's terminator is a `NumericForLoopInstruction` emitted by `NumericForLoop(counter, limit, step, bodyBlock, exitBlock)`; the counter itself is a phi with candidates `(init, preheader)` and `(incremented, latch)`, where the latch holds `Binary(counter, step, Plus, incremented)`. Variables assigned inside the loop get a placeholder phi at the header, back-patched with body/continue candidates once those exits are known. `break` records its `(block, scope snapshot)` and jumps to the exit block; the exit block gets an exit phi merging the header value and all break values.

```mermaid
flowchart LR
    pre[preheader: init, limit, step] --> header[header: counter phi + NumericForLoop terminator]
    header -->|body| body[body: loop var bound to counter]
    header -->|exit| exit[exit: exit phis]
    body --> latch[latch: counter += step]
    latch --> header
    body -.->|break| exit
```

While loops put the `JumpIf(condition, body, exit)` in the header; repeat-until puts the phis at the top of the body block (the body *is* the header) and evaluates the condition in a dedicated condition block; generic for evaluates the expression list into `(iterator, state, control)` and uses a `GenericForLoopInstruction` as header terminator, binding the per-iteration loop variables in the body.

## Closures and cells

A function body is lowered recursively by `LowerFunctionBody`: a new `Closure` (argument count plus implicit `self` for methods, variadic flag, parent scope) is created, added to the current closure's `NestedClosures`, `CaptureScanner.Scan` runs on its parameters and body, the cursor switches to the new closure's entry block, parameters are lowered as `LoadArgument(i, temp)` + `DeclareLocal`, the body is lowered, an implicit `Return([], false)` is appended if needed, and the previous cursor is restored. The caller then emits `LoadClosure(closure, temp)` and binds the function's name.

`DeclareLocal` is where cells are born: if the name is in the current closure's `CapturedLocalNames`, the local becomes a `Cell` (`_currentBlock.CreateCell(name)` + `SetCell(cell, value)`); otherwise it is a plain SSA `Variable` (`SetLocal(value, CreateVariable(name))`). Reads and writes of captured names emit `LoadCell`/`SetCell`, and the cell is registered in the reading closure's `Upvalues`. A local function that captures itself gets a placeholder `LoadNil` + `SetCell` before its body so the body can reference it, then the real `SetCell` after the `LoadClosure`.

## Expressions

Every expression lowers into a temporary variable named `temp_{SyntaxNodeKind}_{guid}`:

- Literals: `LoadString` / `LoadNumber` / `LoadInteger` / `LoadNil` / `LoadBoolean`.
- Identifiers: `GetGlobal` for globals, a `SetLocal` copy for locals, `LoadCell` for captured names.
- `a.b` / `a[k]`: `GetTable` / `SetTable`, with a `LoadString` key for member access.
- Binary/unary operators: `Binary` / `Unary` with the `Operator` enum mapped from the syntax token.
- Table constructors: `NewTable(dest, sizeHint)` followed by `SetTable` per field and `AppendListVariadic` for a trailing `...` or call.
- Interpolated strings: `LoadString(template)` + `NameCall(template, "format", arguments, [destination], usesVariadic: false, setsVariadic: false)`.
- Calls: `Call` or `NameCall`, with `usesVariadic`/`setsVariadic` flags for a tail `...` or tail call (a tail call in return position becomes a call with `setsVariadic: true` plus `Return([], true)`).
- If-expressions: the same diamond as if-statements, with a phi for the resulting value.

Assignment evaluates **all** right-hand sides first, then writes the left-hand sides; compound assignment is a read-modify-write (`GetTable`/`SetTable` for element and member targets).
