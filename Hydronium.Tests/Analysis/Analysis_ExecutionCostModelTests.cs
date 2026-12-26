using Hydronium.Core;
using Hydronium.Core.Analysis;
using Hydronium.Core.Optimization;

namespace Hydronium.Tests.Analysis;

public class Analysis_ExecutionCostModelTests : TestBase
{
    [Theory]
    [InlineData("local x = 1 return x")]
    [InlineData("for i = 1, 10 do print(i) end")]
    [InlineData("for i = 1, 10 do for j = 1, 10 do print(i + j) end end")]
    [InlineData("local function f() return 1 end local a = f() return a")]
    [InlineData("local i = 0 while i < 10 do i = i + 1 end return i")]
    [InlineData("local function f() while true do end end return f")]
    public void LegacyWeights_ReproduceThePreviousFormula(string source)
    {
        var ir = ParseAndLowerIr(source);

        foreach (var closure in ir.GetAllClosures())
        {
            var expected = ReferenceCost(closure);

            Assert.Equal(expected, (long)ExecutionCostModel.GetLocalCost(closure, CostWeights.Legacy));
            Assert.Equal(expected, InlineCostModel.GetClosureCost(closure));
        }
    }

    [Fact]
    public void DefaultWeights_WeightALoopBodyByItsTripCount()
    {
        var ir = ParseAndLowerIr(@"
            local total = 0

            for i = 1, 100 do
                total = total + i
            end

            return total
        ");

        var context = new AnalysisContext(ir);
        var header = Assert.Single(context.GetNaturalLoops(ir.RootClosure).Headers);
        var estimate = context.Cost.GetBlockCost(header);

        Assert.Equal(1, estimate.NestingDepth);
        Assert.Equal(100, estimate.Frequency);
        Assert.True(estimate.AlwaysExecuted);
    }

    [Fact]
    public void DefaultWeights_WeightAnUnknownTripCountByTheDefault()
    {
        var ir = ParseAndLowerIr(@"
            local i = 0

            while i < 10 do
                i = i + 1
            end

            return i
        ");

        var context = new AnalysisContext(ir);
        var header = Assert.Single(context.GetNaturalLoops(ir.RootClosure).Headers);
        var estimate = context.Cost.GetBlockCost(header);

        Assert.False(LoopTripCount.TryGet(header, out _));
        Assert.Equal(CostWeights.Default.UnknownTripCount, estimate.Frequency);
    }

    [Fact]
    public void DefaultWeights_DiscountGuardedBlocks()
    {
        var ir = ParseAndLowerIr(@"
            local x = 1

            if x > 0 then
                x = 2
            end

            return x
        ");

        var cost = new AnalysisContext(ir).Cost;
        var guarded = ir.RootClosure.Blocks.Where(block => !cost.GetBlockCost(block).AlwaysExecuted).ToList();

        Assert.NotEmpty(guarded);
        Assert.All(
            guarded,
            block => Assert.Equal(CostWeights.Default.GuardedWeight, cost.GetBlockCost(block).Frequency));
        Assert.Equal(1, cost.GetBlockCost(ir.RootClosure.AssociatedBlock).Frequency);
    }

    [Fact]
    public void DefaultWeights_NeverRunAStepOfANeverRunningLoop()
    {
        var ir = ParseAndLowerIr(@"
            local total = 0

            for i = 1, 0 do
                total = total + i
            end

            return total
        ");

        var cost = new AnalysisContext(ir).Cost;
        var bodyBlocks = ir.RootClosure.Blocks.Where(
            block => cost.GetBlockCost(block).NestingDepth is 1 && !ReferenceEquals(block, ir.RootClosure.AssociatedBlock));

        Assert.All(bodyBlocks, block => Assert.Equal(0, cost.GetBlockCost(block).Value));
    }

    [Fact]
    public void BlockCosts_SumToTheLocalCost()
    {
        var ir = ParseAndLowerIr(@"
            local total = 0

            for i = 1, 7 do
                total = total + i
            end

            return total
        ");

        var cost = new AnalysisContext(ir).Cost;
        var summed = ir.RootClosure.Blocks.Sum(block => cost.GetBlockCost(block).Value);

        Assert.Equal(cost.GetLocalCost(ir.RootClosure), summed);
    }

    [Fact]
    public void RootClosure_HasNoCallerHeat()
    {
        var ir = ParseAndLowerIr("return 1");
        var estimate = new AnalysisContext(ir).Cost.GetClosureCost(ir.RootClosure);

        Assert.Equal(estimate.LocalCost, estimate.Score);
        Assert.Equal(1, estimate.CallerHeat);
        Assert.Equal(0, estimate.FanIn);
    }

    [Fact]
    public void ClosureCalledFromALoop_InheritsTheHeatOfItsCallSite()
    {
        var ir = ParseAndLowerIr(@"
            local function helper()
                return 1
            end

            local total = 0

            for i = 1, 50 do
                total = total + helper()
            end

            return total
        ");

        var context = new AnalysisContext(ir);
        var graph = context.CallGraph;
        var helper = Assert.Single(graph.GetCallees(ir.RootClosure));
        var site = Assert.Single(graph.GetCallSites(ir.RootClosure));

        var frequency = context.Cost.GetBlockCost(site.Block).Frequency;
        var estimate = context.Cost.GetClosureCost(helper);

        Assert.True(frequency > 1);
        Assert.Equal(frequency, estimate.CallerHeat);
        Assert.Equal(1, estimate.FanIn);
        Assert.True(estimate.Score > estimate.LocalCost);
        Assert.True(estimate.Score <= estimate.LocalCost * CostWeights.Default.MaxAmplification);
    }

    [Fact]
    public void HeatPropagatesThroughEveryHop()
    {
        var ir = ParseAndLowerIr(@"
            local function leaf()
                return 1
            end

            local function middle()
                local sum = 0

                for i = 1, 4 do
                    sum = sum + leaf()
                end

                return sum
            end

            local total = 0

            for i = 1, 20 do
                total = total + middle()
            end

            return total
        ");

        var context = new AnalysisContext(ir);
        var graph = context.CallGraph;
        var middle = Assert.Single(graph.GetCallees(ir.RootClosure));
        var leaf = Assert.Single(graph.GetCallees(middle));
        var leafSite = Assert.Single(graph.GetCallSites(middle));
        var leafFrequency = context.Cost.GetBlockCost(leafSite.Block).Frequency;
        var middleHeat = context.Cost.GetClosureCost(middle).CallerHeat;
        var leafHeat = context.Cost.GetClosureCost(leaf).CallerHeat;

        // A closure called once per entry of its caller is exactly as hot as the
        // caller; three call sites in a row plus the caller's own heat compound.
        Assert.True(middleHeat > 1);
        Assert.True(leafFrequency > 1);
        Assert.Equal(leafFrequency * middleHeat, leafHeat);
        Assert.True(leafHeat > middleHeat);
    }

    [Fact]
    public void FanIn_AmplifiesHeat()
    {
        var ir = ParseAndLowerIr(@"
            local function helper()
                return 1
            end

            local a = helper()
            local b = helper()
            local c = helper()

            return a + b + c
        ");

        var context = new AnalysisContext(ir);
        var helper = Assert.Single(context.CallGraph.GetCallees(ir.RootClosure));
        var estimate = context.Cost.GetClosureCost(helper);

        Assert.Equal(3, estimate.FanIn);

        // Three free call sites at frequency one, boosted by the fan-in multiplier.
        Assert.Equal(3 * (1 + (CostWeights.Default.FanInStep * 2)), estimate.CallerHeat);
    }

    [Fact]
    public void IndirectHeat_SpreadsOverTheClosuresWhoseAddressEscaped()
    {
        var ir = ParseAndLowerIr(@"
            local function callback()
                return 1
            end

            local function apply(f)
                return f()
            end

            return apply(callback)
        ");

        var context = new AnalysisContext(ir);
        var graph = context.CallGraph;
        var callback = Assert.Single(graph.AddressTakenClosures);
        var apply = Assert.Single(graph.GetCallees(ir.RootClosure));
        var estimate = context.Cost.GetClosureCost(callback);

        // `apply` calls a parameter, and the only closure that could be behind it
        // is the callback.
        Assert.True(estimate.IndirectShare > 0);
        Assert.Equal(0, context.Cost.GetClosureCost(apply).IndirectShare);
        Assert.True(estimate.Score > estimate.LocalCost);
    }

    [Fact]
    public void Estimate_IsVersioned()
    {
        var ir = ParseAndLowerIr("return 1");
        var cost = new AnalysisContext(ir).Cost;
        var block = cost.GetBlockCost(ir.RootClosure.AssociatedBlock);
        var closure = cost.GetClosureCost(ir.RootClosure);

        Assert.Equal(ExecutionCostModel.Version, block.Version);
        Assert.Equal(ExecutionCostModel.Version, closure.Version);
    }

    [Fact]
    public void Estimates_AreStableAcrossQueries()
    {
        var ir = ParseAndLowerIr(@"
            local function helper()
                return 1
            end

            return helper()
        ");

        var context = new AnalysisContext(ir);
        var first = context.Cost.GetClosureCost(ir.RootClosure);
        var second = context.Cost.GetClosureCost(ir.RootClosure);

        Assert.Equal(first, second);
    }

    [Fact]
    public void Analysis_OfAClosureWithoutAnExit_DoesNotThrow()
    {
        var ir = ParseAndLowerIr(@"
            local function spin()
                while true do
                end
            end

            return spin
        ");

        var context = new AnalysisContext(ir);
        var spin = Assert.Single(context.CallGraph.Closures.Skip(1));

        Assert.All(spin.Blocks, block => Assert.NotNull(context.Cost.GetBlockCost(block)));
        Assert.NotNull(context.Cost.GetClosureCost(spin));
    }

    [Fact]
    public void Weights_WithInvalidThresholds_AreRejected()
    {
        var ir = ParseAndLowerIr("return 1");
        var weights = new CostWeights { GradeThresholds = [2, 1, 3, 4] };

        Assert.Throws<ArgumentException>(() => new AnalysisContext(ir, weights));
        Assert.Throws<ArgumentException>(() => new CostWeights { GradeThresholds = [1] }.Validate());
    }

    [Fact]
    public void Grades_UseTheConfiguredThresholds()
    {
        var weights = CostWeights.Default;

        Assert.Equal(CostGrade.Cold, weights.GetGrade(weights.GradeThresholds[0]));
        Assert.Equal(CostGrade.Cool, weights.GetGrade(weights.GradeThresholds[0] + 1));
        Assert.Equal(CostGrade.Cool, weights.GetGrade(weights.GradeThresholds[1]));
        Assert.Equal(CostGrade.Warm, weights.GetGrade(weights.GradeThresholds[1] + 1));
        Assert.Equal(CostGrade.Hot, weights.GetGrade(weights.GradeThresholds[2] + 1));
        Assert.Equal(CostGrade.Critical, weights.GetGrade(weights.GradeThresholds[3] + 1));
    }

    private static long ReferenceCost(Closure closure)
    {
        var nesting = new LoopNestingAnalysis(closure);

        long cost = 0;

        foreach (var block in closure.Blocks)
        {
            cost += nesting.GetBlockCost(block);
        }

        return cost;
    }
}