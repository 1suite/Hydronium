# Tutorial: write a custom optimization pass

This tutorial builds a small but real pass: one that removes self-copies (`SetLocal(v, v)`), where a variable is copied onto itself. It shows the pass contract, how to register the pass, and the one rule that keeps the pipeline from looping forever.

## 1. Implement `IMutationPass`

Install `Hydronium.Core` from NuGet in your own .NET 10 project:

```sh
dotnet add package Hydronium.Core
```

Create `SelfCopyEliminationPass.cs` in that project. You do not need to clone Hydronium or edit its built-in passes.

```csharp
using Hydronium.Core;
using Hydronium.Core.Instructions;
using Hydronium.Core.Optimization;

public sealed class SelfCopyEliminationPass : IMutationPass
{
    public bool Run(Closure closure)
    {
        var changed = false;

        foreach (var block in closure.Blocks)
        {
            // Snapshot before mutating: removals tombstone instructions and the
            // block compacts lazily on the next read of Instructions.
            foreach (var instruction in block.Instructions.ToArray())
            {
                if (instruction is not SetLocalInstruction copy
                    || copy.Source != copy.Destination)
                {
                    continue;
                }

                block.RemoveInstruction(copy);
                changed = true;
            }
        }

        return changed;
    }
}
```

The contract, precisely:

- `Run(Closure)` operates on **one closure**; the pipeline calls it on every closure.
- Return `true` **only if you actually changed the IR**. The return value drives the fixpoint loop, so a wrong `true` is not a cosmetic bug, it can hang the compiler (see the warning below).
- Keep no state beyond a single `Run` call; the same pass instance is reused across closures and sweeps.

Conventions to follow (see [the pipeline page](../internals/optimization/index.md) for why):

- Iterate a snapshot (`ToArray()` copies the live instructions) before removing; removals go through `block.RemoveInstruction`, which tombstones.
- When replacing an instruction, use `block.PatchInstruction(old, replacement)` and rebind the destination with `ReplaceWriteLocation`, so read/write-location bookkeeping stays consistent.
- When inserting new instructions, insert relative to the owning block of the instruction you are modifying, not necessarily the block you are iterating.
- If you change CFG edges, call `closure.PruneStalePhiCandidates()` so phi candidates match the edges.

## 2. Register the pass on an `OptimizationPipeline` you create

In `Program.cs`, [lower the source to `ir`](compile-snippet.md#3-lower-to-ssa-ir), then choose one of the two pipelines below:

```csharp
using Hydronium.Core;
using Hydronium.Core.Optimization;
using Hydronium.Core.Optimization.Passes;

using Loretta.CodeAnalysis.Lua;

const string source = "return 1 + 2";

var syntaxTree = LuaSyntaxTree.ParseText(source, LuauFrontend.ParseOptions);
var ir = LuauFrontend.Lower(syntaxTree.GetCompilationUnitRoot());
```

To run your pass after constant folding, add both passes in that order:

```csharp
var pipeline = new OptimizationPipeline();

pipeline.Passes.Add(new ConstantFoldingPass());
pipeline.Passes.Add(new SelfCopyEliminationPass());

pipeline.Run(ir);
```

Or start from the standard set and insert yours at the right position:

```csharp
var pipeline = OptimizationPipeline.CreateDefault();
pipeline.Passes.Insert(0, new SelfCopyEliminationPass());

pipeline.Run(ir);
```

`pipeline.Run(ir)` then sweeps **all** passes, in list order, over **all** closures of the IR, repeating until a full sweep changes nothing.

## 3. The pass MUST reach a fixpoint

`OptimizationPipeline.Run` loops until a complete sweep reports no changes. That means your pass must be **terminating**: repeated runs on the same closure must eventually return `false`.

- Every `true` you return must correspond to a real change, and the changes must make progress toward a stable state (fewer self-copies, fewer dead instructions, ...). Each sweep that returns `true` must leave the IR strictly closer to a state where your pass returns `false`.
- If your pass can keep changing the IR forever, or returns `true` without changing anything, `Run` never exits and the program is stuck in a cycle of optimization. There is no iteration cap; the fixpoint is the only exit.
- Practical pattern: pick a measurable quantity your pass decreases (instruction count, number of matching patterns) and make sure every change reduces it. The self-copy pass above qualifies: each removal reduces the instruction count, so it converges.

## 4. Test it

In your own xUnit project, add a reference to the project containing the pass. For example, if the two projects are siblings, run this from the test project directory:

```sh
dotnet add reference ../MyCompiler/MyCompiler.csproj
```

Create `SelfCopyEliminationPassTests.cs` there. Build the self-copy explicitly: lowering `x = x` can produce distinct SSA variables, and running the default pipeline would not test your pass in isolation.

```csharp
using Hydronium.Core;
using Hydronium.Core.Ssa;

using Xunit;

public class SelfCopyEliminationPassTests
{
    [Fact]
    public void RemovesSelfCopyAndReachesFixpoint()
    {
        var closure = new Closure(argumentCount: 0, variadicArgumentPresent: false, parent: null);
        var block = closure.AssociatedBlock;
        var value = block.CreateVariable("x");

        var copy = block.InstructionEmitter.SetLocal(value, value);
        var exit = block.InstructionEmitter.Return([], usesVariadic: false);
        var pass = new SelfCopyEliminationPass();

        Assert.Contains(copy, block.Instructions);

        Assert.True(pass.Run(closure));
        Assert.Same(exit, Assert.Single(block.Instructions));

        Assert.False(pass.Run(closure));
        SsaVerifier.Verify(closure, "after self-copy removal");
    }
}
```

Run `dotnet test` from your test project. The first call must remove the copy without touching the return. The second must report no change, so the pipeline can stop.