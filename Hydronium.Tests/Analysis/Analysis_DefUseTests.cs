using Hydronium.Core;
using Hydronium.Core.Analysis;
using Hydronium.Core.Instructions;

namespace Hydronium.Tests.Analysis;

public class Analysis_DefUseTests : TestBase
{
    [Fact]
    public void RepeatedOperandsAndImplicitSpreadsKeepTheirRoles()
    {
        var ir = ParseAndLowerIr("local a,b = f() return g(a,a,b,h(...))");
        var facts = new AnalysisContext(ir).GetDefUse(ir.RootClosure);
        var calls = facts.Instructions.OfType<CallInstruction>().ToArray();

        Assert.Equal(2, facts.Definitions(calls[0]).Count);
        Assert.Same(calls[0], facts.Definition(calls[0].Destinations[1]));
        Assert.Same(calls[1], facts.SpreadProducer(calls[2]));
        Assert.Null(facts.SpreadProducer(calls[1]));
        Assert.Same(calls[2], facts.SpreadProducer(facts.Instructions.OfType<ReturnInstruction>().Single()));
    }

    [Fact]
    public void DuplicateUsesAndTombstonesDoNotDependOnReadLists()
    {
        var ir = ParseAndLowerIr("local a = 1 return 2");
        var block = ir.EntryBlock;
        var instructions = block.Instructions;
        var value = new Variable("v");
        var pair = new ReturnInstruction([value, value], false, block);

        instructions.Insert(0, pair);

        var dead = instructions[1];
        block.RemoveInstruction(dead);

        var context = new AnalysisContext(ir);
        var facts = context.GetDefUse(ir.RootClosure);

        Assert.Contains(dead, instructions);
        Assert.DoesNotContain(dead, facts.Instructions);
        Assert.Equal([0, 1], facts.Uses(value).Select(use => use.Index));
        Assert.Same(facts, context.GetDefUse(ir.RootClosure));

        pair.Arguments.RemoveAt(1);
        context.Invalidate(ir.RootClosure);

        Assert.Single(context.GetDefUse(ir.RootClosure).Uses(value));
        Assert.Equal(2, facts.Uses(value).Count);
    }

    [Fact]
    public void LoopInputsBelongToTheirIncomingEdges()
    {
        var ir = ParseAndLowerIr("local x = 0 while cond do x += 1 end return x");
        var facts = new AnalysisContext(ir).GetDefUse(ir.RootClosure);
        var phi = facts.Instructions.OfType<PhiInstruction>().First();

        Assert.Equal(2, facts.Operands(phi).Count);

        var inputs = phi.Candidates
            .SelectMany(c => facts.Uses(c.Value))
            .Where(use => use.Instruction == phi)
            .ToList();

        Assert.Single(inputs, use => use.IsLoopCarried);
        Assert.All(inputs, use => Assert.Same(phi.Candidates[use.Index].Predecessor, use.Predecessor));
    }
}