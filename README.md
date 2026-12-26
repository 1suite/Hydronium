<p align="left">
  <img src="images/logo.svg" alt="Hydronium (H₃O) logo" width="220">
</p>

Hydronium is an SSA IR compiler for Luau, written in C# on .NET 10. It takes Luau source code, parses it with Loretta, lowers it into its own SSA-form intermediate representation, runs an optimization pipeline over that IR, and emits Luau source back out.

The whole pipeline:

```mermaid
flowchart LR
    A[Luau source] --> B[Loretta syntax tree]
    B --> C[LuauFrontend]
    C --> D[SSA IR - LuauIR]
    D --> E[OptimizationPipeline]
    E --> D
    E --> F[Emitters]
    F --> G[Luau source]
    F --> H[Pseudo-Lua IR dump]
```

## How it works

**Parsing.** Source text is parsed by Loretta with `LuauFrontend.ParseOptions` (the `LuaSyntaxOptions.Luau` preset, plus the integer suffixes the emitter writes), so the full Luau syntax (type annotations ignored, generalized iteration, compound assignments, if-expressions) is accepted. Parse errors are reported as diagnostics before anything else runs.

**Lowering.** `LuauFrontend.Lower` walks the syntax tree and builds a `LuauIR`: the whole program is a root `Closure` plus an entry `BasicBlock`, and every function becomes a nested `Closure` made of `BasicBlock`s and `Instruction`s. Values flow through `Variable`s, each written exactly once (SSA). Merge points get `Phi` instructions, and locals captured by a nested closure are promoted from plain variables to shared `Cell`s (decided by `CaptureScanner` during lowering). One file per instruction kind lives in `Hydronium.Core/Instructions`.

**Optimization.** `OptimizationPipeline` runs a fixed list of `IMutationPass` implementations over every closure, in order, until a full sweep changes nothing (a fixpoint). The default pipeline covers constant folding, built-in optimization, loop unrolling, copy propagation, local function inlining, dead store and dead code elimination, block folding, constant substitution, unreachable block elimination, cell promotion, phi elimination, and common subexpression elimination. In debug builds, `SsaVerifier` checks SSA invariants after every pass.

**Emission.** Two emitters live in `Hydronium.Emitters`. `PseudoEmitter` prints the IR as readable pseudo-Lua and never mutates it, so it is safe for before/after previews. `LuauEmitter` is destructive: it runs `SsaDestructor` (phis become copies on predecessor edges), structures the control-flow graph back into if/loop/break/continue nodes with `ControlFlowBuilder`, and prints Luau. Because emission rewrites the IR, `LuauEmitter` must run exactly once, last, and it plans extra `do ... end` scopes so closures stay under Luau's 200 active locals cap.

## Projects

The solution (`Hydronium.slnx`) contains five projects:

- **Hydronium.Core** is the compiler library everything else builds on. It holds the frontend (`LuauFrontend.cs`), the IR model (`LuauIR.cs`, `Closure.cs`, `BasicBlock.cs`, `Instruction.cs`, `Variable.cs`, `Cell.cs`, `Instructions/`), the analyses (`Analysis/`: dominators, natural loops, loop nesting, capture scanning), the optimizer (`Optimization/` with `OptimizationPipeline.cs` and one file per pass in `Passes/`), and the SSA tools (`Ssa/`: verifier and destructor).

- **Hydronium.Emitters** turns IR back into text. `IR/PseudoEmitter.cs` dumps the IR for debugging; `Luau/LuauEmitter.cs` destructs SSA and emits executable Luau. Both implement `IEmitter<TContext>`.

- **Hydronium.CLI** is the command line front end (`Program.cs`, `CliPipeline.cs`). It lowers, optimizes, and emits a `.luau` file, printing the unoptimized IR, the optimized IR, the Luau output, and per-stage timing and memory metrics.

- **Hydronium.Fuzzer** stress-tests the pipeline. It generates random but valid Luau programs from a seed (`Generator.cs`), plus a corpus of hand-written snippets (`Corpus.cs`), then lowers, optimizes, and emits each program and checks that the emitted output parses again (`Fuzz.cs`).

- **Hydronium.Tests** is the xUnit suite: frontend lowering, analysis, every optimization pass, and the emitters (round-trip and golden tests). `TestBase` provides `ParseAndLower` and `ParseLowerAndOptimize` helpers.

## Usage

### CLI

```
dotnet run --project Hydronium.CLI -- <input.luau>
    [-d|--decompile] [-b|--blocks] [-m|--minify] [-o <output>]
```

- `-d`, `--decompile`: emit only the Luau output, with a one-line stats header.
- `-b`, `--blocks`: add block comments to the emitted Luau.
- `-m`, `--minify`: emit the smallest Luau: one line, no comments, and short names reused once their scope ends.
- `-o <output>`: write to a file instead of stdout.

### Programmatic

In a .NET 10 console project with `Hydronium.Core` and `Hydronium.Emitters` installed:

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

To customize optimization, build your own `OptimizationPipeline` and add the passes you want to `Passes`; each pass is an `IMutationPass` whose `Run(Closure)` returns whether it changed anything. `CreateDefault(shouldAggressivelyOptimize: true)` instead lets the passes drop work the language can still observe, such as a read of a table whose value nothing uses.

## Documentation

The documentation is hosted at **https://hydronium.obfuscator.fr**.

The site sources live under `docs/` (`docfx.json`, `index.md`, `toc.yml`, `articles/`); only the logos stay at the repository root. To build it locally, generate the site from those articles plus the XML doc comments of the library projects:

```sh
dotnet tool install --global docfx
docfx docs/docfx.json
```

The site is written to `docs/_site/`. Serve it locally with any static server, for example:

```sh
python3 -m http.server 8080 --directory docs/_site
```

then open http://localhost:8080/. Or build and serve the site with Docker (the build context is the repository root, so the API reference can be generated from the C# projects):

```sh
docker build -f docs/Dockerfile -t hydronium-docs .
docker run --rm -p 8080:8080 hydronium-docs
```

The articles are split by topic under `docs/articles/`: internals (pipeline, parsing, lowering, IR model, analyses, one page per optimization pass, emission), repository organization (one page per project), usage (CLI, programmatic, fuzzer), and tutorials (compiling a snippet end to end, writing a custom optimization pass). Diagrams are mermaid. The logo lives at `images/logo.svg` and is used here and as the site header; `images/logo-icon.svg` (without the wordmark) is the site favicon.

## Building and testing

```sh
dotnet format
dotnet build
dotnet test
```

## License

Hydronium and its documentation are licensed under the [MIT License](LICENSE). Copyright © 2026 [1suite](https://github.com/1suite).