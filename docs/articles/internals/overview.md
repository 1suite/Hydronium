# Pipeline overview

Every compilation goes through the same stages, whether it is driven by the CLI, the fuzzer, or your own code:

```mermaid
flowchart LR
    A[Luau source] --> B[Loretta syntax tree]
    B --> C[LuauFrontend]
    C --> D[SSA IR - LuauIR]
    D --> E[OptimizationPipeline]
    E -->|repeat to fixpoint| D
    E --> F[PseudoEmitter - read-only dump]
    E --> G[LuauEmitter - destructive]
    G --> H[Luau source]
```

1. **Parsing** turns source text into a Loretta syntax tree with Luau syntax options. Errors surface as diagnostics before anything else runs. See [Parsing](parsing.md).
2. **Lowering** walks that tree and builds the SSA IR: a `LuauIR` holding the root closure, whose basic blocks and instructions form the control-flow graph. See [Lowering to SSA IR](lowering.md) and [The IR model](ir-model.md).
3. **Optimization** runs a fixed list of 15 passes over every closure until a full sweep changes nothing. See [The optimization pipeline](optimization/index.md).
4. **Emission** either dumps the IR as pseudo-Lua (`PseudoEmitter`, read-only) or destructs SSA, structures the CFG, and prints Luau (`LuauEmitter`, destructive). See [SSA destruction and emission](emission.md).

The graph algorithms underneath all of this (dominators, natural loops, capture scanning, and the call graph) are in [Analyses](analyses.md), and the graded execution cost they feed is in [The execution cost model](execution-cost-model.md).

## Who drives the pipeline

The same three building blocks are reused by every entry point:

| Entry point | Parse | Lower | Optimize | Emit |
| --- | --- | --- | --- | --- |
| CLI (`CliPipeline`) | `LuaSyntaxTree.ParseText` with `LuauFrontend.ParseOptions` | `LuauFrontend.Lower` | `OptimizationPipeline.CreateDefault().Run(ir)` | `PseudoEmitter` before/after, `LuauEmitter` once at the end |
| Fuzzer (`Fuzz.Check`) | same | same | same | `LuauEmitter`, then re-parse the output |
| Your code | same (see [Programmatic usage](../usage/programmatic.md)) | same | same or custom `Passes` | your choice |