# Builtin optimization

`Optimization/Passes/BuiltInOptimizationPass.cs` (392 lines), backed by `BuiltIn.cs` (the `BuiltIn` enum with about 90 entries: `math.*`, `bit32.*`, `string.*`, `table.*`, `vector.*`, `buffer.*`, `type`, `typeof`, `tonumber`, `tostring`, `raw*`, `select`, `getmetatable`, `setmetatable`, `assert`, ...).

The pass maps global paths (`math.floor`, `bit32.band`, ...) to the `BuiltIn` enum. A `CallInstruction` is a candidate when its callee's write location is a `GetGlobalInstruction` with a mapped name, or a `GetTableInstruction` on a global with a `LoadString` key (`math.floor` accessed as a member).

Two outcomes:

1. **Fold**: if every argument is constant (`IConstantInstruction`), `BuiltInFolder.Fold(builtIn, arguments, out bool couldFold)` evaluates the builtin purely and the call is replaced by `LoadNumber`/`LoadString`/`LoadBoolean`/`LoadNil` instructions via `PatchInstructionWithRange`. Multi-result builtins (`math.frexp`, `math.modf`) fill all destinations. Pure calls with no destinations are discarded. `assert` is deliberately never folded. Variadic consumers are rewired: a following `IVariadicInstruction` gets the folded arguments appended, extra `LoadVariadic` destinations are nil-filled, and `AppendListVariadic` becomes a plain `AppendList`.
2. **Fast call**: if the arguments are not constant, the `Call` is swapped for a `FastCallInstruction` (cost 25 instead of 50), re-registering read locations and write locations. Existing `FastCallInstruction`s with constant arguments are folded the same way.

At emission, `LuauBuiltInNames` maps the enum back to source names so fast calls lower to ordinary `math.floor(...)` calls.
