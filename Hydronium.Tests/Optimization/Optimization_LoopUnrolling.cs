using Hydronium.Core;
using Hydronium.Core.Instructions;
using Hydronium.Core.Optimization.Passes;
using Hydronium.Emitters.Luau;

using Loretta.CodeAnalysis;
using Loretta.CodeAnalysis.Lua;

namespace Hydronium.Tests.Optimization;

public class Optimization_LoopUnrolling : TestBase
{
    [Fact]
    public void Optimization_LoopUnrolling_ShouldRemoveSmallConstantLoop()
    {
        var entry = ParseLowerAndOptimize("local s = 0 for i = 1, 4 do s = s + i end return s");

        var instructions = entry.GetAllInstructions().ToList();

        Assert.Empty(instructions.OfType<NumericForLoopInstruction>());
    }

    [Fact]
    public void Optimization_LoopUnrolling_ShouldFoldCounterToConstants()
    {
        var ir = ParseLowerAndOptimizeIr("for i = 1, 3 do print(i) end return");
        var emitted = new LuauEmitter().Emit(ir.RootClosure);

        Assert.DoesNotContain("for ", emitted);
        Assert.Contains("print(1i)", emitted);
        Assert.Contains("print(2i)", emitted);
        Assert.Contains("print(3i)", emitted);

        AssertValidLuau(emitted);
    }

    [Fact]
    public void Optimization_LoopUnrolling_ShouldKeepLoopCarriedValuesStraight()
    {
        var ir = ParseLowerAndOptimizeIr("local s = 0 for i = 1, 3 do s = s + i end return s");
        var emitted = new LuauEmitter().Emit(ir.RootClosure);

        // 0 + 1 + 2 + 3, one add per unrolled iteration; the counter stays an integer literal.
        Assert.Contains("return 0 + 1i + 2i + 3i", emitted);

        AssertValidLuau(emitted);
    }

    [Fact]
    public void Optimization_LoopUnrolling_ShouldHandleNegativeStep()
    {
        var ir = ParseLowerAndOptimizeIr("for i = 3, 1, -1 do print(i) end return");
        var emitted = new LuauEmitter().Emit(ir.RootClosure);

        Assert.DoesNotContain("for ", emitted);
        Assert.Contains("print(3i)", emitted);
        Assert.Contains("print(2i)", emitted);
        Assert.Contains("print(1i)", emitted);

        AssertValidLuau(emitted);
    }

    [Fact]
    public void Optimization_LoopUnrolling_ShouldRemoveZeroTripLoop()
    {
        var entry = ParseLowerAndOptimize("for i = 5, 1 do print(i) end return");

        var instructions = entry.GetAllInstructions().ToList();

        Assert.Empty(instructions.OfType<NumericForLoopInstruction>());
        Assert.Empty(instructions.OfType<CallInstruction>());
    }

    [Fact]
    public void Optimization_LoopUnrolling_ShouldKeepLoopWithUnknownLimit()
    {
        var entry = ParseLowerAndOptimize("local t = {} local n = t[1] for i = 1, n do print(i) end return");

        var instructions = entry.GetAllInstructions().ToList();

        Assert.Single(instructions.OfType<NumericForLoopInstruction>());
    }

    [Fact]
    public void Optimization_LoopUnrolling_ShouldKeepLoopOverTheTripCap()
    {
        var entry = ParseLowerAndOptimize(
            $"for i = 1, {LoopUnrollingPass.MaxTripCount + 1} do print(i) end return");

        var instructions = entry.GetAllInstructions().ToList();

        Assert.Single(instructions.OfType<NumericForLoopInstruction>());
    }

    [Fact]
    public void Optimization_LoopUnrolling_ShouldKeepLoopWithBreak()
    {
        var entry = ParseLowerAndOptimize(
            "local s = 0 for i = 1, 5 do if i == 3 then break end s = s + i end return s");

        var instructions = entry.GetAllInstructions().ToList();

        Assert.Single(instructions.OfType<NumericForLoopInstruction>());
    }

    private static void AssertValidLuau(string source)
    {
        var syntaxTree = LuaSyntaxTree.ParseText(source, Core.LuauFrontend.ParseOptions);
        var errors = syntaxTree
            .GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        Assert.Empty(errors);
    }
}