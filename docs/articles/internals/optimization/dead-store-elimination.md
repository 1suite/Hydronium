# Dead store elimination

`Optimization/Passes/DeadStoreEliminationPass.cs` (89 lines).

Per block, back-to-front: any `IAssignationInstruction` whose destination variable has **zero read locations** is tombstoned. Phis are skipped (they are `PhiEliminationPass`'s job). For multi-assignment instructions (calls), individual destinations with no reads are dropped from the `Destinations` list instead of killing the whole call, since the call itself may have side effects.

## Aggressive mode

Reading a table can run an `__index` metamethod that writes anywhere or raises, and reading a global reads the environment table the same way. A `GetTableInstruction` or `GetGlobalInstruction` whose value nothing reads is therefore **not** dead, and the pass keeps it unless it was built for aggressive output:

```csharp
using Hydronium.Core;
using Hydronium.Core.Optimization;

using Loretta.CodeAnalysis.Lua;

const string source = "local unused = t.name";

var syntaxTree = LuaSyntaxTree.ParseText(source, LuauFrontend.ParseOptions);
var ir = LuauFrontend.Lower(syntaxTree.GetCompilationUnitRoot());

var pipeline = OptimizationPipeline.CreateDefault(
    shouldAggressivelyOptimize: true);

pipeline.Run(ir);
```

`OptimizationPipeline.CreateDefault` hands its `shouldAggressivelyOptimize` argument (default `false`) to this pass. With `false`, `local unused = t.name` stays in the output; with `true` it is dropped like any other unread assignment.

