using Hydronium.Core;
using Hydronium.Core.Analysis;
using Hydronium.Core.Instructions;

namespace Hydronium.Tests.Analysis;

/// <summary>
/// Raw table contents at specific SSA program points.
/// </summary>
public class Analysis_TableShapeAnalysisTests : TestBase
{
    /// <summary>
    /// Density depends on the full key set, not the last key, insertion order or a size hint.
    /// </summary>
    [Fact]
    public void HolesOverwritesAndDeletionChangeDensity()
    {
        var ir = ParseAndLowerIr("local t = { [2] = 4, 3 } t[2] = 5 t[1] = nil return t");
        var context = new AnalysisContext(ir);
        var shapes = context.GetTableShapes(ir.RootClosure);
        var code = context.GetDefUse(ir.RootClosure).Instructions;
        var allocation = Assert.Single(code.OfType<NewTableInstruction>());
        var t = allocation.Destination;
        var stores = code.OfType<SetTableInstruction>().ToArray();

        Assert.Equal(TableShapeKind.Unknown, shapes.Before(t, allocation).Kind);
        Assert.Equal(TableShapeKind.Empty, shapes.Before(t, stores[0]).Kind);
        Assert.Equal(TableShapeKind.SparseArray, shapes.Before(t, stores[1]).Kind);

        var dense = shapes.After(t, stores[2]);

        Assert.Equal(TableShapeKind.DenseArray, dense.Kind);
        Assert.Equal([1d, 2d], dense.NumberFields.Keys);
        Assert.Equal(stores[2].Value, dense.NumberFields[2].Value);
        Assert.Equal(MemoryInitialization.Absent, dense.Initialization(3));

        var deleted = shapes.After(t, stores[3]);

        Assert.Equal(TableShapeKind.SparseArray, deleted.Kind);
        Assert.Equal(MemoryInitialization.Absent, deleted.NumberFields[1].Initialization);
        Assert.Equal(MemoryInitialization.Present, dense.Initialization(1));
    }

    /// <summary>
    /// Direct copies share writes; following cycles is unnecessary to find reference fields.
    /// </summary>
    [Fact]
    public void CyclicRecordsAndMixedKeysViaAliases()
    {
        var ir = ParseAndLowerIr(
            "local t, u = {}, {} local a = t a.next = u u.next = t a.self = a t[1] = 0 return t, a, u");
        var context = new AnalysisContext(ir);
        var shapes = context.GetTableShapes(ir.RootClosure);
        var code = context.GetDefUse(ir.RootClosure).Instructions;
        var ret = Assert.Single(code.OfType<ReturnInstruction>());
        var mixed = code.OfType<SetTableInstruction>().Last();

        // Lowering creates the return temporary only after the final store.
        Assert.Equal(TableShapeKind.Unknown, shapes.Before(ret.Arguments[0], mixed).Kind);

        var record = shapes.Before(mixed.Table, mixed);

        Assert.Equal(TableShapeKind.FixedRecord, record.Kind);
        Assert.False(record.HasMetatable);
        Assert.Equal(["next", "self"], record.StringFields.Keys);
        Assert.All(record.StringFields.Values, field => Assert.True(field.MayContainReference));

        var alias = shapes.Before(ret.Arguments[1], ret);

        Assert.Equal(TableShapeKind.Mixed, alias.Kind);
        Assert.False(alias.NumberFields[1].MayContainReference);
        Assert.Equal(TableShapeKind.FixedRecord, shapes.Before(ret.Arguments[2], ret).Kind);
    }

    /// <summary>
    /// Unknown values may delete a field. Dynamic writes can replace even previously known keys.
    /// </summary>
    [Fact]
    public void UnknownValuesAndDynamicKeysPreserveUncertainty()
    {
        var closure = new Closure(1, false, null);
        var block = closure.AssociatedBlock;
        var emit = block.InstructionEmitter;
        var arg = emit.LoadArgument(0, new("arg")).Destination;
        var t = emit.NewTable(new("t"), 50).Destination;
        var x = emit.LoadString("x", new("key")).Destination;
        var n = emit.LoadNumber(4, new("n")).Destination;
        var maybe = emit.SetTable(t, x, arg);
        var definite = emit.SetTable(t, x, n);
        var dynamicWrite = emit.SetTable(t, arg, t);
        var restore = emit.SetTable(t, x, n);
        var shapes = new AnalysisContext(new(block, closure)).GetTableShapes(closure);
        var uncertain = shapes.After(t, maybe);

        Assert.Equal(TableShapeKind.Unknown, uncertain.Kind);
        Assert.Equal(MemoryInitialization.Unknown, uncertain.Initialization("x"));
        Assert.True(uncertain.StringFields["x"].MayContainReference);
        Assert.Equal(MemoryInitialization.Absent, uncertain.Initialization("y"));
        Assert.Equal(TableShapeKind.FixedRecord, shapes.After(t, definite).Kind);
        Assert.Equal(MemoryInitialization.Unknown, shapes.After(t, dynamicWrite).Initialization("x"));

        var open = shapes.After(t, restore);

        Assert.Equal(TableShapeKind.DynamicDictionary, open.Kind);
        Assert.Equal(MemoryInitialization.Present, open.Initialization("x"));
        Assert.Equal(MemoryInitialization.Unknown, open.Initialization("y"));
        Assert.False(open.StringFields["x"].MayContainReference);
    }

    /// <summary>
    /// Callbacks can reach published cycles even without a direct table argument.
    /// </summary>
    [Fact]
    public void CallAndIndirectStoresInvalidateReachableTables()
    {
        var ir = ParseAndLowerIr(
            "return function(f) local t = {} t.self = t local alias = t.self alias.x = 1 local a = { t } f() return t,a end");
        var closure = Assert.Single(ir.RootClosure.NestedClosures);

        var context = new AnalysisContext(ir);
        var shapes = context.GetTableShapes(closure);
        var code = context.GetDefUse(closure).Instructions;
        var tables = code.OfType<NewTableInstruction>().Select(i => i.Destination).ToArray();
        var indirect = code.OfType<SetTableInstruction>().ElementAt(1);
        var call = Assert.Single(code.OfType<CallInstruction>());

        Assert.Equal(TableShapeKind.FixedRecord, shapes.Before(tables[0], indirect).Kind);
        Assert.Equal(TableShapeKind.Unknown, shapes.After(tables[0], indirect).Kind);
        Assert.Equal(TableShapeKind.DenseArray, shapes.Before(tables[1], call).Kind);
        Assert.Equal(MemoryInitialization.Unknown, shapes.After(tables[1], call).Initialization(1));
        Assert.Null(shapes.After(tables[1], call).HasMetatable);
    }

    /// <summary>
    /// Trusted raw writes return an alias, but a metatable may introduce weak values or callbacks.
    /// </summary>
    [Fact]
    public void BuiltinBindingsMustBeTrustedAndMetatablesInvalidateRawProofs()
    {
        var closure = new Closure(0, false, null);
        var block = closure.AssociatedBlock;
        var emit = block.InstructionEmitter;
        var t = emit.NewTable(new("t"), 0).Destination;
        var meta = emit.NewTable(new("mt"), 0).Destination;
        var key = emit.LoadString("x", new("key")).Destination;
        var alias = new Variable("alias");
        var store = emit.Emit(
            new FastCallInstruction(BuiltIn.RawSet, [t, key, t], [alias], false, false, block));
        var install = emit.Emit(
            new FastCallInstruction(BuiltIn.SetMetatable, [alias, meta], [], false, false, block));
        var read = emit.GetTable(t, key, new("result"));
        var ir = new LuauIR(block, closure);
        var trusted = new AnalysisContext(ir, null, true).GetTableShapes(closure);

        Assert.Equal(MemoryInitialization.Present, trusted.After(t, store).Initialization("x"));
        Assert.Equal(TableShapeKind.FixedRecord, trusted.Before(alias, install).Kind);

        var changed = trusted.Before(t, read);

        Assert.True(changed.HasMetatable);
        Assert.Equal(MemoryInitialization.Unknown, changed.Initialization("x"));
        Assert.Equal(TableShapeKind.Unknown, changed.Kind);
        Assert.Null(trusted.After(meta, read).HasMetatable);

        var untrusted = new AnalysisContext(ir).GetTableShapes(closure);

        Assert.Equal(TableShapeKind.Unknown, untrusted.After(t, store).Kind);
        Assert.Null(untrusted.After(t, install).HasMetatable);
    }

    /// <summary>
    /// Unsupported numeric tags must not be rounded into known number keys.
    /// </summary>
    [Fact]
    public void IntegerTagsAndAppendsCannotCertifyDensity()
    {
        var closure = new Closure(0, true, null);
        var block = closure.AssociatedBlock;
        var emit = block.InstructionEmitter;
        var t = emit.NewTable(new("t"), 0).Destination;
        var key = emit.LoadNumber(1, new("one")).Destination;
        var other = emit.LoadInteger(1, new("integer")).Destination;
        var nil = emit.LoadNil(new("nil")).Destination;

        emit.SetTable(t, key, t);

        var erase = emit.SetTable(t, other, nil);
        var u = emit.NewTable(new("u"), 0).Destination;

        emit.SetTable(u, key, t);

        var append = emit.AppendListVariadic(u);
        var shapes = new AnalysisContext(new(block, closure)).GetTableShapes(closure);

        Assert.Equal(MemoryInitialization.Unknown, shapes.After(t, erase).Initialization(1));
        Assert.Equal(TableShapeKind.Unknown, shapes.After(u, append).Kind);
    }

    /// <summary>
    /// A block boundary drops local proofs; a tombstone must not be compacted by a query.
    /// </summary>
    [Fact]
    public void BlockBoundariesAndDeadInstructionsAreNotProofs()
    {
        var closure = new Closure(0, false, null);
        var block = closure.AssociatedBlock;
        var next = new BasicBlock(closure, null);
        var emit = block.InstructionEmitter;
        var t = emit.NewTable(new("t"), 1).Destination;
        var key = emit.LoadNumber(1, new("k")).Destination;
        var dead = emit.SetTable(t, key, t);
        var jump = emit.Jump(next);

        block.AddSuccessor(next);

        var ret = next.InstructionEmitter.Return([t], false);
        var original = block.Instructions;

        block.RemoveInstruction(dead);

        var shapes = new AnalysisContext(new(block, closure)).GetTableShapes(closure);

        Assert.Equal(TableShapeKind.Empty, shapes.Before(t, jump).Kind);
        Assert.Equal(TableShapeKind.Unknown, shapes.Before(t, ret).Kind);
        Assert.Equal(TableShapeKind.Unknown, shapes.After(t, dead).Kind);
        Assert.Contains(dead, original);
    }
}