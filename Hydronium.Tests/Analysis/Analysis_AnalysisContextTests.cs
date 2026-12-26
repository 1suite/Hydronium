using Hydronium.Core;
using Hydronium.Core.Analysis;
using Hydronium.Core.Optimization;

namespace Hydronium.Tests.Analysis;

public class Analysis_AnalysisContextTests : TestBase
{
    [Fact]
    public void Analyses_AreCachedPerClosure()
    {
        var ir = ParseAndLowerIr(@"
            local total = 0

            for i = 1, 10 do
                total = total + i
            end

            return total
        ");

        var context = new AnalysisContext(ir);
        var closure = ir.RootClosure;

        Assert.Same(context.GetDominators(closure), context.GetDominators(closure));
        Assert.Same(context.GetPostDominators(closure), context.GetPostDominators(closure));
        Assert.Same(context.GetNaturalLoops(closure), context.GetNaturalLoops(closure));
        Assert.Same(context.GetLoopNesting(closure), context.GetLoopNesting(closure));
        Assert.Same(context.CallGraph, context.CallGraph);
        Assert.Same(context.Cost, context.Cost);
        Assert.Equal(0, context.Generation);
    }

    [Fact]
    public void Cost_MatchesTheLoopNestingAnalysisItReplaces()
    {
        var ir = ParseAndLowerIr(@"
            local total = 0

            for i = 1, 10 do
                for j = 1, 3 do
                    total = total + i * j
                end
            end

            return total
        ");

        var context = new AnalysisContext(ir);
        var nesting = context.GetLoopNesting(ir.RootClosure);
        var legacy = ExecutionCostModel.GetLocalCost(ir.RootClosure, CostWeights.Legacy);

        Assert.Equal(ir.RootClosure.Blocks.Sum(nesting.GetBlockCost), (long)legacy);
    }

    [Fact]
    public void Invalidate_DropsTheClosureAndBumpsTheGeneration()
    {
        var ir = ParseAndLowerIr("return 1");
        var context = new AnalysisContext(ir);
        var closure = ir.RootClosure;
        var dominators = context.GetDominators(closure);
        var cost = context.Cost;

        context.Invalidate(closure);

        Assert.Equal(1, context.Generation);
        Assert.NotSame(dominators, context.GetDominators(closure));
        Assert.NotSame(cost, context.Cost);
    }

    [Fact]
    public void InvalidateAll_ClearsEveryCache()
    {
        var ir = ParseAndLowerIr(@"
            local function helper()
                return 1
            end

            return helper()
        ");

        var context = new AnalysisContext(ir);
        var graph = context.CallGraph;
        var postDominators = context.GetPostDominators(ir.RootClosure);

        context.InvalidateAll();

        Assert.Equal(1, context.Generation);
        Assert.NotSame(graph, context.CallGraph);
        Assert.NotSame(postDominators, context.GetPostDominators(ir.RootClosure));
    }

    [Fact]
    public void CostSignal_SurvivesInvalidation()
    {
        var ir = ParseAndLowerIr(@"
            local function helper()
                return 1
            end

            local total = 0

            for i = 1, 5 do
                total = total + helper()
            end

            return total
        ");

        var context = new AnalysisContext(ir);
        var helper = context.CallGraph.GetCallees(ir.RootClosure).Single();
        var before = context.Cost.GetClosureCost(helper);

        context.Invalidate(ir.RootClosure);

        Assert.Equal(before, context.Cost.GetClosureCost(helper));
    }

    [Fact]
    public void Pipeline_PublishesTheContextBeforeTheFirstSweep()
    {
        var ir = ParseAndLowerIr("return 1");
        var pass = new RecordingPass();
        var pipeline = new OptimizationPipeline { VerifySsa = false };

        pipeline.Passes.Add(pass);

        pipeline.Run(ir);

        Assert.NotNull(ir.Analysis);
        Assert.Same(ir.Analysis, pass.Seen);
        Assert.True(pass.ContextCalls > 0);
        Assert.Equal(0, pass.PlainCalls);
    }

    [Fact]
    public void Pipeline_InvalidatesAfterAPassThatChangedSomething()
    {
        var ir = ParseAndLowerIr("return 1");
        var pipeline = new OptimizationPipeline { VerifySsa = false };

        pipeline.Passes.Add(new RecordingPass { Changes = 1 });

        pipeline.Run(ir);

        Assert.True(ir.Analysis!.Generation > 0);
    }

    [Fact]
    public void Pipeline_LeavesTheGenerationAloneWhenNothingChanged()
    {
        var ir = ParseAndLowerIr("return 1");
        var pipeline = new OptimizationPipeline { VerifySsa = false };

        pipeline.Passes.Add(new RecordingPass());

        pipeline.Run(ir);

        Assert.Equal(0, ir.Analysis!.Generation);
    }

    [Fact]
    public void RunOnClosure_WithoutAContext_UsesThePlainOverload()
    {
        var ir = ParseAndLowerIr("return 1");
        var pass = new RecordingPass();
        var pipeline = new OptimizationPipeline { VerifySsa = false };

        pipeline.Passes.Add(pass);

        pipeline.RunOnClosure(ir.RootClosure);

        Assert.Equal(1, pass.PlainCalls);
        Assert.Equal(0, pass.ContextCalls);
    }

    private sealed class RecordingPass : IContextualMutationPass
    {
        public int Changes { get; init; }

        public int PlainCalls { get; private set; }

        public int ContextCalls { get; private set; }

        public AnalysisContext? Seen { get; private set; }

        public bool Run(Closure closure)
        {
            PlainCalls++;

            return false;
        }

        public bool Run(Closure closure, AnalysisContext context)
        {
            ContextCalls++;
            Seen = context;

            return ContextCalls <= Changes;
        }
    }
}