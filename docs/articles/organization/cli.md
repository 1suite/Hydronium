# Hydronium.CLI

The command line front end:

```
Hydronium.CLI/
├── Program.cs            argument parsing, per-stage metrics, output (277 lines)
└── CliPipeline.cs        ParseSource, LowerSource, OptimizeIr helpers
```

`CliPipeline` is the reusable part: it parses with `LuauFrontend.ParseOptions` and throws `InvalidSourceException` on parse errors, lowers with `LuauFrontend.Lower`, and optimizes with `OptimizationPipeline.CreateDefault()`.

`Program` then runs the pipeline on the input file and prints, in default mode:

1. `UNOPTIMIZED IR:` and `OPTIMIZED IR:` dumps (both via `PseudoEmitter`, which is read-only, so the same IR can be previewed before and after optimization).
2. `LUAU OUTPUT:` via `LuauEmitter` (run exactly once, last, because it destructs SSA).
3. Per-stage metrics: `=== COMPILATION METRICS ===`, `=== OPTIMIZATION METRICS ===` (with block/instruction deltas and percentages), `=== LUAU EMISSION METRICS ===` (post-destruction counts), and a `=== SUMMARY ===` with total time and allocated memory. Times and bytes are measured with `Stopwatch` and `GC.GetTotalAllocatedBytes`.

See [CLI usage](../usage/cli.md) for the flags and real example output.
