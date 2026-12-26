using Hydronium.Core.Instructions;
using Hydronium.Core.Optimization;

namespace Hydronium.Tests.Optimization;

public class Optimization_DeadStoreElimination : TestBase
{
    [Fact]
    public void Optimization_DeadStoreElimination_ShouldRemoveSingleAssignationUnusedLocals()
    {
        var entry = ParseLowerAndOptimize(@"
            local unused = 5
            return 1
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        Assert.DoesNotContain(allInstructions, i => i is LoadNumberInstruction ln && ln.Value == 5d);
        Assert.DoesNotContain(allInstructions, i => i is SetLocalInstruction sl && sl.Destination.Name == "unused");
    }

    [Fact]
    public void Optimization_DeadStoreElimination_ShouldNotRemoveSingleAssignationUsedLocals()
    {
        var entry = ParseLowerAndOptimize(@"
            local unused = 5
            return unused
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        Assert.Contains(allInstructions, i => i is LoadNumberInstruction ln && ln.Value == 5d);
    }

    [Fact]
    public void Optimization_DeadStoreElimination_ShouldRemoveMultiAssignationUnusedLocals()
    {
        var entry = ParseLowerAndOptimize(@"
            local unused1, unused2, unused3 = f()
            return 1
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        var callInstruction = (CallInstruction)Assert.Single(allInstructions, i => i is CallInstruction);

        Assert.Empty(callInstruction.Destinations);
    }

    [Fact]
    public void Optimization_DeadStoreElimination_ShouldNotRemoveMultiAssignationUsedLocals()
    {
        var entry = ParseLowerAndOptimize(@"
            local unused1, unused2, unused3 = f()
            return unused1, unused2, unused3
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        var callInstruction = (CallInstruction)Assert.Single(allInstructions, i => i is CallInstruction);

        Assert.Equal(3, callInstruction.Destinations.Count);
    }

    [Fact]
    public void Optimization_DeadStoreElimination_ShouldNotThrowOnAppendListVariadic()
    {
        var entry = ParseLowerAndOptimize(@"
            return {1, 2, f()}
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        Assert.Single(allInstructions, i => i is AppendListVariadicInstruction);
    }

    [Theory]
    [InlineData("local t = { 1 } local unused = t.name return 1")]
    [InlineData("local t = { 1 } local unused = t[1] return 1")]
    [InlineData("local unused = SomeGlobal return 1")]
    public void Optimization_DeadStoreElimination_ShouldKeepUnreadTableReads(string source)
    {
        // Reading a table can run an __index metamethod, so a read nothing uses is not dead.
        Assert.True(HasTableRead(source, shouldAggressivelyOptimize: false));
    }

    [Theory]
    [InlineData("local t = { 1 } local unused = t.name return 1")]
    [InlineData("local t = { 1 } local unused = t[1] return 1")]
    [InlineData("local unused = SomeGlobal return 1")]
    public void Optimization_DeadStoreElimination_ShouldDropUnreadTableReadsWhenAggressive(string source)
    {
        Assert.False(HasTableRead(source, shouldAggressivelyOptimize: true));
    }

    [Fact]
    public void Optimization_DeadStoreElimination_ShouldKeepReadTableValuesInBothModes()
    {
        const string source = "local t = { 1 } local used = t.name return used";

        Assert.True(HasTableRead(source, shouldAggressivelyOptimize: false));
        Assert.True(HasTableRead(source, shouldAggressivelyOptimize: true));
    }

    // Runs the passes the pipeline builds, so the flag reaches the pass the way a caller does.
    private static bool HasTableRead(string source, bool shouldAggressivelyOptimize)
    {
        var ir = ParseAndLowerIr(source);

        OptimizationPipeline.CreateDefault(shouldAggressivelyOptimize).Run(ir);

        return ir.RootClosure.Blocks
            .SelectMany(block => block.Instructions)
            .Any(instruction => instruction is GetTableInstruction or GetGlobalInstruction);
    }

    [Fact]
    public void Optimization_DeadStoreElimination_ShouldPreserveMultiReturnPositions()
    {
        var ir = ParseLowerAndOptimizeIr(@"
            local function TwoResults(): (number, number)
                return 11, 22
            end

            local function Identity(Value: number): number
                return Value
            end

            local function SelectSecond(): number
                local _, Second = TwoResults()
                return Identity(Second)
            end

            return SelectSecond
        ");

        var calls = ir.GetAllBlocks()
            .SelectMany(block => block.Instructions)
            .OfType<CallInstruction>()
            .ToList();

        // Destinations are positional: the discarded first slot must stay so
        // Second keeps receiving the second return value instead of the first.
        var multiReturnCall = Assert.Single(calls, call => call.Destinations.Count > 0);

        Assert.Equal(2, multiReturnCall.Destinations.Count);
    }

    [Fact]
    public void Optimization_DeadStoreElimination_ShouldStillDropTrailingDeadDestinations()
    {
        var ir = ParseLowerAndOptimizeIr(@"
            local function TwoResults(): (number, number)
                return 11, 22
            end

            local function SelectFirst(): number
                local First, _ = TwoResults()
                return First
            end

            return SelectFirst
        ");

        var calls = ir.GetAllBlocks()
            .SelectMany(block => block.Instructions)
            .OfType<CallInstruction>()
            .ToList();

        var multiReturnCall = Assert.Single(calls, call => call.Destinations.Count > 0);

        Assert.Single(multiReturnCall.Destinations);
    }
}