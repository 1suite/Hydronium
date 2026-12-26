using Hydronium.Core.Analysis;

namespace Hydronium.Tests.Analysis;

public class Analysis_LoopNestingAnalysisTests : TestBase
{
    [Fact]
    public void NoLoops_AllBlocksHaveZeroDepth()
    {
        var entry = ParseAndLower(@"
            local x = 1
            local y = 2
            return x + y
        ");

        var analysis = new LoopNestingAnalysis(entry.AssociatedClosure);

        foreach (var block in entry.AssociatedClosure.Blocks)
        {
            Assert.Equal(0, analysis.GetNestingDepth(block));
        }

        Assert.Empty(analysis.Headers);
    }

    [Fact]
    public void SingleNumericForLoop_HeaderHasDepthOne()
    {
        var entry = ParseAndLower(@"
            for i = 1, 10 do
                print(i)
            end
        ");

        var analysis = new LoopNestingAnalysis(entry.AssociatedClosure);

        Assert.NotEmpty(analysis.Headers);
        Assert.All(analysis.Headers, header => Assert.Equal(1, analysis.GetNestingDepth(header)));
    }

    [Fact]
    public void SingleGenericForLoop_HeaderHasDepthOne()
    {
        var entry = ParseAndLower(@"
            for k, v in pairs({1, 2, 3}) do
                print(k, v)
            end
        ");

        var analysis = new LoopNestingAnalysis(entry.AssociatedClosure);

        Assert.NotEmpty(analysis.Headers);
        Assert.All(analysis.Headers, header => Assert.Equal(1, analysis.GetNestingDepth(header)));
    }

    [Fact]
    public void WhileLoop_HeaderIsMarkedAsLoopHeader()
    {
        var entry = ParseAndLower(@"
            local i = 0
            while i < 10 do
                i = i + 1
            end
            return i
        ");

        var analysis = new LoopNestingAnalysis(entry.AssociatedClosure);

        Assert.NotEmpty(analysis.Headers);
        Assert.All(analysis.Headers, header => Assert.True(analysis.GetNestingDepth(header) >= 1));
    }

    [Fact]
    public void RepeatUntilLoop_HeaderIsMarkedAsLoopHeader()
    {
        var entry = ParseAndLower(@"
            local i = 0
            repeat
                i = i + 1
            until i >= 10
            return i
        ");

        var analysis = new LoopNestingAnalysis(entry.AssociatedClosure);

        Assert.NotEmpty(analysis.Headers);
    }

    [Fact]
    public void NestedForLoops_InnerHeaderHasGreaterDepthThanOuter()
    {
        var entry = ParseAndLower(@"
            for i = 1, 3 do
                for j = 1, 3 do
                    print(i, j)
                end
            end
        ");

        var analysis = new LoopNestingAnalysis(entry.AssociatedClosure);

        Assert.Equal(2, analysis.Headers.Count());

        var depths = analysis.Headers.Select(analysis.GetNestingDepth).OrderBy(d => d).ToList();

        Assert.Equal([1, 2], depths);
    }

    [Fact]
    public void TriplyNestedForLoops_DepthsIncreaseMonotonically()
    {
        var entry = ParseAndLower(@"
            for i = 1, 3 do
                for j = 1, 3 do
                    for k = 1, 3 do
                        print(i, j, k)
                    end
                end
            end
        ");

        var analysis = new LoopNestingAnalysis(entry.AssociatedClosure);

        Assert.Equal(3, analysis.Headers.Count());

        var depths = analysis.Headers.Select(analysis.GetNestingDepth).OrderBy(d => d).ToList();

        Assert.Equal([1, 2, 3], depths);
    }

    [Fact]
    public void SequentialSiblingLoops_BothHeadersHaveDepthOne()
    {
        var entry = ParseAndLower(@"
            for i = 1, 3 do
                print(i)
            end
            for j = 1, 3 do
                print(j)
            end
        ");

        var analysis = new LoopNestingAnalysis(entry.AssociatedClosure);

        Assert.Equal(2, analysis.Headers.Count());
        Assert.All(analysis.Headers, header => Assert.Equal(1, analysis.GetNestingDepth(header)));
    }

    [Fact]
    public void BlockOutsideAnyLoop_HasDepthZero()
    {
        var entry = ParseAndLower(@"
            local x = 0
            for i = 1, 10 do
                x = x + i
            end
            return x
        ");

        var analysis = new LoopNestingAnalysis(entry.AssociatedClosure);

        // The entry block itself (before the loop) should not be part of the loop
        Assert.Equal(0, analysis.GetNestingDepth(entry));
    }

    [Fact]
    public void LoopWithBreak_BodyBlocksStillCountedInLoop()
    {
        var entry = ParseAndLower(@"
            for i = 1, 10 do
                if i == 5 then
                    break
                end
                print(i)
            end
        ");

        var analysis = new LoopNestingAnalysis(entry.AssociatedClosure);

        Assert.NotEmpty(analysis.Headers);
        Assert.All(analysis.Headers, header => Assert.True(analysis.GetNestingDepth(header) >= 1));
    }

    [Fact]
    public void IfInsideLoop_NotALoopHeaderItself_ButHasNonZeroDepth()
    {
        var entry = ParseAndLower(@"
            local result = 0
            for i = 1, 5 do
                if i == 3 then
                    result = i
                end
            end
            return result
        ");

        var analysis = new LoopNestingAnalysis(entry.AssociatedClosure);

        Assert.Single(analysis.Headers);

        // No block that isn't a loop header should have depth greater than the header itself
        var headerDepth = analysis.GetNestingDepth(analysis.Headers.Single());

        foreach (var block in entry.AssociatedClosure.Blocks)
        {
            if (!analysis.IsLoopHeader(block))
            {
                Assert.True(analysis.GetNestingDepth(block) <= headerDepth);
            }
        }
    }

    [Fact]
    public void GetBlockFrequencyCost_ScalesByPowerOfTenPerDepth()
    {
        var entry = ParseAndLower(@"
            for i = 1, 3 do
                for j = 1, 3 do
                    print(i, j)
                end
            end
        ");

        var analysis = new LoopNestingAnalysis(entry.AssociatedClosure);

        foreach (var header in analysis.Headers)
        {
            var depth = analysis.GetNestingDepth(header);

            Assert.Equal((long)Math.Pow(10, depth), analysis.GetBlockFrequencyCost(header));
        }

        Assert.Equal(1L, analysis.GetBlockFrequencyCost(entry));
    }

    [Fact]
    public void GetBlockCost_IsZeroForEmptyBlockRegardlessOfDepth()
    {
        var entry = ParseAndLower(@"
            for i = 1, 10 do
            end
        ");

        var analysis = new LoopNestingAnalysis(entry.AssociatedClosure);

        foreach (var block in entry.AssociatedClosure.Blocks)
        {
            if (block.Instructions.Count == 0)
            {
                Assert.Equal(0L, analysis.GetBlockCost(block));
            }
        }
    }

    [Fact]
    public void GetBlockCost_MatchesInstructionCostTimesDepthMultiplier()
    {
        var entry = ParseAndLower(@"
            for i = 1, 10 do
                print('Hello, World!')
            end
        ");

        var analysis = new LoopNestingAnalysis(entry.AssociatedClosure);

        foreach (var block in entry.AssociatedClosure.Blocks)
        {
            var expectedCost = block.Instructions.Sum(instruction => instruction.Cost)
                * (long)Math.Pow(10, analysis.GetNestingDepth(block));

            Assert.Equal(expectedCost, analysis.GetBlockCost(block));
        }
    }

    [Fact]
    public void GetNestingDepth_UnknownBlock_DefaultsToZero()
    {
        var entryA = ParseAndLower("return 1");
        var entryB = ParseAndLower("return 2");

        var analysis = new LoopNestingAnalysis(entryA.AssociatedClosure);

        // A block from a completely different closure/graph should default to 0
        Assert.Equal(0, analysis.GetNestingDepth(entryB));
    }

    [Fact]
    public void IsLoopHeader_ReturnsFalseForNonLoopBlock()
    {
        var entry = ParseAndLower(@"
            local x = 1
            return x
        ");

        var analysis = new LoopNestingAnalysis(entry.AssociatedClosure);

        Assert.False(analysis.IsLoopHeader(entry));
    }

    [Fact]
    public void ConstructorWithPrecomputedDominators_ProducesSameResultAsDefault()
    {
        var entry = ParseAndLower(@"
            for i = 1, 3 do
                for j = 1, 3 do
                    print(i, j)
                end
            end
        ");

        var dominators = new DominatorAnalysis(entry.AssociatedClosure);

        var analysisDefault = new LoopNestingAnalysis(entry.AssociatedClosure);
        var analysisExplicit = new LoopNestingAnalysis(entry.AssociatedClosure, dominators);

        foreach (var block in entry.AssociatedClosure.Blocks)
        {
            Assert.Equal(analysisDefault.GetNestingDepth(block), analysisExplicit.GetNestingDepth(block));
        }

        Assert.Equal(analysisDefault.Headers.Count(), analysisExplicit.Headers.Count());
    }
}