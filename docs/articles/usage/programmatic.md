# Programmatic usage

Install [the Hydronium NuGet packages](../tutorials/compile-snippet.md#1-set-up-the-project) in your .NET 10 project. `Hydronium.Core` includes the Loretta parser as a transitive dependency. `Hydronium.Emitters` provides both the IR preview and Luau output.

```csharp
using System;
using System.IO;

using Hydronium.Core;
using Hydronium.Core.Optimization;
using Hydronium.Emitters.IR;
using Hydronium.Emitters.Luau;

using Loretta.CodeAnalysis;
using Loretta.CodeAnalysis.Lua;

const string source = "return 1 + 2";

// 1. Parse with the same options the emitter targets.
var parseOptions = LuauFrontend.ParseOptions;
var syntaxTree = LuaSyntaxTree.ParseText(source, parseOptions);

foreach (var diagnostic in syntaxTree.GetDiagnostics())
{
    if (diagnostic.Severity == DiagnosticSeverity.Error)
    {
        throw new InvalidDataException(diagnostic.ToString());
    }
}

// 2. Lower to SSA IR.
var ir = LuauFrontend.Lower(syntaxTree.GetCompilationUnitRoot());

// 3. Optimize to a fixpoint in the default pass order.
var pipeline = OptimizationPipeline.CreateDefault();
pipeline.Run(ir);

// 4. Optionally inspect the IR before destructive Luau emission.
_ = new PseudoEmitter().Emit(ir.RootClosure);

var emitter = new LuauEmitter()
{
    Minify = false // Set to true for compact output.
};

string luau = emitter.Emit(ir.RootClosure);
Console.WriteLine(luau);
```

## Notes

- **Emission order.** `PseudoEmitter.Emit` does not mutate the IR, so call it any number of times (for example before and after optimization, as the CLI does). `LuauEmitter.Emit` destructs SSA as a side effect, so emit Luau once, on real still-SSA IR, and last. See [SSA destruction and emission](../internals/emission.md).
- **Custom pipelines.** Create `new OptimizationPipeline()` and add the passes you want to `pipeline.Passes`; each pass is an `IMutationPass` whose `Run(Closure)` returns whether it changed anything. `CreateDefault(shouldAggressivelyOptimize: true)` keeps the standard order but lets the passes drop work the language can still observe, such as a read of a table whose value nothing uses. Set `pipeline.VerifySsa = true` to run `SsaVerifier` after lowering and after every pass (on by default in debug builds). See [the optimization pipeline](../internals/optimization/index.md) and the [custom pass tutorial](../tutorials/custom-pass.md), which also covers the fixpoint requirement every pass must satisfy.
- **Reading the IR.** `ir.GetAllClosures()` walks every closure root first; `ir.GetAllBlocks()` enumerates all blocks. Each `BasicBlock` exposes `Instructions`, `Terminator`, `Predecessors`, `Successors`, and `Comments`; each `Variable` exposes `GetReadLocations()` and `GetWriteLocation()`. See [The IR model](../internals/ir-model.md).
- **Output size.** `LuauEmitter.Minify` writes for size instead of readability: the whole chunk on one line, `,`/`=` instead of `, `/` = `, no comments, and names from a per-closure pool (`a`, `b`, …, `aa`) that are reused once the scope declaring them ends. Names a global of the program uses are skipped, so no local ever shadows one. See [minified output](cli.md#minified-output).
- **Lowering without optimizing.** Skip step 3 and inspect the freshly lowered IR, or call `pipeline.RunOnClosure(closure)` on a single closure.
- **Errors.** Parse errors are Loretta diagnostics (check `syntaxTree.GetDiagnostics()`); lowering throws `InvalidSourceException` on parse errors in the CLI path; SSA violations throw `SsaVerificationException` when `VerifySsa` is on.
