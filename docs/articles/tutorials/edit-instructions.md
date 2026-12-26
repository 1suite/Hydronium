# Tutorial: edit instructions manually

Optimization passes are just code that edits instructions, so this tutorial shows the IR mutation toolkit directly: walk the IR, replace an instruction in place, and keep the bookkeeping consistent. The example doubles every numeric literal in a program.

Start from a lowered IR (see [Compile and optimize a snippet](compile-snippet.md)). Put the following steps in `Program.cs`:

```csharp
using System;
using System.Diagnostics;

using Hydronium.Core;
using Hydronium.Core.Instructions;
using Hydronium.Core.Ssa;
using Hydronium.Emitters.Luau;

using Loretta.CodeAnalysis;
using Loretta.CodeAnalysis.Lua;

const string source = "return 1 + 2";

var syntaxTree = LuaSyntaxTree.ParseText(source, LuauFrontend.ParseOptions);
var ir = LuauFrontend.Lower(syntaxTree.GetCompilationUnitRoot());
```

## 1. Walk the IR

`ir.GetAllClosures()` yields every closure, root first; `closure.Blocks` is its block list; `block.Instructions` is the live instruction list (reading it compacts away tombstoned instructions).

```csharp
foreach (var closure in ir.GetAllClosures())
{
    foreach (var block in closure.Blocks)
    {
        foreach (var instruction in block.Instructions)
        {
            Debug.WriteLine(instruction.GetType().Name);
        }
    }
}
```

## 2. Replace an instruction in place

`ir.GetAllBlocks()` walks the blocks across all closures. Never mutate an instruction's fields directly. To swap one instruction for another, use `PatchInstruction` (in-place replacement in the owning block) plus `ReplaceWriteLocation` on the destination, then drop the old definition if nothing reads it anymore:

```csharp
foreach (var block in ir.GetAllBlocks())
{
    // PatchInstruction modifies the live list, so iterate a snapshot.
    foreach (var instruction in block.Instructions.ToArray())
    {
        if (instruction is not LoadNumberInstruction load || load.Value == 0)
        {
            continue;
        }

        var replacement = new LoadNumberInstruction(
            load.Value * 2,
            load.Destination,
            block);

        _ = load.Destination.ReplaceWriteLocation(replacement);
        block.PatchInstruction(load, replacement);
        block.RemoveInstructionIfUnused(load);
    }
}
```

The three pieces each matter:

- `destination.ReplaceWriteLocation(replacement)`: the variable's single write location must point at the new instruction (SSA invariant).
- `block.PatchInstruction(old, replacement)`: swaps the entry in the block's list.
- `RemoveInstructionIfUnused(old)`: tombstones the old instruction if no variable reads it anymore.

Read locations are maintained by the instruction types themselves: `PatchOperands(old, new)` on an instruction re-points its operands to a new variable and fixes their read locations, so prefer patching operands over reaching into variables.

## 3. Remove and insert

- **Remove**: `block.RemoveInstruction(instruction)` tombstones (`IsDead`); the block compacts on the next read of `Instructions`. If you remove while iterating, iterate the snapshot.
- **Insert**: use the owning block's `InstructionEmitter` (`block.InstructionEmitter.LoadNumber(1, v)` etc.), with placement modifiers `EmitFirst()`, `EmitAt(i)`, `EmitBeforeTerminator()`. Insert relative to the **owning block** of the instruction you are modifying, which is not necessarily the block you are currently iterating (it can be a different closure's block).
- Creating a variable: `new Variable("name")`, then finalize it with the instruction that defines it (the emitter factories do this for you).

## 4. Verify and emit

After mutating, check SSA invariants and emit:

```csharp
foreach (var closure in ir.GetAllClosures())
{
    SsaVerifier.Verify(closure, "after manual edits");
}

string luau = new LuauEmitter().Emit(ir.RootClosure);
Console.WriteLine(luau);
```

`SsaVerifier.Verify` throws `SsaVerificationException` listing every violation (double definitions, stale write locations, uses without dominating definitions, phi/edge mismatches). Run it after any manual edit; it is the fastest way to catch bookkeeping mistakes. Remember `LuauEmitter.Emit` destructs SSA, so all edits must happen before emission.
