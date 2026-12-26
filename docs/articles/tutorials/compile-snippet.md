# Tutorial: compile and optimize a snippet

This walks through the whole pipeline on a Luau snippet, from source text to emitted Luau. It is the same code path the CLI uses (`CliPipeline`), just spelled out.

## 1. Set up the project

From your .NET 10 console project directory, install the two Hydronium packages from NuGet:

```sh
dotnet add package Hydronium.Core
dotnet add package Hydronium.Emitters
```

`Hydronium.Core` brings in `Loretta.CodeAnalysis.Lua` transitively. You do not need a separate parser package reference.

## 2. Parse

Put the following steps in `Program.cs`. The imports here cover the default pipeline through emission.

```csharp
using System;
using System.IO;
using System.Linq;

using Hydronium.Core;
using Hydronium.Core.Optimization;
using Hydronium.Emitters.IR;
using Hydronium.Emitters.Luau;

using Loretta.CodeAnalysis;
using Loretta.CodeAnalysis.Lua;

const string source = "return 1 + 2";

// Use the emitter's syntax options, including integer suffixes.
var parseOptions = LuauFrontend.ParseOptions;
var syntaxTree = LuaSyntaxTree.ParseText(source, parseOptions);

var errors = syntaxTree.GetDiagnostics()
    .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
    .ToList();

if (errors.Count > 0)
{
    throw new InvalidDataException(string.Join("\n", errors));
}
```

## 3. Lower to SSA IR

```csharp
var ir = LuauFrontend.Lower(syntaxTree.GetCompilationUnitRoot());
```

Inspect it before optimizing if you want: `new PseudoEmitter().Emit(ir.RootClosure)` prints the whole IR as pseudo-Lua and does not modify it.

## 4. Optimize

```csharp
var pipeline = OptimizationPipeline.CreateDefault();
pipeline.Run(ir);
```

`CreateDefault()` gives you the standard 15 passes in their usual order, run to a fixpoint. To run your own selection instead, create the pipeline yourself and add passes (see [Write a custom optimization pass](custom-pass.md)). Add `using Hydronium.Core.Optimization.Passes;` to the imports and replace the step above with:

```csharp
var pipeline = new OptimizationPipeline();

pipeline.Passes.Add(new ConstantFoldingPass());
pipeline.Passes.Add(new DeadCodeEliminationPass());

pipeline.Run(ir);
```

## 5. Emit

```csharp
// Optional: keep the returned string to inspect the IR before emission.
_ = new PseudoEmitter().Emit(ir.RootClosure);

// Luau emission destroys SSA, so run it once, last.
string luau = new LuauEmitter().Emit(ir.RootClosure);
Console.WriteLine(luau);
```

Order matters: `PseudoEmitter` never touches the IR, but `LuauEmitter.Emit` destructs SSA as a side effect, so call it exactly once and after any preview.

## Full listing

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

var parseOptions = LuauFrontend.ParseOptions;
var syntaxTree = LuaSyntaxTree.ParseText(source, parseOptions);

foreach (var diagnostic in syntaxTree.GetDiagnostics())
{
    if (diagnostic.Severity == DiagnosticSeverity.Error)
    {
        throw new InvalidDataException(diagnostic.ToString());
    }
}

var ir = LuauFrontend.Lower(syntaxTree.GetCompilationUnitRoot());

var pipeline = OptimizationPipeline.CreateDefault();
pipeline.Run(ir);

// Optional: keep the returned string to inspect the IR before emission.
_ = new PseudoEmitter().Emit(ir.RootClosure);

// Luau emission destroys SSA, so run it once, last.
string luau = new LuauEmitter().Emit(ir.RootClosure);
Console.WriteLine(luau);
```

## Verifying the result

Two cheap checks, both used by the test suite and the fuzzer:

- Re-parse the emitted Luau with Loretta and assert there are no error diagnostics (round-trip).
- In debug builds, `pipeline.VerifySsa` already ran `SsaVerifier` after lowering and after every pass; you can also call `SsaVerifier.Verify(closure, "manual check")` yourself.
