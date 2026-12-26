using Hydronium.Core;
using Hydronium.Core.Analysis;
using Hydronium.Core.Instructions;

namespace Hydronium.Tests.Analysis;

public class Analysis_ScalarEvolutionTests : TestBase
{
    [Theory]
    [InlineData("1, 10, 2", 5)]
    [InlineData("1, 1", 1)]
    [InlineData("7, 0, -2", 4)]
    [InlineData("1, 0", 0)]
    [InlineData("9007199254740991, 9007199254740991", 1)]
    public void TripCountRequiresExactProgressIncludingLastUpdate(string bounds, long expected)
    {
        var ir = ParseAndLowerIr($"for i = {bounds} do local x = i + 1 end");
        var context = new AnalysisContext(ir);
        var facts = context.GetScalarEvolution(ir.RootClosure);
        var header = Assert.Single(context.GetNaturalLoops(ir.RootClosure).Headers);

        Assert.True(facts.TryGetTripCount(header, out var actual));
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("for i = 9007199254740992, 9007199254740992 do end")]
    [InlineData("for i = 1, 3, 0 do end")]
    [InlineData("for i = 0, 1, 0.1 do end")]
    [InlineData("for i = 1, n do end")]
    [InlineData("for i = 1, 10 do if stop then break end end")]
    [InlineData("for i = 1, 10 do callback(i) end")]
    public void UncertainTerminationDoesNotProveATripCount(string source)
    {
        var ir = ParseAndLowerIr(source);
        var context = new AnalysisContext(ir);
        var facts = context.GetScalarEvolution(ir.RootClosure);

        Assert.False(facts.TryGetTripCount(Assert.Single(context.GetNaturalLoops(ir.RootClosure).Headers), out _));
    }

    [Fact]
    public void AffineRelationshipsAreCheckedAtEveryIntermediate()
    {
        var ir = ParseAndLowerIr(
            "for i = 1, 7, 2 do local a = 3*i+4 local b = (i + 9007199254740992) - 9007199254740992 end");
        var context = new AnalysisContext(ir);
        var facts = context.GetScalarEvolution(ir.RootClosure);
        var loop = Assert.Single(
            context.GetDefUse(ir.RootClosure).Instructions.OfType<NumericForLoopInstruction>());
        var arithmetic = loop.Body.Instructions.OfType<BinaryInstruction>().ToArray();

        Assert.True(facts.TryGetAffine(loop.Parent, arithmetic[1].Destination, out var affine));
        Assert.Equal(7, affine.Start);
        Assert.Equal(6, affine.Step);
        Assert.Equal(7, affine.Minimum);
        Assert.Equal(25, affine.Maximum);
        Assert.False(facts.TryGetAffine(loop.Parent, arithmetic[^1].Destination, out _));
    }

    [Fact]
    public void SecondaryAccumulatorBoundsExcludeExitTest()
    {
        var ir = ParseAndLowerIr("local n = 2 for i = 1, 4 do n = 3 + n end return n");
        var context = new AnalysisContext(ir);
        var loop = Assert.Single(
            context.GetDefUse(ir.RootClosure).Instructions.OfType<NumericForLoopInstruction>());
        var induction = Assert.Single(context.GetLoopDependences(ir.RootClosure).GetInductions(loop.Parent),
            value => value.Counter != loop.Counter);

        Assert.True(
            context.GetScalarEvolution(ir.RootClosure)
                .TryGetAffine(loop.Parent, induction.Counter, out var recurrence));
        Assert.Equal(new AffineRecurrence(2, 3, 2, 11), recurrence);
    }

    [Fact]
    public void NonLoopHasNoRecurrence()
    {
        var closure = new Closure(0, false, null);
        var entry = closure.AssociatedBlock;
        var zero = entry.InstructionEmitter.LoadNumber(0, new Variable("k")).Destination;
        var facts = new AnalysisContext(new LuauIR(entry, closure)).GetScalarEvolution(closure);

        Assert.False(facts.TryGetTripCount(entry, out _));
        Assert.False(facts.TryGetAffine(entry, zero, out _));
    }
}