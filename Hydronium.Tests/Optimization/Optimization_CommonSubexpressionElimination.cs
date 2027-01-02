using Hydronium.Core;
using Hydronium.Core.Instructions;

namespace Hydronium.Tests.Optimization;

public class Optimization_CommonSubexpressionElimination : TestBase
{
    // CSE needs to apply to every IConstantInstruction (aside from closures, as those need to be distinct).
    [Theory]
    [InlineData("true")]
    // TODO: Integer kst support: [InlineData("1i")]
    [InlineData("nil")]
    [InlineData("1")]
    [InlineData("'noice'")]
    public void Optimization_CommonSubexpressionElimination_DuplicateConstant_ShouldEliminate(string obj)
    {
        var entry = ParseLowerAndOptimize(@$"
            local a = {obj}
            local b = {obj}
            return a, b
        ");

        var allInstructions = entry.GetAllInstructions().ToList();
        var returnInstruction = Assert.Single(allInstructions.OfType<ReturnInstruction>());

        // Should be the same temporary.
        Assert.Equal(returnInstruction.Arguments[0], returnInstruction.Arguments[1]);
    }

    [Theory]
    [InlineData("true", "false")]
    // TODO: Integer kst support: [InlineData("1i", "2i")]
    [InlineData("1", "2")]
    [InlineData("'hello'", "'world'")]
    public void Optimization_CommonSubexpressionElimination_DifferentConstants_ShouldNotTouch(
        string objA,
        string objB)
    {
        var entry = ParseLowerAndOptimize(@$"
            local a = {objA}
            local b = {objB}
            return a, b
        ");

        var allInstructions = entry.GetAllInstructions().ToList();
        var returnInstruction = Assert.Single(allInstructions.OfType<ReturnInstruction>());

        // Should NOT be the same temporary.
        Assert.NotEqual(returnInstruction.Arguments[0], returnInstruction.Arguments[1]);
    }

    [Fact]
    public void Optimization_CommonSubexpressionElimination_DuplicateBinaryInSameBlock_ShouldEliminate()
    {
        // a + b computed twice in the same block
        // copy propagation is gonna do most of the work here
        // but CommonSubexpressionElimination is gonna clean the final return

        var entry = ParseLowerAndOptimize(@"
            local a = 1
            local b = 2
            local x = a + b
            local y = a + b
            return x, y
        ");

        var allInstructions = entry.GetAllInstructions().ToList();
        var returnInstruction = Assert.Single(allInstructions.OfType<ReturnInstruction>());

        // Should be the same temporary.
        Assert.Equal(returnInstruction.Arguments[0], returnInstruction.Arguments[1]);
    }

    [Fact]
    public void Optimization_CommonSubexpressionElimination_DuplicateUnaryInSameBlock_ShouldEliminate()
    {
        var entry = ParseLowerAndOptimize(@"
            local a = 1
            local x = -a
            local y = -a
            return x, y
        ");

        var allInstructions = entry.GetAllInstructions().ToList();
        var returnInstruction = Assert.Single(allInstructions.OfType<ReturnInstruction>());

        // Should be the same temporary.
        Assert.Equal(returnInstruction.Arguments[0], returnInstruction.Arguments[1]);
    }

    [Fact]
    public void Optimization_CommonSubexpressionElimination_LengthReadAfterTableWrite_ShouldBeKept()
    {
        // `#t` observes the contents of the table, so the writes in between have to
        // make the earlier length unavailable.
        var entry = ParseLowerAndOptimize(@"
            local trace = {}
            trace[#trace + 1] = 'a'
            trace[#trace + 1] = 'b'
            return #trace
        ");

        var lengthReads = entry.GetAllInstructions()
            .OfType<UnaryInstruction>()
            .Where(instruction => instruction.Operator is Operator.Length)
            .ToList();

        Assert.Equal(3, lengthReads.Count);
        Assert.Equal(3, lengthReads.Select(read => read.Destination).Distinct().Count());
    }

    [Fact]
    public void Optimization_CommonSubexpressionElimination_GlobalReadNotEliminated()
    {
        // Two reads of the same global must not by CommonSubexpressionElimination'd
        var entry = ParseLowerAndOptimize(@"
            local x = SomeGlobal
            local y = SomeGlobal
            return x, y
        ");

        var allInstructions = entry.GetAllInstructions().ToList();
        var globalReads = allInstructions.OfType<GetGlobalInstruction>().ToList();

        Assert.True(
            globalReads.Count >= 2,
            "Global reads are not pure and must not be deduplicated by CommonSubexpressionElimination.");
    }

    [Fact]
    public void AppendListInstruction_PatchOperandsAndRemoveAllReadLocations_ShouldUpdateSources()
    {
        var closure = new Closure(argumentCount: 0, variadicArgumentPresent: false, parent: null);
        var block = closure.AssociatedBlock;
        var table = block.CreateVariable("t");
        var source1 = block.CreateVariable("s1");
        var source2 = block.CreateVariable("s2");
        var replacement = block.CreateVariable("r");

        var newTable = new NewTableInstruction(table, 0, block);
        table.Finalize(newTable);
        var load1 = new LoadNumberInstruction(1, source1, block);
        source1.Finalize(load1);
        var load2 = new LoadNumberInstruction(2, source2, block);
        source2.Finalize(load2);
        var loadR = new LoadNumberInstruction(3, replacement, block);
        replacement.Finalize(loadR);

        var append = new AppendListInstruction(table, [source1, source2], block);
        table.AddReadLocation(append);
        source1.AddReadLocation(append);
        source2.AddReadLocation(append);

        append.PatchOperands(source1, replacement);

        Assert.Equal(replacement, append.Sources[0]);
        Assert.DoesNotContain(append, source1.GetReadLocations());
        Assert.Contains(append, replacement.GetReadLocations());

        append.RemoveAllReadLocations();

        Assert.DoesNotContain(append, table.GetReadLocations());
        Assert.DoesNotContain(append, replacement.GetReadLocations());
        Assert.DoesNotContain(append, source2.GetReadLocations());
    }
}