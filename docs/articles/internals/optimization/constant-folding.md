# Constant folding

`Optimization/Passes/ConstantFoldingPass.cs` (416 lines).

Runs a fixpoint over all blocks. Whenever a `Binary` or `Unary` instruction has both operands written by `IConstantInstruction`s, it evaluates and replaces the instruction in place:

- Numeric arithmetic: `+ - * / // % ^` on numbers and integers (including `Math.Pow`, floor division via `Math.Floor(a / b)`), with the result emitted as `LoadNumber` or `LoadInteger` as appropriate.
- String and number concatenation (`..`) becomes a `LoadString`.
- Comparisons (`== ~= < <= > >=`) on numbers become `LoadBoolean`.
- Boolean circuits via a three-valued truthiness analysis (`Truthy`/`Falsy`/`Unknown`): `Or` folds when both sides are known (truthy left, or both falsy gives the right), `And` symmetrically, `==`/`~=` on constants with mismatched truthiness fold to a constant boolean.
- Unary: `-` on a number/integer, `not` on any constant, `#` on a string.

Replacement goes through `block.PatchInstruction(old, folded)` plus `destination.ReplaceWriteLocation(folded)`, and the now-unused operand definitions are removed with `RemoveInstructionIfUnused`.

**Integers are never folded.** If either operand of a binary operation, or the operand of a unary operation, is an integer constant (`LoadIntegerInstruction`), the pass leaves the instruction untouched: Luau requires integer arithmetic to go through the `integer` library, so compile-time evaluation of integer operations is not semantics-preserving. This applies to arithmetic, comparisons, and unary minus alike. (Number constants, i.e. `LoadNumberInstruction`, are doubles and fold normally.)

One documented caveat: truthiness of `Binary`/`Unary` results assumes no metamethods are involved (marked as a TODO for future opt levels).
