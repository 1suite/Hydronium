# Constant substitution

`Optimization/Passes/ConstantSubstitutionPass.cs` (95 lines).

A static `KnownSubstitutions` dictionary maps global constants: `math.pi`, `math.tau`, `math.e`, `math.huge`, `math.nan`, `math.sqrt2`, `math.phi`. A `GetTableInstruction` whose table is a `GetGlobalInstruction` and whose key is a `LoadStringInstruction` with a matching `"global.key"` name is replaced by the corresponding `LoadNumberInstruction` (via `PatchInstruction` + `ReplaceWriteLocation`). The now-unused global and key loads are removed with `RemoveInstructionIfUnused`.
