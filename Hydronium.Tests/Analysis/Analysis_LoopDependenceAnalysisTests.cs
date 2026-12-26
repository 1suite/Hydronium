using Hydronium.Core;
using Hydronium.Core.Analysis;
using Hydronium.Core.Instructions;

namespace Hydronium.Tests.Analysis;

/// <summary>
/// Natural-loop structure and dependencies across one or more backedges.
/// </summary>
public class Analysis_LoopDependenceAnalysisTests : TestBase
{
    /// <summary>
    /// Numeric-for lowering puts an extra forwarding phi on the shared latch.
    /// </summary>
    [Fact]
    public void SecondaryCounterSurvivesOnlyUnconditionalLatchForwarding()
    {
        var ir = ParseAndLowerIr("local n = 2 for i = 1, 4 do n = 3 + n end return n");
        var facts = new AnalysisContext(ir).GetLoopDependences(ir.RootClosure);
        var header = Assert.Single(facts.Headers);
        var control = Assert.IsType<NumericForLoopInstruction>(header.Terminator);
        var second = Assert.Single(
            facts.GetInductions(header),
            induction => induction.Counter != control.Counter);

        Assert.Same(second.Update.Left, second.Step);
        Assert.False(second.Subtract);

        var skipped = ParseAndLowerIr("local n = 2 for i = 1, 4 do if skip then continue end n += 3 end return n");
        var conditional = new AnalysisContext(skipped).GetLoopDependences(skipped.RootClosure);
        var other = Assert.Single(conditional.Headers);

        Assert.Equal(2, conditional.GetCarriedSsa(other).Count);
        Assert.Same(Assert.IsType<NumericForLoopInstruction>(other.Terminator).Counter,
            Assert.Single(conditional.GetInductions(other)).Counter);
    }

    /// <summary>
    /// Read/write and write/read pairs use the write as the clobber in both directions.
    /// </summary>
    [Fact]
    public void TrustedDisjointBufferSlicesAndUntrustedBindings()
    {
        var closure = new Closure(1, false, null);
        var entry = closure.AssociatedBlock;
        var loop = new BasicBlock(closure, null);
        var arg = entry.InstructionEmitter.LoadArgument(0, new("b")).Destination;
        var zero = entry.InstructionEmitter.LoadNumber(0, new("zero")).Destination;
        var four = entry.InstructionEmitter.LoadNumber(4, new("four")).Destination;

        entry.InstructionEmitter.Jump(loop);
        entry.AddSuccessor(loop);

        var emit = loop.InstructionEmitter;
        var write = emit.Emit(
            new FastCallInstruction(BuiltIn.BufferWriteUInt32, [arg, zero, zero], [], false, false, loop));
        var read = emit.Emit(
            new FastCallInstruction(BuiltIn.BufferReadUInt16, [arg, four], [], false, false, loop));

        emit.Jump(loop);
        loop.AddSuccessor(loop);

        var ir = new LuauIR(entry, closure);
        var trusted = new AnalysisContext(ir, null, true).GetLoopDependences(closure);

        Assert.Equal(
            (write, write, LoopMemoryDependenceKind.WriteWrite),
            Assert.Single(trusted.GetCarriedMemory(loop)));

        var unknown = new AnalysisContext(ir).GetLoopDependences(closure);

        Assert.Contains((read, write, LoopMemoryDependenceKind.ReadWrite), unknown.GetCarriedMemory(loop));
        Assert.Contains((write, read, LoopMemoryDependenceKind.WriteRead), unknown.GetCarriedMemory(loop));
    }

    /// <summary>
    /// A recurrence is not a guarantee of body execution or counter progress.
    /// </summary>
    [Theory]
    [InlineData("for i = 3, 1 do use(i) end")]
    [InlineData("for i = 1, 3, 0 do use(i) end")]
    [InlineData("for i = 3, 1, -1 do if skip then continue end use(i) end")]
    public void NumericForPreservesBoundsAndBackedge(string source)
    {
        var ir = ParseAndLowerIr(source);
        var context = new AnalysisContext(ir);
        var facts = context.GetLoopDependences(ir.RootClosure);
        var header = Assert.Single(facts.Headers);
        var loop = Assert.IsType<NumericForLoopInstruction>(header.Terminator);
        var latch = Assert.Single(facts.GetLatches(header));

        Assert.Equal((latch, header), Assert.Single(facts.GetBackEdges(header)));
        Assert.Equal((header, loop.Exit), Assert.Single(facts.GetExits(header)));
        Assert.True(facts.TryGetInduction(header, loop.Counter, out var induction));
        Assert.Equal(Assert.Single(facts.GetInductions(header)), induction);
        Assert.Same(header, induction.Header);
        Assert.Same(loop.Counter, induction.Counter);
        Assert.Same(loop.Step, induction.Step);
        Assert.False(induction.Subtract);
        Assert.True(facts.IsInvariant(header, induction.Initial));
        Assert.True(facts.IsInvariant(header, induction.Step));
        Assert.False(facts.IsInvariant(header, induction.Counter));
        Assert.Equal(
            (induction.Phi, latch, induction.Update.Destination),
            Assert.Single(facts.GetCarriedSsa(header)));
        Assert.Same(facts, context.GetLoopDependences(ir.RootClosure));
    }

    /// <summary>
    /// Only the phi inputs belonging to this header are carried by its loop.
    /// </summary>
    [Fact]
    public void NestedCountersAndEffectsAreRelativeToTheHeader()
    {
        var ir = ParseAndLowerIr("for i = 1, 5 do for j = 1, i do f(i, j) end end");
        var facts = new AnalysisContext(ir).GetLoopDependences(ir.RootClosure);

        Assert.Equal(2, facts.Headers.Count);

        var outer = Assert.Single(facts.GetInductions(facts.Headers[0]));
        var inner = Assert.Single(facts.GetInductions(facts.Headers[1]));

        Assert.True(facts.IsInvariant(inner.Header, outer.Counter));
        Assert.False(facts.IsInvariant(outer.Header, inner.Counter));

        foreach (var header in facts.Headers)
        {
            Assert.Single(facts.GetCarriedSsa(header));
            Assert.Contains(
                facts.GetCarriedMemory(header),
                edge => edge.Source is CallInstruction && edge.Source == edge.Target);
        }
    }

    /// <summary>
    /// Continue can bypass an update. A break edge is not a latch.
    /// </summary>
    [Fact]
    public void SkippedUpdatesHaveCarriedInputsButNoInduction()
    {
        var ir = ParseAndLowerIr("""
            local n = 0
            while cond do
                if done then break end
                if skip then continue end
                n += 1
            end
            return n
            """);

        var facts = new AnalysisContext(ir).GetLoopDependences(ir.RootClosure);
        var header = Assert.Single(facts.Headers);

        Assert.Equal(2, facts.GetLatches(header).Count);
        Assert.Equal(2, facts.GetExits(header).Count);
        Assert.Equal(2, facts.GetCarriedSsa(header).Count);
        Assert.All(facts.GetCarriedSsa(header), edge => Assert.Contains(edge.Latch, facts.GetLatches(header)));
        Assert.Empty(facts.GetInductions(header));
    }

    /// <summary>
    /// An invariant step must update the numeric phi on every path.
    /// </summary>
    [Theory]
    [InlineData("if test then n += 1 end")]
    [InlineData("n = 1 - n")]
    [InlineData("n += n")]
    [InlineData("n += unknown")]
    public void ConditionalOrDynamicUpdatesAreNotInductions(string body)
    {
        var ir = ParseAndLowerIr($"local n = 0 while cond do {body} end return n");
        var facts = new AnalysisContext(ir).GetLoopDependences(ir.RootClosure);
        var header = Assert.Single(facts.Headers);

        Assert.NotEmpty(facts.GetCarriedSsa(header));
        Assert.Empty(facts.GetInductions(header));
    }

    /// <summary>
    /// Pure computations may be invariant; identities and mutable reads are not.
    /// </summary>
    [Fact]
    public void SelfLoopDistinguishesValueAndMemoryDependences()
    {
        var closure = new Closure(0, false, null);
        var entry = closure.AssociatedBlock;
        var header = new BasicBlock(closure, null);
        var cell = entry.CreateCell("a");
        var other = entry.CreateCell("b");
        var initial = entry.InstructionEmitter.LoadNumber(8, new("start")).Destination;

        entry.InstructionEmitter.Jump(header);
        entry.AddSuccessor(header);

        var emit = header.InstructionEmitter;
        var phi = emit.Phi([new(initial, entry)], new("counter"));
        var copy = emit.SetLocal(phi.Destination, new("copy")).Destination;
        var one = emit.LoadNumber(1, new("one")).Destination;
        var step = emit.Binary(one, one, Operator.Plus, new("step")).Destination;
        var update = emit.Binary(copy, step, Operator.Minus, new("update"));

        phi.AddCandidate(emit.SetLocal(update.Destination, new("next")).Destination, header);

        var fresh = emit.NewTable(new("fresh"), 0).Destination;
        var read = emit.LoadCell(cell, new("read"));
        var unrelated = emit.LoadCell(other, new("other"));
        var write = emit.SetCell(cell, read.Destination);

        emit.Jump(header);
        header.AddSuccessor(header);

        var facts = new AnalysisContext(new(entry, closure)).GetLoopDependences(closure);

        Assert.Empty(facts.GetExits(header));
        Assert.Equal((header, header), Assert.Single(facts.GetBackEdges(header)));

        var induction = Assert.Single(facts.GetInductions(header));

        Assert.True(induction.Subtract);
        Assert.Same(update, induction.Update);
        Assert.True(facts.IsInvariant(header, step));
        Assert.False(facts.IsInvariant(header, fresh));
        Assert.False(facts.IsInvariant(header, read.Destination));
        Assert.False(facts.IsInvariant(header, unrelated.Destination));
        Assert.False(facts.IsInvariant(header, new Variable("unbound")));

        var edges = facts.GetCarriedMemory(header).ToArray();

        Assert.Equal(3, edges.Length);
        Assert.Contains((write, read, LoopMemoryDependenceKind.WriteRead), edges);
        Assert.Contains((read, write, LoopMemoryDependenceKind.ReadWrite), edges);
        Assert.Contains((write, write, LoopMemoryDependenceKind.WriteWrite), edges);
    }

    /// <summary>
    /// Unknown calls may both observe and modify memory, including their own previous writes.
    /// </summary>
    [Fact]
    public void UnknownCallsAreNotReadOnlyOrDisjoint()
    {
        var ir = ParseAndLowerIr("for i = 1, 3 do f() g() end");
        var context = new AnalysisContext(ir);
        var calls = context.GetDefUse(ir.RootClosure).Instructions.OfType<CallInstruction>().ToArray();
        var facts = context.GetLoopDependences(ir.RootClosure);
        var header = Assert.Single(facts.Headers);
        var edges = facts.GetCarriedMemory(header).ToArray();

        foreach (var kind in Enum.GetValues<LoopMemoryDependenceKind>())
        {
            Assert.Contains((calls[0], calls[1], kind), edges);
            Assert.Contains((calls[1], calls[0], kind), edges);
            Assert.Contains((calls[0], calls[0], kind), edges);
        }

        Parallel.For(0, 8, _ => Assert.Equal(edges, facts.GetCarriedMemory(header)));
    }

    /// <summary>
    /// Queries on a nonheader, even one containing stores, have no loop facts.
    /// </summary>
    [Fact]
    public void NoBackEdgeMeansNoLoop()
    {
        var ir = ParseAndLowerIr("x = f()");
        var facts = new AnalysisContext(ir).GetLoopDependences(ir.RootClosure);

        Assert.Empty(facts.Headers);
        Assert.Empty(facts.GetCarriedSsa(ir.EntryBlock));
        Assert.Empty(facts.GetCarriedMemory(ir.EntryBlock));
        Assert.False(facts.TryGetInduction(ir.EntryBlock, new Variable("i"), out _));
    }
}