using Hydronium.Core.Instructions;

namespace Hydronium.Tests.Optimization;

public class Optimization_ConstantSubstitution : TestBase
{
    [Fact]
    public void Optimization_ConstantSubstitution_ShouldReplaceMathConstants()
    {
        var entry = ParseLowerAndOptimize(@"
            local x = math.pi
            return x
        ");

        var allInstructions = entry.GetAllInstructions().ToList();
        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));
        var arg = Assert.Single(returnInstruction.Arguments);

        var root = arg.GetRootWriteLocation();
        var loadNumberInstruction = Assert.IsType<LoadNumberInstruction>(root);

        Assert.Equal(System.Math.PI, loadNumberInstruction.Value);
        Assert.DoesNotContain(allInstructions, i => i is GetTableInstruction);
    }
}