# How Hydronium works internally

Hydronium compiles Luau in stages:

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

Pages in this section:

- [Pipeline overview](overview.md)
- [Parsing](parsing.md)
- [Lowering to SSA IR](lowering.md)
- [The IR model](ir-model.md)
- [Analyses](analyses.md)
- [The execution cost model](execution-cost-model.md)
- [The optimization pipeline](optimization/index.md) (one page per pass)
- [SSA destruction and emission](emission.md)