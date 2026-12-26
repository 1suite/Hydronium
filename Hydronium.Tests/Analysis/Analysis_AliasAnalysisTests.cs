using Hydronium.Core;
using Hydronium.Core.Analysis;
using Hydronium.Core.Instructions;

namespace Hydronium.Tests.Analysis;

/// <summary>
/// Identity and raw storage overlap within a closure invocation.
/// </summary>
public class Analysis_AliasAnalysisTests : TestBase
{
    /// <summary>
    /// Escaping a reference does not change it; following a mutable edge may.
    /// </summary>
    [Fact]
    public void ReturnedTables_CopiesAndNestedLoads()
    {
        var ir = ParseAndLowerIr("""
            local inner = {}
            local outer = { item = inner }
            local copy = inner
            local result = f(outer)
            return inner, copy, outer, outer.item, result
            """);

        var context = new AnalysisContext(ir);
        var aliases = context.GetAliases(ir.RootClosure);
        var values = Assert.Single(
            context.GetDefUse(ir.RootClosure).Instructions.OfType<ReturnInstruction>()).Arguments;

        Assert.Equal(AliasResult.MustAlias, aliases.Compare(values[0], values[1]));
        Assert.Equal(AliasResult.NoAlias, aliases.Compare(values[1], values[2]));
        Assert.Equal(AliasResult.MayAlias, aliases.Compare(values[0], values[3]));
        Assert.Equal(AliasResult.MayAlias, aliases.Compare(values[0], values[4]));
        Assert.Equal(AliasResult.MayAlias, aliases.Compare(values[2], values[4]));
    }

    /// <summary>
    /// Arguments may be the same object, but predate fresh locals.
    /// </summary>
    [Fact]
    public void ArgumentsAndCapturedValues_AreNotFreshAllocations()
    {
        var ir = ParseAndLowerIr("""
            local x = {}
            return function(a, b)
                local saved = x
                x = b
                return a, b, saved, x, {}
            end
            """);

        var closure = Assert.Single(ir.RootClosure.NestedClosures);

        var context = new AnalysisContext(ir);
        var aliases = context.GetAliases(closure);
        var values = Assert.Single(
            context.GetDefUse(closure).Instructions.OfType<ReturnInstruction>()).Arguments;

        Assert.Equal(AliasResult.MayAlias, aliases.Compare(values[0], values[1]));
        Assert.Equal(AliasResult.MayAlias, aliases.Compare(values[2], values[3]));
        Assert.Equal(AliasResult.MayAlias, aliases.Compare(values[1], values[3]));
        Assert.Equal(AliasResult.NoAlias, aliases.Compare(values[0], values[4]));
    }

    /// <summary>
    /// Only disjoint sets of origins justify a negative conclusion at a join.
    /// </summary>
    [Fact]
    public void Phi_DistinguishesSameDifferentAndDisjointInputs()
    {
        var closure = new Closure(1, false, null);
        var entry = closure.AssociatedBlock;
        var left = new BasicBlock(closure, null);
        var right = new BasicBlock(closure, null);
        var merge = new BasicBlock(closure, null);
        var emit = entry.InstructionEmitter;
        var a = emit.NewTable(new("a"), 0).Destination;
        var b = emit.NewTable(new("b"), 0).Destination;
        var c = emit.NewTable(new("c"), 0).Destination;
        var test = emit.LoadArgument(0, new("test")).Destination;

        emit.JumpIf(test, left, right);
        entry.AddSuccessor(left);
        entry.AddSuccessor(right);

        var copy = right.InstructionEmitter.SetLocal(a, new("copy")).Destination;
        left.InstructionEmitter.Jump(merge);
        right.InstructionEmitter.Jump(merge);
        left.AddSuccessor(merge);
        right.AddSuccessor(merge);

        var same = merge.InstructionEmitter.Phi([new(a, left), new(copy, right)], new("same")).Destination;
        var choice = merge.InstructionEmitter.Phi([new(a, left), new(b, right)], new("choice")).Destination;
        var different = merge.InstructionEmitter.Phi(
            [new(a, left), new(test, right)],
            new("different")).Destination;
        var saved = merge.InstructionEmitter.SetLocal(choice, new("saved")).Destination;

        merge.InstructionEmitter.Return([same, choice, different, saved], false);

        var aliases = new AnalysisContext(new(entry, closure)).GetAliases(closure);

        Assert.Equal(AliasResult.MustAlias, aliases.Compare(a, same));
        Assert.Equal(AliasResult.MayAlias, aliases.Compare(a, choice));
        Assert.Equal(AliasResult.MayAlias, aliases.Compare(different, a));
        Assert.Equal(AliasResult.NoAlias, aliases.Compare(choice, c));
        Assert.Equal(AliasResult.MustAlias, aliases.Compare(choice, saved));
    }

    /// <summary>
    /// One site can stand for many allocations, including through backedges.
    /// </summary>
    [Fact]
    public void LoopCarriedObjects_AreNotIdenticalBySite()
    {
        var closure = new Closure(1, false, null);
        var entry = closure.AssociatedBlock;
        var loop = new BasicBlock(closure, null);
        var exit = new BasicBlock(closure, null);
        var first = entry.InstructionEmitter.NewTable(new("first"), 0).Destination;
        var test = entry.InstructionEmitter.LoadArgument(0, new("test")).Destination;

        entry.InstructionEmitter.Jump(loop);
        entry.AddSuccessor(loop);

        var emit = loop.InstructionEmitter;
        var old = emit.Phi([new(first, entry)], new("old"));
        var invariant = emit.Phi([new(first, entry)], new("invariant"));

        invariant.AddCandidate(invariant.Destination, loop);

        var current = emit.NewTable(new("current"), 0).Destination;
        old.AddCandidate(current, loop);

        var copy = emit.SetLocal(current, new("copy")).Destination;
        var other = emit.NewTable(new("other"), 0).Destination;
        var capture = loop.CreateCell("perIteration");

        emit.SetCell(capture, current);
        emit.JumpIf(test, loop, exit);
        loop.AddSuccessor(loop);
        loop.AddSuccessor(exit);
        exit.InstructionEmitter.Return([copy, old.Destination, invariant.Destination], false);

        var aliases = new AnalysisContext(new(entry, closure)).GetAliases(closure);

        Assert.Equal(AliasResult.MayAlias, aliases.Compare(current, copy));
        Assert.Equal(AliasResult.MayAlias, aliases.Compare(old.Destination, current));
        Assert.Equal(AliasResult.NoAlias, aliases.Compare(old.Destination, other));
        Assert.Equal(AliasResult.MustAlias, aliases.Compare(first, invariant.Destination));

        var slot = MemoryLocation.Captured(capture);

        Assert.Equal(AliasResult.MayAlias, aliases.Compare(slot, slot));

        var field = MemoryLocation.Table(current, test);

        Assert.Equal(AliasResult.MayAlias, aliases.Compare(field, field));
    }

    /// <summary>
    /// A trusted direct table.create has a fresh first result; a global lookup does not.
    /// </summary>
    [Fact]
    public void BuiltinFreshness_RequiresTrustedFastCall()
    {
        var closure = new Closure(0, false, null);
        var block = closure.AssociatedBlock;
        var emit = block.InstructionEmitter;
        var fresh = emit.NewTable(new("fresh"), 0).Destination;
        var n = emit.LoadNumber(1, new("n")).Destination;
        var result = new Variable("result");

        emit.Emit(new FastCallInstruction(BuiltIn.TableCreate, [n], [result], false, false, block));

        var global = emit.GetGlobal("table.create", new("global")).Destination;
        var called = new Variable("called");

        emit.Call(global, [n], [called], false, false);
        emit.Return([result, called, fresh], false);

        var ir = new LuauIR(block, closure);
        var trusted = new AnalysisContext(ir, null, true).GetAliases(closure);

        Assert.Equal(AliasResult.MayAlias, new AnalysisContext(ir).GetAliases(closure).Compare(fresh, result));
        Assert.Equal(AliasResult.NoAlias, trusted.Compare(fresh, result));
        Assert.Equal(AliasResult.MayAlias, trusted.Compare(fresh, called));
    }

    /// <summary>
    /// Raw fields depend on the object and the key, not the value stored there.
    /// </summary>
    [Fact]
    public void TableFields_UseRawConstantAndDynamicKeys()
    {
        var closure = new Closure(2, false, null);
        var block = closure.AssociatedBlock;
        var emit = block.InstructionEmitter;
        var t = emit.NewTable(new("t"), 0).Destination;
        var u = emit.NewTable(new("u"), 0).Destination;
        var a = emit.LoadString("x", new("a")).Destination;
        var b = emit.LoadString("x", new("b")).Destination;
        var c = emit.LoadString("X", new("c")).Destination;
        var x = emit.LoadArgument(0, new("x")).Destination;
        var y = emit.LoadArgument(1, new("y")).Destination;
        var positive = emit.LoadNumber(0, new("zero")).Destination;
        var negative = emit.LoadNumber(-0.0, new("negative")).Destination;
        var nan = emit.LoadNumber(double.NaN, new("nan")).Destination;
        var integer = emit.LoadInteger(0, new("integer")).Destination;
        var big = emit.LoadInteger(long.MaxValue, new("big")).Destination;
        var smaller = emit.LoadInteger(long.MaxValue - 1, new("smaller")).Destination;

        emit.Return([], false);

        var aliases = new AnalysisContext(new(block, closure)).GetAliases(closure);

        MemoryLocation Field(Variable key)
        {
            return MemoryLocation.Table(t, key);
        }

        Assert.Equal(AliasResult.MustAlias, aliases.Compare(Field(a), Field(b)));
        Assert.Equal(AliasResult.NoAlias, aliases.Compare(Field(a), Field(c)));
        Assert.Equal(AliasResult.NoAlias, aliases.Compare(Field(a), MemoryLocation.Table(u, x)));
        Assert.Equal(AliasResult.MayAlias, aliases.Compare(Field(a), Field(x)));
        Assert.Equal(AliasResult.MayAlias, aliases.Compare(Field(x), Field(y)));
        Assert.Equal(AliasResult.MustAlias, aliases.Compare(Field(x), Field(x)));
        Assert.Equal(AliasResult.MustAlias, aliases.Compare(Field(positive), Field(negative)));
        Assert.Equal(AliasResult.MayAlias, aliases.Compare(Field(nan), Field(nan)));
        Assert.Equal(AliasResult.MayAlias, aliases.Compare(Field(positive), Field(integer)));
        Assert.Equal(AliasResult.NoAlias, aliases.Compare(Field(big), Field(smaller)));
    }

    /// <summary>
    /// Ranges are half open; partial overlap cannot substitute for equality.
    /// </summary>
    [Fact]
    public void BufferRanges_RespectExtentAndRejectInvalidProofs()
    {
        var closure = new Closure(2, false, null);
        var block = closure.AssociatedBlock;
        var x = block.InstructionEmitter.LoadArgument(0, new("x")).Destination;
        var y = block.InstructionEmitter.LoadArgument(1, new("y")).Destination;
        var aliases = new AnalysisContext(new(block, closure)).GetAliases(closure);

        MemoryLocation Slice(long offset, int length)
        {
            return MemoryLocation.Buffer(x, offset, length);
        }

        var slice = Slice(4, 4);

        Assert.Equal(AliasResult.MustAlias, aliases.Compare(slice, Slice(4, 4)));
        Assert.Equal(AliasResult.NoAlias, aliases.Compare(slice, Slice(8, 1)));
        Assert.Equal(AliasResult.NoAlias, aliases.Compare(Slice(0, 4), slice));
        Assert.Equal(AliasResult.MayAlias, aliases.Compare(slice, Slice(7, 4)));
        Assert.Equal(AliasResult.MayAlias, aliases.Compare(slice, Slice(4, 2)));
        Assert.Equal(AliasResult.MayAlias, aliases.Compare(slice, MemoryLocation.Buffer(y, 4, 4)));
        Assert.Equal(AliasResult.NoAlias, aliases.Compare(slice, MemoryLocation.Buffer(y, 9, 4)));
        Assert.Equal(AliasResult.MayAlias, aliases.Compare(slice, Slice(long.MaxValue, 1)));
        Assert.Equal(AliasResult.MayAlias, aliases.Compare(slice, Slice(-1, 2)));
        Assert.Equal(AliasResult.MayAlias, aliases.Compare(slice, Slice(0, 0)));
        Assert.Equal(AliasResult.MayAlias, aliases.Compare(slice, Slice(0, -1)));
    }

    /// <summary>
    /// Location identity is independent of the current content of a slot.
    /// </summary>
    [Fact]
    public void Slots_RespectCellIdentityAndPossibleEnvironmentAccess()
    {
        var ir = ParseAndLowerIr("return getfenv(), 'x'");
        var context = new AnalysisContext(ir);
        var args = Assert.Single(
            context.GetDefUse(ir.RootClosure).Instructions.OfType<ReturnInstruction>()).Arguments;
        var aliases = context.GetAliases(ir.RootClosure);
        var global = MemoryLocation.Global("x");
        var cell = new Cell("x", ir.RootClosure);
        var slot = MemoryLocation.Captured(cell);

        Assert.Equal(AliasResult.MustAlias, aliases.Compare(slot, MemoryLocation.Captured(cell)));
        Assert.Equal(AliasResult.NoAlias, aliases.Compare(slot, MemoryLocation.Captured(new("x", ir.RootClosure))));
        Assert.Equal(AliasResult.NoAlias, aliases.Compare(slot, global));
        Assert.Equal(AliasResult.MustAlias, aliases.Compare(global, MemoryLocation.Global("x")));
        Assert.Equal(AliasResult.NoAlias, aliases.Compare(global, MemoryLocation.Global("X")));
        Assert.Equal(AliasResult.MayAlias, aliases.Compare(global, MemoryLocation.Table(args[0], args[1])));
        Assert.Equal(AliasResult.MayAlias, aliases.Compare(MemoryLocation.Unknown, slot));
        Assert.Equal(AliasResult.MayAlias, aliases.Compare(MemoryLocation.Unknown, MemoryLocation.Unknown));
    }

    /// <summary>
    /// No concrete source reaches an unseeded phi or an unbound value.
    /// </summary>
    [Fact]
    public void MissingSources_AreNotStableIdentities()
    {
        var closure = new Closure(0, false, null);
        var entry = closure.AssociatedBlock;
        var emit = entry.InstructionEmitter;
        var value = emit.Phi([], new("empty")).Destination;
        var copy = emit.SetLocal(value, new("copy")).Destination;
        var local = emit.NewTable(new("local"), 0).Destination;
        var aliases = new AnalysisContext(new(entry, closure)).GetAliases(closure);

        Assert.Equal(AliasResult.MayAlias, aliases.Compare(value, copy));
        Assert.Equal(AliasResult.MayAlias, aliases.Compare(local, new Variable("local")));
    }
}