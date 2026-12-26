using Hydronium.Core;
using Hydronium.Core.Analysis;
using Hydronium.Core.Instructions;

namespace Hydronium.Tests.Analysis;

/// <summary>
/// Program-wide capture facts for lowered and synthetic closure graphs.
/// </summary>
public class Analysis_CaptureAnalysisTests : TestBase
{
    /// <summary>
    /// A sibling can change what a previously constructed reader observes.
    /// </summary>
    [Fact]
    public void SiblingsShareTheSlotNotAnInitialValue()
    {
        var ir = ParseAndLowerIr("""
            local x = {}
            local function read() return x end
            local function write(value) x = value end
            return read, write
            """);

        var context = new AnalysisContext(ir);
        var facts = context.Captures;
        var cell = Assert.Single(facts.Cells);
        var capture = facts.Get(cell);
        var reader = Assert.Single(capture.Reads).Parent.AssociatedClosure;
        var writer = Assert.Single(
            capture.Writes,
            store => !ReferenceEquals(store.Parent.AssociatedClosure, ir.RootClosure));

        Assert.True(facts.ShareLogicalCell(reader, writer.Parent.AssociatedClosure));
        Assert.Empty(facts.GetCapturedCells(ir.RootClosure));
        Assert.Equal(2, capture.CapturingClosures.Count);
        Assert.True(capture.MayBeReassigned);
        Assert.False(capture.MayHaveMultipleInstances);
        Assert.True(capture.MayEscape);
        Assert.True(facts.MayEscape(reader));
        Assert.Empty(facts.GetCallbackSites(reader));
        Assert.Equal(2, capture.Writes.Count);
        Assert.All(capture.Writes, store => Assert.True(facts.IsCaptured(store.Value)));
        Assert.False(facts.IsCaptured(Assert.Single(capture.Reads).Destination));
    }

    /// <summary>
    /// Passing a factory can expose a binding even when only its child reads it.
    /// </summary>
    [Fact]
    public void CallbackCarriesAChildsUpvalueWithoutReadingIt()
    {
        var ir = ParseAndLowerIr("""
            local value = 42
            local function factory() return function() return value end end
            local cb = if flag then factory else nil
            event:connect(cb)
            """);

        var factory = Assert.Single(ir.RootClosure.NestedClosures);
        var child = Assert.Single(factory.NestedClosures);
        var facts = new AnalysisContext(ir).Captures;
        var slot = Assert.Single(facts.GetCapturedCells(child));

        Assert.Same(slot, Assert.Single(facts.GetCapturedCells(factory)));

        var capture = facts.Get(slot);

        Assert.Same(child, Assert.Single(capture.Reads).Parent.AssociatedClosure);
        Assert.False(capture.MayBeReassigned);
        Assert.True(facts.MayEscape(factory));
        Assert.True(capture.MayEscape);
        Assert.IsType<NameCallInstruction>(Assert.Single(facts.GetCallbackSites(factory)));
        Assert.Empty(facts.GetCallbackSites(child));
    }

    /// <summary>
    /// Loop-local boxes can differ across iterations even when their logical slot is shared.
    /// </summary>
    [Theory]
    [InlineData("for i = 1, 3 do")]
    [InlineData("for _, i in items do")]
    [InlineData("while running do local i = nextItem()")]
    public void LoopLocalsAndWritesToOuterBindingsAreDifferent(string header)
    {
        var ir = ParseAndLowerIr($$"""
            local outer = 0
            {{header}}
                outer += 1
                register(function() return i, outer end, function() i += 1 end)
            end
            """);

        var facts = new AnalysisContext(ir).Captures;
        var inner = facts.Get(Assert.Single(facts.Cells, cell => cell.Name == "i"));
        var outer = facts.Get(Assert.Single(facts.Cells, cell => cell.Name == "outer"));

        Assert.Equal(2, inner.CapturingClosures.Count);
        Assert.True(facts.ShareLogicalCell(inner.CapturingClosures[0], inner.CapturingClosures[1]));
        Assert.True(inner.MayBePerIteration);
        Assert.True(inner.MayHaveMultipleInstances);
        Assert.False(outer.MayBePerIteration);
        Assert.False(outer.MayHaveMultipleInstances);
        Assert.True(outer.MayBeReassigned);
        Assert.All(inner.CapturingClosures, callback => Assert.Single(facts.GetCallbackSites(callback)));
    }

    /// <summary>
    /// A final write on the break path is not a declaration outside the loop.
    /// </summary>
    [Fact]
    public void NonRepeatingLastWriteStillBelongsToTheIteration()
    {
        var ir = ParseAndLowerIr("""
            while running do
                local x = nextItem()
                register(function() return x end)
                if stop then x = nil break end
            end
            """);

        var facts = new AnalysisContext(ir).Captures;
        var slot = facts.Get(Assert.Single(facts.Cells));

        Assert.Equal(2, slot.Writes.Count);
        Assert.True(slot.MayBePerIteration);
    }

    /// <summary>
    /// Several creation sites join; cycles in callback provenance do not duplicate sites.
    /// </summary>
    [Fact]
    public void MultipleLoadsAndRecursiveCellFlow()
    {
        var root = new Closure(0, false, null);
        var child = new Closure(0, false, null);
        var box = new Cell("cb", root);
        var emit = root.AssociatedBlock.InstructionEmitter;

        // The frontend only creates a closure once; subsequent loads come from IR cloning.
        var first = emit.LoadClosure(child, new("private"));
        var cb = new Variable("exposed");
        var clone = first.Clone(new() { [first.Destination] = cb }, [], root.AssociatedBlock);

        cb.Finalize(emit.Emit(Assert.IsType<LoadClosureInstruction>(clone)));
        emit.SetCell(box, cb);
        emit.Return([cb], false);

        var nested = child.AssociatedBlock.InstructionEmitter;
        var current = nested.LoadCell(box, new("current")).Destination;

        nested.SetCell(box, current);

        var call = nested.Call(current, [current], [], false, false);
        nested.Return([], false);

        var facts = new AnalysisContext(new(root.AssociatedBlock, root)).Captures;

        Assert.True(facts.MayEscape(child));
        Assert.Same(call, Assert.Single(facts.GetCallbackSites(child)));
        Assert.Same(child, Assert.Single(facts.Get(box).CapturingClosures));
        Assert.True(facts.MayEscape(new Closure(0, false, null)));
    }

    /// <summary>
    /// Separate activations can each capture their own argument, even without loops.
    /// </summary>
    [Fact]
    public void FactoryArgumentsAreNotOneGlobalSlot()
    {
        var ir = ParseAndLowerIr("return function(x) return function() return x end end");
        var context = new AnalysisContext(ir);
        var factory = Assert.Single(ir.RootClosure.NestedClosures);
        var facts = context.Captures;
        var capture = facts.Get(Assert.Single(facts.Cells));

        Assert.False(capture.MayBePerIteration);
        Assert.True(capture.MayHaveMultipleInstances);
        Assert.True(
            facts.IsCaptured(Assert.Single(
                context.GetDefUse(factory).Instructions.OfType<LoadArgumentInstruction>()).Destination));
    }

    /// <summary>
    /// Callback argument roles survive cell loads, copies and repeated arguments, but not a callee-only use.
    /// </summary>
    [Fact]
    public void CallbackThroughCellAndDirectInvocation()
    {
        var ir = ParseAndLowerIr("""
            local function cb() end
            local function invoke() cb() end
            local function forward() register(cb, cb) end
            invoke()
            return forward
            """);

        var context = new AnalysisContext(ir);
        var loads = context.GetDefUse(ir.RootClosure).Instructions.OfType<LoadClosureInstruction>().ToArray();
        var facts = context.Captures;
        var callback = loads[0];

        Assert.True(facts.IsCaptured(callback.Destination));
        Assert.Same(loads[2].Value, Assert.Single(facts.GetCallbackSites(callback.Value)).Parent.AssociatedClosure);
        Assert.Empty(facts.GetCallbackSites(loads[1].Value));
        Assert.Empty(facts.GetCallbackSites(loads[2].Value));
    }

    /// <summary>
    /// Live instructions, not names, stale upvalue sets or read lists, identify captures.
    /// </summary>
    [Fact]
    public void SameNameAndTombstoneDoNotIntroduceSharing()
    {
        var root = new Closure(0, false, null);
        var block = root.AssociatedBlock;
        var first = new Closure(0, false, null);
        var second = new Closure(0, false, null);
        var x = new Cell("x", root);
        var y = new Cell("x", root);
        var emit = block.InstructionEmitter;
        var initial = emit.LoadNil(new("initial")).Destination;

        emit.SetCell(x, initial);
        emit.SetCell(y, initial);

        var local = emit.LoadClosure(first, new("local")).Destination;
        var other = emit.LoadClosure(second, new("other")).Destination;

        emit.Return([other], false);
        first.AssociatedBlock.InstructionEmitter.LoadCell(x, new("read"));
        first.AssociatedBlock.InstructionEmitter.Return([], false);

        var body = second.AssociatedBlock;
        var dead = body.InstructionEmitter.LoadCell(x, new("dead"));

        second.Upvalues.Add(x);

        var read = new LoadCellInstruction(y, new("live"), body);
        body.Instructions.Add(read);
        body.InstructionEmitter.Return([], false);

        var instructions = body.Instructions;
        body.RemoveInstruction(dead);

        var context = new AnalysisContext(new(block, root));
        var snapshots = new CaptureAnalysis[8];

        Parallel.For(0, snapshots.Length, index => snapshots[index] = context.Captures);

        var facts = context.Captures;

        Assert.All(snapshots, snapshot => Assert.Same(facts, snapshot));
        Assert.False(facts.ShareLogicalCell(first, second));
        Assert.Same(read, Assert.Single(facts.Get(y).Reads));
        Assert.False(facts.MayEscape(first));
        Assert.False(facts.Get(x).MayEscape);
        Assert.False(facts.IsCaptured(local));
        Assert.True(facts.Get(y).MayEscape);
        Assert.Contains(dead, instructions);

        read.IsDead = true;
        context.Invalidate(second);

        Assert.Same(x, Assert.Single(context.Captures.Cells));
        Assert.Equal(2, facts.Cells.Count);
    }
}