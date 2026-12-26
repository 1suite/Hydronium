using Hydronium.Core;
using Hydronium.Core.Instructions;
using Hydronium.Core.Ssa;
using Hydronium.Emitters.Luau;

using Loretta.CodeAnalysis;
using Loretta.CodeAnalysis.Lua;
using Loretta.CodeAnalysis.Lua.Syntax;

namespace Hydronium.Tests.LuauFrontend;

/// Pins Luau's short-circuit semantics for `and`/`or`: the right-hand side is
/// evaluated only when the left-hand side's truthiness requires it, and the
/// result is the selected operand, so nil and false stay distinct. Lowering both
/// operands up front would evaluate the RHS unconditionally and could not
/// preserve which operand was selected.
public class LuauFrontend_ShortCircuitTests : TestBase
{
    private static List<Instruction> AllInstructions(LuauIR ir)
    {
        return [.. ir.GetAllClosures().SelectMany(closure => closure.GetAllInstructions())];
    }

    private static void VerifyAll(LuauIR ir)
    {
        foreach (var closure in ir.GetAllClosures())
        {
            SsaVerifier.Verify(closure, "lowered");
        }
    }

    private static string EmitOptimized(string source)
    {
        return new LuauEmitter().Emit(ParseLowerAndOptimizeIr(source).RootClosure);
    }

    private static void AssertValidLuau(string emitted)
    {
        var errors = LuaSyntaxTree.ParseText(emitted, Core.LuauFrontend.ParseOptions)
            .GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        Assert.Empty(errors);
    }

    [Fact]
    public void Lower_And_ShouldBranchOnLhsAndJoinWithPhi()
    {
        var ir = ParseAndLowerIr("local a = x and y return a");
        var instructions = AllInstructions(ir);

        Assert.DoesNotContain(instructions, i => i is BinaryInstruction { Operator: Operator.And });

        var jump = Assert.IsType<JumpIfInstruction>(instructions.Single(i => i is JumpIfInstruction));
        var phi = Assert.IsType<PhiInstruction>(instructions.Single(i => i is PhiInstruction));

        // `and`: a truthy LHS evaluates the RHS, a falsy LHS carries the LHS to the join.
        Assert.Equal(phi.Parent, jump.FalsyTarget);
        Assert.NotEqual(phi.Parent, jump.TruthyTarget);

        Assert.Equal(2, phi.Candidates.Count);
        Assert.Contains(phi.Candidates, candidate => candidate.Predecessor == jump.Parent);
        Assert.Contains(phi.Candidates, candidate => candidate.Predecessor == jump.TruthyTarget);

        VerifyAll(ir);
    }

    [Fact]
    public void Lower_Or_ShouldBranchOnLhsAndJoinWithPhi()
    {
        var ir = ParseAndLowerIr("local a = x or y return a");
        var instructions = AllInstructions(ir);

        Assert.DoesNotContain(instructions, i => i is BinaryInstruction { Operator: Operator.Or });

        var jump = Assert.IsType<JumpIfInstruction>(instructions.Single(i => i is JumpIfInstruction));
        var phi = Assert.IsType<PhiInstruction>(instructions.Single(i => i is PhiInstruction));

        // `or`: a truthy LHS carries the LHS to the join, a falsy LHS evaluates the RHS.
        Assert.Equal(phi.Parent, jump.TruthyTarget);
        Assert.NotEqual(phi.Parent, jump.FalsyTarget);

        Assert.Equal(2, phi.Candidates.Count);
        Assert.Contains(phi.Candidates, candidate => candidate.Predecessor == jump.Parent);
        Assert.Contains(phi.Candidates, candidate => candidate.Predecessor == jump.FalsyTarget);

        VerifyAll(ir);
    }

    [Fact]
    public void Lower_And_RhsCall_ShouldOnlyRunWhenLhsIsTruthy()
    {
        var ir = ParseAndLowerIr("local a = f() and g() return a");
        var instructions = AllInstructions(ir);

        var jump = Assert.IsType<JumpIfInstruction>(instructions.Single(i => i is JumpIfInstruction));
        var calls = instructions.Where(i => i is CallInstruction).ToList();

        Assert.Equal(2, calls.Count);

        // The LHS call runs before the branch, in the block that jumps.
        Assert.Contains(calls, call => call.Parent == jump.Parent);

        // The RHS call lives in the truthy arm only, so a falsy LHS never runs it.
        var rhsCall = calls.Single(call => call.Parent != jump.Parent);

        Assert.Equal(jump.TruthyTarget, rhsCall.Parent);

        VerifyAll(ir);
    }

    [Fact]
    public void Lower_Or_RhsCall_ShouldOnlyRunWhenLhsIsFalsy()
    {
        var ir = ParseAndLowerIr("local a = f() or g() return a");
        var instructions = AllInstructions(ir);

        var jump = Assert.IsType<JumpIfInstruction>(instructions.Single(i => i is JumpIfInstruction));
        var calls = instructions.Where(i => i is CallInstruction).ToList();

        Assert.Equal(2, calls.Count);
        Assert.Contains(calls, call => call.Parent == jump.Parent);

        // The RHS call lives in the falsy arm only, so a truthy LHS never runs it.
        var rhsCall = calls.Single(call => call.Parent != jump.Parent);

        Assert.Equal(jump.FalsyTarget, rhsCall.Parent);

        VerifyAll(ir);
    }

    [Fact]
    public void Lower_AndOr_InCondition_ShouldNotEvaluateRhsEagerly()
    {
        var ir = ParseAndLowerIr("if x and y then return 1 end return 0");
        var instructions = AllInstructions(ir);

        Assert.DoesNotContain(instructions, i => i is BinaryInstruction { Operator: Operator.And });

        // One jump for the `and` diamond, one for the `if` itself.
        Assert.Equal(2, instructions.Count(i => i is JumpIfInstruction));
        Assert.Single(instructions, i => i is PhiInstruction);

        // Reading y happens only in the truthy arm of the `and` jump.
        var yRead = instructions.Single(i => i is GetGlobalInstruction getGlobal && getGlobal.Global == "y");

        Assert.Contains(
            instructions.Where(i => i is JumpIfInstruction),
            jump => ((JumpIfInstruction)jump).TruthyTarget == yRead.Parent);

        VerifyAll(ir);
    }

    [Theory]
    [InlineData("local a = (x and y) or z return a")]
    [InlineData("local a = x and y and z return a")]
    [InlineData("local a = x or y and z return a")]
    [InlineData("local a = not (x and y) return a")]
    public void Lower_AndOr_NestedChains_ShouldVerifyAndEmit(string source)
    {
        var ir = ParseAndLowerIr(source);

        Assert.DoesNotContain(
            AllInstructions(ir),
            i => i is BinaryInstruction { Operator: Operator.And or Operator.Or });

        VerifyAll(ir);

        var emitted = EmitOptimized(source);
        AssertValidLuau(emitted);
    }

    [Theory]
    [InlineData("return x and y")]
    [InlineData("local function f(...) local a = (...) and 1 return a end return f(false)")]
    [InlineData("local function f(...) return (...) or 2 end return f(nil)")]
    public void Lower_AndOr_InReturnAndVarargPositions_ShouldVerifyAndEmit(string source)
    {
        var ir = ParseAndLowerIr(source);

        Assert.DoesNotContain(
            AllInstructions(ir),
            i => i is BinaryInstruction { Operator: Operator.And or Operator.Or });

        VerifyAll(ir);

        AssertValidLuau(EmitOptimized(source));
    }

    [Fact]
    public void Lower_AndOr_WithCaptures_ShouldVerifyAndEmit()
    {
        const string source = "local x = 1 local function f() return x and y end return f";
        var ir = ParseAndLowerIr(source);

        Assert.DoesNotContain(AllInstructions(ir), i => i is BinaryInstruction { Operator: Operator.And });

        VerifyAll(ir);

        AssertValidLuau(EmitOptimized(source));
    }

    [Theory]
    [InlineData("local i = 0 while i < 3 and i ~= 2 do i = i + 1 end return i")]
    [InlineData("local i = 0 repeat i = i + 1 until i >= 3 and i ~= 2 return i")]
    [InlineData("local i = 0 while i < 3 or i == 5 do i = i + 1 end return i")]
    [InlineData("local i = 0 while i < 10 and i ~= 5 do i = i + 1 if i == 7 then break end end return i")]
    [InlineData("local i = 0 repeat i = i + 1 if i == 2 then break end until i >= 3 and i ~= 5 return i")]
    public void Lower_AndOr_InLoopConditions_ShouldVerifyAndEmit(string source)
    {
        // Loop conditions used to emit their jump into the pre-saved header block,
        // which a short-circuit diamond has already terminated.
        var ir = ParseAndLowerIr(source);

        Assert.DoesNotContain(
            AllInstructions(ir),
            i => i is BinaryInstruction { Operator: Operator.And or Operator.Or });

        VerifyAll(ir);

        AssertValidLuau(EmitOptimized(source));
    }

    [Fact]
    public void Emit_AndWithUnknownLhsAndFalsyRhs_ShouldNotCoerceNilToFalse()
    {
        // `x and false` is nil when x is nil, so the value must still depend on x:
        // folding the whole expression to a literal `false` would coerce nil to
        // false, which is observable (`y == nil`, `t[k] = y`, type checks).
        const string source = "local t = {} local x = t.maybe local y = x and false return y";

        var emitted = EmitOptimized(source);

        AssertValidLuau(emitted);

        var tree = LuaSyntaxTree
            .ParseText(emitted, Core.LuauFrontend.ParseOptions)
            .GetCompilationUnitRoot();

        Assert.True(
            tree.DescendantNodes().OfType<IfStatementSyntax>().Any(),
            "the selected operand must still depend on x, so the conditional must survive emission");
    }
}