using Hydronium.Core;
using Hydronium.Core.Analysis;
using Hydronium.Core.Instructions;

namespace Hydronium.Tests.Analysis;

/// <summary>
/// Checks SSA liveness at instruction and control-flow boundaries.
/// </summary>
public class Analysis_LivenessAnalysisTests : TestBase
{
    /// <summary>
    /// A loop update is needed only on the edge that supplies it to the phi.
    /// </summary>
    [Fact]
    public void LoweredLoopSeparatesInitialAndCarriedValues()
    {
        var ir = ParseAndLowerIr("local x = 0 while cond do x += 1 end return x");
        var context = new AnalysisContext(ir);
        var facts = context.GetDefUse(ir.RootClosure);
        var live = context.GetLiveness(ir.RootClosure);
        var phi = facts.Instructions.OfType<PhiInstruction>().First();
        var initial = phi.Candidates.Single(c => c.Predecessor == ir.EntryBlock);
        var update = phi.Candidates.Single(c => c != initial);

        Assert.Contains(initial.Value, live.OnEdge(ir.EntryBlock, phi.Parent));
        Assert.DoesNotContain(update.Value, live.OnEdge(ir.EntryBlock, phi.Parent));
        Assert.Contains(update.Value, live.OnEdge(update.Predecessor, phi.Parent));
        Assert.Contains(update.Value, live.AcrossBackEdges);
        Assert.DoesNotContain(initial.Value, live.AcrossBackEdges);
        Assert.DoesNotContain(phi.Destination, live.LiveIn(phi.Parent));
        Assert.Contains(phi.Destination, live.After(phi));
        Assert.Same(live, context.GetLiveness(ir.RootClosure));
    }

    /// <summary>
    /// All phis see the same boundaries, including a parallel swap on a self-edge.
    /// </summary>
    [Fact]
    public void ParallelPhisAndCriticalEdgesStayDistinct()
    {
        var closure = new Closure(0, false, null);
        var entry = closure.AssociatedBlock;
        var loop = new BasicBlock(closure, null);
        var exit = new BasicBlock(closure, null);
        var a = entry.InstructionEmitter.LoadNumber(1, new("v")).Destination;
        var b = entry.InstructionEmitter.LoadNumber(2, new("v")).Destination;
        var invariant = entry.InstructionEmitter.LoadNumber(3, new("v")).Destination;

        entry.InstructionEmitter.Jump(loop);
        entry.AddSuccessor(loop);

        var x = new Variable("v");
        var y = new Variable("v");
        var first = loop.InstructionEmitter.Phi([new(a, entry), new(y, loop)], x);
        var second = loop.InstructionEmitter.Phi([new(x, loop), new(b, entry)], y);
        var branch = loop.InstructionEmitter.JumpIf(x, loop, exit);

        loop.AddSuccessor(loop);
        loop.AddSuccessor(exit);
        exit.InstructionEmitter.Return([invariant, x], false);

        var live = new AnalysisContext(new LuauIR(entry, closure)).GetLiveness(closure);

        Assert.Empty(live.LiveIn(entry));
        Assert.True(live.LiveOut(entry).SetEquals([a, b, invariant]));
        Assert.True(live.LiveIn(loop).SetEquals([invariant]));
        Assert.True(live.Before(first).SetEquals([invariant]));
        Assert.True(live.Before(second).SetEquals(live.Before(first)));
        Assert.True(live.After(first).SetEquals([invariant, x, y]));
        Assert.True(live.After(second).SetEquals(live.After(first)));
        Assert.True(live.Before(branch).SetEquals(live.After(second)));
        Assert.True(live.OnEdge(loop, loop).SetEquals([invariant, x, y]));
        Assert.True(live.OnEdge(loop, exit).SetEquals([invariant, x]));
        Assert.True(live.AcrossBackEdges.SetEquals([invariant, x, y]));
        Assert.True(live.After(branch).SetEquals(live.LiveOut(loop)));
        Assert.Empty(live.LiveOut(exit));
    }

    /// <summary>
    /// Results, dying arguments, copies and captured memory are not surviving SSA values.
    /// </summary>
    [Fact]
    public void CallCrossingsExcludeDefinitionsAndLastUses()
    {
        var closure = new Closure(0, false, null);
        var entry = closure.AssociatedBlock;
        var emit = entry.InstructionEmitter;
        var source = emit.LoadNumber(1, new("v")).Destination;
        var copy = emit.SetLocal(source, new("v"));
        var cell = entry.CreateCell("v");

        emit.SetCell(cell, source);

        var arg = emit.LoadNumber(2, new("arg")).Destination;
        var callee = new Variable("f");
        var result = new Variable("v");
        var call = emit.Call(callee, [arg, arg, copy.Destination], [new("unused"), result], false, false);
        var load = emit.LoadCell(cell, new("v"));
        var ret = emit.Return([result, copy.Destination, load.Destination], false);

        var live = new AnalysisContext(new LuauIR(entry, closure)).GetLiveness(closure);

        Assert.True(live.LiveIn(entry).SetEquals([callee]));
        Assert.True(live.Before(call).SetEquals([callee, arg, copy.Destination]));
        Assert.True(live.After(call).SetEquals([result, copy.Destination]));
        Assert.True(live.AcrossCalls.SetEquals([copy.Destination]));
        Assert.True(live.AcrossSuspension.SetEquals([copy.Destination]));
        Assert.True(live.Before(ret).SetEquals(ret.Arguments));
        Assert.Empty(live.After(ret));
    }

    /// <summary>
    /// An explicitly trusted non-yielding call still counts as a call.
    /// </summary>
    [Fact]
    public void EffectsDistinguishSuspensionFromCalls()
    {
        var closure = new Closure(0, false, null);
        var entry = closure.AssociatedBlock;
        var emit = entry.InstructionEmitter;
        var n = emit.LoadNumber(1, new("n")).Destination;

        emit.Emit(new FastCallInstruction(BuiltIn.MathAbs, [n], [], false, false, entry));
        emit.Return([n], false);

        var ir = new LuauIR(entry, closure);
        var trusted = new AnalysisContext(ir, null, true).GetLiveness(closure);

        Assert.True(trusted.AcrossCalls.SetEquals([n]));
        Assert.Empty(trusted.AcrossSuspension);
        Assert.Contains(n, new AnalysisContext(ir).GetLiveness(closure).AcrossSuspension);
    }

    /// <summary>
    /// Back-edge facts do not require a loop-carried phi or a reachable exit.
    /// </summary>
    [Fact]
    public void PhiFreeCyclePropagatesThroughEmptyBlocks()
    {
        var closure = new Closure(0, false, null);
        var entry = closure.AssociatedBlock;
        var header = new BasicBlock(closure, null);
        var latch = new BasicBlock(closure, null);
        var n = entry.InstructionEmitter.LoadNumber(1, new("n")).Destination;

        entry.AddSuccessor(header);
        header.InstructionEmitter.SetGlobal(n, "result");
        header.AddSuccessor(latch);
        latch.AddSuccessor(header);

        var live = new AnalysisContext(new LuauIR(entry, closure)).GetLiveness(closure);

        Assert.True(live.LiveIn(latch).SetEquals([n]));
        Assert.True(live.LiveOut(latch).SetEquals([n]));
        Assert.True(live.AcrossBackEdges.SetEquals([n]));
        Assert.True(live.AcrossSuspension.SetEquals([n]));
        Assert.Empty(live.LiveIn(entry));
    }

    /// <summary>
    /// Wide sets share history but expose independent, stable views to concurrent readers.
    /// </summary>
    [Fact]
    public void LongBlockHasStableProgramPoints()
    {
        var closure = new Closure(0, false, null);
        var entry = closure.AssociatedBlock;
        var emit = entry.InstructionEmitter;
        var loads = Enumerable.Range(0, 2048).Select(i => emit.LoadNumber(i, new("v"))).ToArray();
        var values = loads.Select(static load => load.Destination).ToList();
        var ret = emit.Return(values, false);

        var context = new AnalysisContext(new LuauIR(entry, closure));
        var live = context.GetLiveness(closure);

        Parallel.For(0, loads.Length, i =>
        {
            Assert.Equal(i, live.Before(loads[i]).Count);
            Assert.Equal(i + 1, live.After(loads[i]).Count);
            Assert.Contains(values[i], live.After(loads[i]));
            Assert.DoesNotContain(values[i], live.Before(loads[i]));
        });

        Variable[] order = [.. live.Before(ret)];

        Assert.Equal(values, order);
        Assert.Empty(live.AcrossCalls);
        Assert.Empty(live.AcrossBackEdges);
    }

    /// <summary>
    /// Dead instructions are skipped without compaction and snapshots survive invalidation.
    /// </summary>
    [Fact]
    public void TombstonesAndForeignPositionsAreNotProgramPoints()
    {
        var closure = new Closure(0, false, null);
        var entry = closure.AssociatedBlock;
        var emit = entry.InstructionEmitter;
        var n = emit.LoadNumber(1, new("n")).Destination;
        var dead = emit.SetGlobal(n, "result");
        var ret = emit.Return([n], false);
        var original = entry.Instructions;

        entry.RemoveInstruction(dead);

        var context = new AnalysisContext(new LuauIR(entry, closure));
        var live = context.GetLiveness(closure);

        Assert.Contains(dead, original);
        Assert.Empty(live.AcrossSuspension);
        Assert.Throws<KeyNotFoundException>(() => live.Before(dead));
        Assert.Throws<KeyNotFoundException>(() => live.OnEdge(entry, entry));
        Assert.Throws<KeyNotFoundException>(() => live.LiveIn(new Closure(0, false, null).AssociatedBlock));

        ret.Arguments.Clear();
        context.Invalidate(closure);

        Assert.Empty(context.GetLiveness(closure).Before(ret));
        Assert.True(live.Before(ret).SetEquals([n]));
    }
}