# Hydronium.Core

The compiler library everything else references. Layout:

```
Hydronium.Core/
├── LuauFrontend.cs       lowers a Loretta compilation unit into LuauIR (~2200 lines)
├── LuauIR.cs             the whole program: entry block + root closure
├── Closure.cs            one function: blocks, nested closures, upvalues, arguments
├── BasicBlock.cs         instructions, terminator, CFG edges, lazy compaction
├── Instruction.cs        abstract base + the fluent InstructionEmitter
├── Variable.cs           SSA variable + the VariableEmitter scope chain
├── Cell.cs               storage for locals captured by nested closures
├── InstructionOperands.cs  the single def/use mapping used by verifier and inliner
├── Operator.cs           the Operator enum (Plus ... And)
├── BuiltIn.cs            the BuiltIn enum (~90 builtins) + BuiltInFolder.Fold
├── ControlFlow/          ControlFlowBuilder: CFG to structured nodes (10 node types)
├── Analysis/             dominators, post-dominators, natural loops, loop nesting, trip counts,
│                         capture scanning, call graph, execution cost model
├── Optimization/         pipeline, pass interface, cost model, inliner frame, Passes/ (15 passes)
├── Ssa/                  SsaVerifier and SsaDestructor
├── Instructions/         one file per instruction kind (~30 files)
└── Exceptions/           InvalidSourceException, SsaVerificationException
```

See [How Hydronium works internally](../internals/index.md) for what each piece does, page by page.