using Hydronium.Core;
using Hydronium.Core.Instructions;

namespace Hydronium.Tests.Optimization;

public class Optimization_CellPromotionPass : TestBase
{
    [Fact]
    public void Optimization_CellPromotion_UnusedCapturingClosureAllowsPromotion()
    {
        var entry = ParseLowerAndOptimize(@"
            local x = 5
            local function unused()
                return x
            end
            return x
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        Assert.DoesNotContain(allInstructions, i => i is SetCellInstruction sc && sc.Cell.Name == "x");
        Assert.DoesNotContain(allInstructions, i => i is LoadCellInstruction lc && lc.Cell.Name == "x");

        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));
        var arg = Assert.Single(returnInstruction.Arguments);
        var loadNumberInstruction = Assert.IsType<LoadNumberInstruction>(arg.GetRootWriteLocation());

        Assert.Equal(5d, loadNumberInstruction.Value);
    }
}