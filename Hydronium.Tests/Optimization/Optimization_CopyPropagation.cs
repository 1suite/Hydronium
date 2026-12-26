using Hydronium.Core.Instructions;

namespace Hydronium.Tests.Optimization;

public class Optimization_CopyPropagation : TestBase
{
    [Fact]
    public void Optimization_CopyPropagation_ShouldEliminateRedundantCopies()
    {
        var entry = ParseLowerAndOptimize(@"
            local a = 1
            local b = a
            return b
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));
        var argument = Assert.Single(returnInstruction.Arguments);

        var loadNumberInstructionberInstruction = Assert.IsType<LoadNumberInstruction>(argument.GetRootWriteLocation());

        Assert.Equal(1d, loadNumberInstructionberInstruction.Value);
    }
}