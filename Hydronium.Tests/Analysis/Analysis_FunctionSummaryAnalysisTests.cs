using Hydronium.Core;
using Hydronium.Core.Analysis;
using Hydronium.Core.Instructions;

namespace Hydronium.Tests.Analysis;

/// <summary>
/// Normal returns and possible effects of whole-program calls.
/// </summary>
public class Analysis_FunctionSummaryAnalysisTests : TestBase
{
    /// <summary>
    /// Short branches are padded for assignment, not counted as explicit nils.
    /// </summary>
    [Fact]
    public void MixedArityAndTrailingNils()
    {
        var ir = ParseAndLowerIr("return function(x) if x then return 42, {}, nil end return 's' end");
        var result = new AnalysisContext(ir).Summaries.Get(Assert.Single(ir.RootClosure.NestedClosures));

        Assert.Equal(1, result.MinimumReturnCount);
        Assert.Equal(3, result.MaximumReturnCount);
        Assert.False(result.ReturnsVariadic);
        Assert.Equal(RuntimeTypes.Number | RuntimeTypes.String, result.GetReturnType(0));
        Assert.Equal(RuntimeTypes.Table | RuntimeTypes.Nil, result.GetReturnType(1));
        Assert.False(result.ReturnsFresh(1));
        Assert.Equal(RuntimeTypes.Nil, result.GetReturnType(2));
        Assert.Equal(RuntimeTypes.Nil, result.GetReturnType(int.MaxValue));
        Assert.False(result.MayThrow);
    }

    /// <summary>
    /// An open spread may be empty; its prefix is still known.
    /// </summary>
    [Fact]
    public void VariadicInputAndOutputAreIndependent()
    {
        var ir = ParseAndLowerIr("local function f(x, ...) return x, nil, ... end return f(false, ...)");
        var analysis = new AnalysisContext(ir).Summaries;
        var target = analysis.Get(Assert.Single(ir.RootClosure.NestedClosures));

        Assert.True(target.AcceptsVariadic);
        Assert.True(target.ReturnsVariadic);
        Assert.Equal(0, target.GetReturnedArgument(0));

        var result = analysis.Get(ir.RootClosure);

        Assert.Equal(2, result.MinimumReturnCount);
        Assert.Null(result.MaximumReturnCount);
        Assert.Equal(RuntimeTypes.Boolean, result.GetReturnType(0));
        Assert.Equal(RuntimeTypes.Nil, result.GetReturnType(1));
        Assert.Equal(RuntimeTypes.Unknown, result.GetReturnType(2));
    }

    /// <summary>
    /// Missing actuals and absent results both turn into nil in a fixed context.
    /// </summary>
    [Fact]
    public void ResultSlotsAndArgumentSubstitution()
    {
        var ir = ParseAndLowerIr("""
            local function pair(a, b) return b, a end
            local function wrap(x) local a,b,c = pair(x) return a,b,c end
            return wrap({})
            """);

        var analysis = new AnalysisContext(ir).Summaries;
        var wrap = analysis.Get(ir.RootClosure.NestedClosures.Single(c => c.ArgumentCount == 1));

        Assert.Equal(0, wrap.GetReturnedArgument(1));
        Assert.Null(wrap.GetReturnedArgument(0));

        var result = analysis.Get(ir.RootClosure);

        Assert.Equal(3, result.MinimumReturnCount);
        Assert.Equal(3, result.MaximumReturnCount);
        Assert.Equal([RuntimeTypes.Nil, RuntimeTypes.Table, RuntimeTypes.Nil], result.ReturnTypes);
        Assert.True(result.ReturnsFresh(1));
        Assert.True(result.MayInvokeUserCode);
        Assert.False(result.MayYield);
        Assert.False(result.Effects.HasFlag(Effects.UnknownExternal));
    }

    /// <summary>
    /// Freshness is relative to entry; it does not prove exclusivity or privacy.
    /// </summary>
    [Fact]
    public void PublishingFreshTableAndCapturedReturn()
    {
        var ir = ParseAndLowerIr("""
            local saved = {}
            return function(a, unused)
                local t = {}
                saved = t
                return t, t, saved, a
            end
            """);

        var closure = Assert.Single(ir.RootClosure.NestedClosures);

        var context = new AnalysisContext(ir);
        var result = context.Summaries.Get(closure);
        var table = Assert.Single(
            context.GetDefUse(closure).Instructions.OfType<NewTableInstruction>());

        Assert.True(context.GetEscapes(closure).MayEscape(table.Destination));
        Assert.True(result.ReturnsFresh(0));
        Assert.True(result.ReturnsFresh(1));
        Assert.False(result.ReturnsFresh(2));
        Assert.Equal(0, result.GetReturnedArgument(3));
        Assert.True(result.MayEscapeArgument(0));
        Assert.False(result.MayEscapeArgument(1));
        Assert.False(result.MayMutateArgument(0));
        Assert.True(result.Effects.HasFlag(Effects.WriteCell | Effects.Allocate));
    }

    /// <summary>
    /// Effects propagate through a call and account for aliased actual parameters.
    /// </summary>
    [Fact]
    public void TransitiveMutationAndUnknownCalls()
    {
        var ir = ParseAndLowerIr("""
            local function change(x) x.field = 2 end
            return function(a,b) change(a) end
            """);

        var wrapper = ir.RootClosure.NestedClosures.Single(c => c.ArgumentCount == 2);
        var result = new AnalysisContext(ir).Summaries.Get(wrapper);

        Assert.True(result.MayMutateArgument(0));
        Assert.True(result.MayMutateArgument(1));
        Assert.True(result.MayEscapeArgument(0));
        Assert.True(result.MayInvokeUserCode);
        Assert.True(result.MayThrow);
        Assert.True(result.MayYield);
        Assert.Equal(0, result.MaximumReturnCount);
        Assert.Equal(RuntimeTypes.Nil, result.GetReturnType(0));
    }

    /// <summary>
    /// Unresolved calls, including apparently standard globals, cannot promise results.
    /// </summary>
    [Theory]
    [InlineData("return math.abs(...)")]
    [InlineData("local f = ... return f({})")]
    [InlineData("local o = ... return o:run()")]
    public void UnresolvedIsTop(string source)
    {
        var ir = ParseAndLowerIr(source);
        var analysis = new AnalysisContext(ir).Summaries;

        CheckUnknown(analysis.Get(ir.RootClosure));
        CheckUnknown(analysis.Get(new Closure(1, false, null)));
    }

    /// <summary>
    /// A recursive SCC with a base case has a precise normal result even via cells.
    /// </summary>
    [Fact]
    public void MutualRecursionAndPossibleNilDispatch()
    {
        var ir = ParseAndLowerIr("""
            local a, b
            a = function(x) if x then return b(false) end return 1, nil end
            b = function(x) return a(x) end
            return b(true)
            """);

        var context = new AnalysisContext(ir);
        var summaries = new FunctionSummary[12];

        Parallel.For(0, summaries.Length, i => summaries[i] = context.Summaries.Get(ir.RootClosure));

        Assert.All(summaries, s => Assert.Same(summaries[0], s));

        foreach (var closure in ir.GetAllClosures())
        {
            var result = context.Summaries.Get(closure);

            Assert.Equal(2, result.MaximumReturnCount);
            Assert.Equal([RuntimeTypes.Number, RuntimeTypes.Nil], result.ReturnTypes);
            Assert.True(result.MayThrow);
            Assert.False(result.MayYield);
        }

        context.Invalidate(ir.RootClosure.NestedClosures.First());

        Assert.NotSame(summaries[0], context.Summaries.Get(ir.RootClosure));
    }

    /// <summary>
    /// Prefix-growing recursion must widen rather than growing the worklist forever.
    /// </summary>
    [Fact]
    public void UnboundedRecursiveTail()
    {
        var ir = ParseAndLowerIr("local function f(x) if x then return 1 end return 1, f(x) end return f(...)");
        var result = new AnalysisContext(ir).Summaries.Get(ir.RootClosure);

        Assert.Equal(1, result.MinimumReturnCount);
        Assert.Null(result.MaximumReturnCount);
        Assert.Equal(RuntimeTypes.Number, result.GetReturnType(0));
        Assert.Equal(RuntimeTypes.Unknown, result.GetReturnType(int.MaxValue));
    }

    /// <summary>
    /// The graph's cell-reference index may miss an actual live overwrite.
    /// </summary>
    [Fact]
    public void GraphTargetIsNotProofOfExclusiveStore()
    {
        var root = new Closure(1, false, null);
        var block = root.AssociatedBlock;
        var emit = block.InstructionEmitter;
        var target = new Closure(0, false, null);

        root.NestedClosures.Add(target);
        target.AssociatedBlock.InstructionEmitter.Return([], false);

        var input = emit.LoadArgument(0, new("input")).Destination;
        var cell = new Cell("f", root);

        emit.SetCell(cell, emit.LoadClosure(target, new("f")).Destination);
        emit.Emit(new SetCellInstruction(cell, input, block));
        emit.Call(emit.LoadCell(cell, new("callee")).Destination, [], [], false, true);
        emit.Return([], true);

        var context = new AnalysisContext(new(block, root));

        Assert.Same(target, Assert.Single(context.CallGraph.CallSites).Callee);

        CheckUnknown(context.Summaries.Get(root));
    }

    private static void CheckUnknown(FunctionSummary summary)
    {
        Assert.Equal(Effects.All, summary.Effects);
        Assert.Equal(0, summary.MinimumReturnCount);
        Assert.Null(summary.MaximumReturnCount);
        Assert.Equal(RuntimeTypes.Unknown, summary.GetReturnType(0));
        Assert.Null(summary.GetReturnedArgument(0));
        Assert.False(summary.ReturnsFresh(0));
        Assert.True(summary.MayEscapeArgument(0));
        Assert.True(summary.MayMutateArgument(0));
    }
}