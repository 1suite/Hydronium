# Hydronium.Tests

The xUnit suite:

```
Hydronium.Tests/
├── TestBase.cs           ParseAndLower / ParseLowerAndOptimize helpers
├── BasicBlock_InstructionCompactionTests.cs
├── LuauFrontend/         lowering tests per construct: Assignment, Call, Cell, ControlFlow,
│                         Expression, String, SyntaxCoverage, Table
├── Analysis/             loop nesting, call graph, execution cost model, analysis context
│                         and SSA verifier tests
├── Optimization/         one test class per pass (14 files)
└── Emitters/             LuauEmitter control-flow, extension, golden, round-trip, slot tests
                          and LuauWriter shape tests
```

`TestBase` is the entry point for writing tests; use it instead of wiring up Loretta by hand:

- `ParseAndLower(source)` parses and lowers a snippet and returns the entry `BasicBlock`.
- `ParseLowerAndOptimize(source)` does the same plus the full default pipeline.
- `ParseLowerAndOptimizeIr(source)` returns the whole `LuauIR` after optimization.
- `GetUnderlyingVariable(variable)` unwraps `temp_*` variables through `SetLocal` chains.

Common assertion styles in the suite:

- IR assertions: lower/optimize a one-liner, walk `entry.GetAllInstructions()`, assert instruction types and constant values (e.g. `5 + 5` must end in a `Return` whose argument's root write location is a `LoadNumberInstruction` with value `10`).
- Mutation assertions: tombstone an instruction, assert it disappears from `Instructions`, and that compaction behaves.
- Golden tests: emit with `new LuauEmitter().Emit(ir.RootClosure)` and compare the exact text.
- Round-trip tests: emit, re-parse the output with Loretta, assert no errors, then emit again and re-parse once more.

Naming convention: file `{Area}_{Subject}.cs`, class `{Area}_{Subject}`, methods `{Method}_Should...`. Run everything with `dotnet test`, or a single class with `dotnet test --filter "FullyQualifiedName~Optimization_ConstantFolding"`.