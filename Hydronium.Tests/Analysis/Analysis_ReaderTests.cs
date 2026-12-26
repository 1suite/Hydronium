using Hydronium.Core.Analysis;

namespace Hydronium.Tests.Analysis;

public class Analysis_ReaderTests : TestBase
{
    [Fact]
    public void VirtualExitCannotInvalidateAnActiveSuccessorEnumerator()
    {
        var ir = ParseAndLowerIr("return 1");
        var successors = ir.EntryBlock.Successors.GetEnumerator();
        var analysis = new AnalysisContext(ir).GetPostDominators(ir.RootClosure);

        Assert.Null(analysis.GetImmediatePostDominator(ir.EntryBlock));
        Assert.False(successors.MoveNext());
    }

    [Theory]
    [InlineData("nesting")]
    [InlineData("cost")]
    [InlineData("trip")]
    public void StructuralQueriesLeavePendingCompactionToTheOwner(string query)
    {
        var ir = ParseAndLowerIr("for i = 1, 4 do end");

        var context = new AnalysisContext(ir);
        var header = Assert.Single(context.GetNaturalLoops(ir.RootClosure).Headers);
        var list = header.Instructions;
        var unused = header.InstructionEmitter.EmitBeforeTerminator().LoadNumber(0, new("unused"));

        header.RemoveInstruction(unused);
        context.Invalidate(ir.RootClosure);

        switch (query)
        {
            case "nesting":
                context.GetLoopNesting(ir.RootClosure).GetBlockCost(header);
                break;

            case "cost":
                context.Cost.GetBlockCost(header);
                break;

            case "trip":
                Assert.True(LoopTripCount.TryGet(header, out _));
                break;
        }

        Assert.Contains(unused, list);
    }
}