using Hydronium.Core;
using Hydronium.Core.Instructions;

namespace Hydronium.Tests.Optimization;

public class Optimization_BlockFolding : TestBase
{
    [Fact]
    public void Optimization_BlockFolding_ShouldCollapseEmptyBlocks()
    {
        var entry = ParseLowerAndOptimize(@"
            do
            end
            return 1
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        var jumps = allInstructions.OfType<JumpInstruction>().ToList();

        Assert.True(jumps.Count <= 1, "Empty do-blocks should be folded away.");
    }

    [Fact]
    public void Optimization_BlockFolding_ShouldResolvePhiWhenInliningSinglePredecessorJoin()
    {
        var entry = ParseLowerAndOptimize(@"
            local a
            if true then
                a = 1
            end
            return a
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        Assert.Empty(allInstructions.OfType<PhiInstruction>());
        Assert.Empty(allInstructions.OfType<JumpInstruction>());
    }

    [Fact]
    public void Optimization_BlockFolding_ShouldInlineSinglePredecessorBlocks()
    {
        var entry = ParseLowerAndOptimize(@"
            local a = 1
            do
                a = a + 1
                print(a)
            end
            return a
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        var jumps = allInstructions.OfType<JumpInstruction>().ToList();

        Assert.Empty(jumps);
        Assert.Single(entry.AssociatedClosure.Blocks);
    }
}