# Common subexpression elimination

`Optimization/Passes/CommonSubexpressionEliminationPass.cs` (86 lines).

Walks blocks in dominator-tree preorder (`DominatorAnalysis.GetPreorder`) while keeping a `Dictionary<CseKey, AvailableExpression>` of expressions already available. For each `ICseCandidateInstruction` that is also an assignment (`Binary`, `Unary`, the constant loads, ...): if the key is already present and the existing definition's block **dominates** the current block, all reads of the current destination are patched to the existing one and the current instruction is removed with `RemoveInstructionIfUnused`; otherwise the key is (re)registered.

Invalidation: `SetTable`, `SetCell`, `GetTable`, and any call drop the table-dependent entries, because they may run metamethods. Only `#` (`Unary` with `Length`) is table-dependent, so everything else survives calls.
