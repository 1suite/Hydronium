using Hydronium.Core;
using Hydronium.Core.Analysis;
using Hydronium.Core.Instructions;

namespace Hydronium.Tests.Analysis;

/// <summary>
/// Checks conservative may-effects on lowered source and hand-built IR.
/// </summary>
public class Analysis_SideEffectAnalysisTests : TestBase
{
    /// <summary>
    /// Trust does not extend to an ordinary call, even one spelled like a builtin.
    /// </summary>
    [Fact]
    public void GlobalsTablesAndCallsCanExecuteArbitraryCode()
    {
        var ir = ParseAndLowerIr("""
            local x = math.abs(1)
            result = x
            obj.key = x
            obj:run()
            for k in iter do end
            """);

        var analysis = new AnalysisContext(ir, null, true).GetEffects(ir.RootClosure);
        var instructions = ir.RootClosure.GetAllInstructions().ToArray();

        Check<GetGlobalInstruction>(Effects.ReadGlobal);
        Check<SetGlobalInstruction>(Effects.WriteGlobal);
        Check<GetTableInstruction>(Effects.ReadMemory);
        Check<SetTableInstruction>(Effects.WriteMemory);
        Check<NameCallInstruction>(Effects.Call);
        Check<CallInstruction>(Effects.Call);
        Check<GenericForLoopInstruction>(Effects.Call);

        void Check<T>(Effects required) where T : Instruction
        {
            var matches = instructions.OfType<T>().ToArray();

            Assert.NotEmpty(matches);
            Assert.All(matches, instruction => Includes(analysis.Get(instruction), required | Effects.Metamethod
                | Effects.InvokeUserCode | Effects.Throw | Effects.Yield | Effects.UnknownExternal | Effects.WriteCell
                | Effects.WriteBuffer | Effects.Nondeterministic | Effects.ObserveRuntime));
        }
    }

    /// <summary>
    /// Operator dispatch is a property of operand types, not the result tag.
    /// </summary>
    [Fact]
    public void PrimitiveOperatorsAndPossibleMetamethods()
    {
        var ir = ParseAndLowerIr("""
            local x = external
            return 1 + 2, 'a' < 'b', x == nil, x + 1, x == {}, 'a' .. 2, not x, #'abc', #x, -x
            """);

        var analysis = new AnalysisContext(ir).GetEffects(ir.RootClosure);
        var binary = ir.RootClosure.GetAllInstructions().OfType<BinaryInstruction>().Select(analysis.Get).ToArray();
        var unary = ir.RootClosure.GetAllInstructions().OfType<UnaryInstruction>().Select(analysis.Get).ToArray();

        Assert.Equal(6, binary.Length);
        Assert.Equal([Effects.None, Effects.None, Effects.None], binary[..3]);

        Includes(binary[3], Effects.Metamethod | Effects.Throw | Effects.InvokeUserCode);
        Includes(binary[4], Effects.Metamethod | Effects.InvokeUserCode);
        Includes(binary[5], Effects.Allocate);

        Assert.False(binary[5].HasFlag(Effects.Metamethod));
        Assert.Equal([Effects.None, Effects.None, Effects.All, Effects.All], unary);
    }

    /// <summary>
    /// Use-site guards refine operators only on the edge where they hold.
    /// </summary>
    [Fact]
    public void TrustedTypeGuardNarrowsOnlyItsSuccessor()
    {
        var closure = new Closure(1, false, null);
        var entry = closure.AssociatedBlock;
        var yes = new BasicBlock(closure, null);
        var no = new BasicBlock(closure, null);
        var emit = entry.InstructionEmitter;
        var x = emit.LoadArgument(0, new("x")).Destination;
        var tag = new Variable("tag");

        emit.Emit(new FastCallInstruction(BuiltIn.Type, [x], [tag], false, false, entry));

        var number = emit.LoadString("number", new("number")).Destination;
        var test = emit.Binary(tag, number, Operator.EqualEqual, new("test"));

        entry.AddSuccessor(yes);
        entry.AddSuccessor(no);
        emit.JumpIf(test.Destination, yes, no);

        var guarded = yes.InstructionEmitter.Unary(x, Operator.Minus, new("numeric"));
        yes.InstructionEmitter.Return([guarded.Destination], false);

        var other = no.InstructionEmitter.Unary(x, Operator.Minus, new("other"));
        no.InstructionEmitter.Return([other.Destination], false);

        var ir = new LuauIR(entry, closure);
        var trusted = new AnalysisContext(ir, null, true).GetEffects(closure);

        Assert.Equal(Effects.None, trusted.Get(guarded));
        Assert.Equal(Effects.All, trusted.Get(other));
        Assert.Equal(Effects.All, new AnalysisContext(ir).GetEffects(closure).Get(guarded));
    }

    /// <summary>
    /// The integer library tag does not prove a primitive double operation.
    /// </summary>
    [Fact]
    public void IntegersDoNotProveSafeDoubleArithmetic()
    {
        var closure = new Closure(0, false, null);
        var block = closure.AssociatedBlock;
        var emit = block.InstructionEmitter;
        var i = emit.LoadInteger(1, new("i")).Destination;
        var add = emit.Binary(i, i, Operator.Plus, new("result"));
        var abs = emit.Emit(new FastCallInstruction(BuiltIn.MathAbs, [i], [], false, false, block));

        emit.Return([], false);

        var analysis = new AnalysisContext(new LuauIR(block, closure), null, true).GetEffects(closure);
        Includes(analysis.Get(add), Effects.Throw);
        Includes(analysis.Get(abs), Effects.Throw);
    }

    /// <summary>
    /// Summaries union live instructions without compacting tombstones.
    /// </summary>
    [Fact]
    public void BlockAndClosureSnapshotsAreLocalAndReadOnly()
    {
        var closure = new Closure(0, false, null);
        var entry = closure.AssociatedBlock;
        var exit = new BasicBlock(closure, null);
        var cell = entry.CreateCell("captured");
        var emit = entry.InstructionEmitter;
        var table = emit.NewTable(new("table"), 0);
        var store = emit.SetCell(cell, table.Destination);
        var dead = emit.SetGlobal(table.Destination, "out");

        emit.Jump(exit);
        entry.AddSuccessor(exit);

        var load = exit.InstructionEmitter.LoadCell(cell, new("read"));
        exit.InstructionEmitter.Return([load.Destination], false);

        var originalList = entry.Instructions;
        entry.RemoveInstruction(dead);

        var context = new AnalysisContext(new LuauIR(entry, closure));
        var analysis = context.GetEffects(closure);

        Assert.Contains(dead, originalList);
        Assert.Equal(Effects.Allocate, analysis.Get(table));
        Assert.Equal(Effects.WriteMemory | Effects.WriteCell, analysis.Get(store));
        Assert.Equal(Effects.ReadMemory | Effects.ReadCell, analysis.Get(load));
        Assert.Equal(analysis.Get(table) | analysis.Get(store), analysis.Get(entry));
        Assert.Equal(analysis.Get(load), analysis.Get(exit));
        Assert.Equal(analysis.Get(entry) | analysis.Get(exit), analysis.Total);
        Assert.Same(analysis, context.GetEffects(closure));
        Assert.Equal(Effects.All, analysis.Get(new BasicBlock(closure, null, false)));
        Assert.Equal(Effects.All, analysis.Get(new LoadNilInstruction(new("other"), entry)));
    }

    /// <summary>
    /// Constructing a closure does not perform its body effects.
    /// </summary>
    [Fact]
    public void NestedCodeIsNotExecutedAtAllocation()
    {
        var ir = ParseAndLowerIr("return function() return external() end");
        var context = new AnalysisContext(ir);

        Assert.Equal(Effects.Allocate, context.GetEffects(ir.RootClosure).Total);
        Assert.Equal(Effects.All, context.GetEffects(Assert.Single(ir.RootClosure.NestedClosures)).Total);
    }

    /// <summary>
    /// Only a guaranteed direct binding can bypass the external-call fallback.
    /// </summary>
    [Theory]
    [InlineData(BuiltIn.RawGet, Effects.ReadMemory | Effects.Throw)]
    [InlineData(BuiltIn.RawSet, Effects.ReadMemory | Effects.WriteMemory | Effects.Throw)]
    [InlineData(BuiltIn.TableClear, Effects.ReadMemory | Effects.WriteMemory | Effects.Throw)]
    [InlineData(BuiltIn.RawLen, Effects.ReadMemory | Effects.Throw)]
    [InlineData(BuiltIn.RawEqual, Effects.None)]
    [InlineData(BuiltIn.BufferReadInt8, Effects.ReadMemory | Effects.ReadBuffer | Effects.Throw)]
    [InlineData(BuiltIn.BufferReadDouble, Effects.ReadMemory | Effects.ReadBuffer | Effects.Throw)]
    [InlineData(BuiltIn.BufferWriteUInt16, Effects.WriteMemory | Effects.WriteBuffer | Effects.Throw)]
    [InlineData(BuiltIn.BufferReadVectorF32X2, Effects.ReadMemory | Effects.ReadBuffer | Effects.Throw)]
    [InlineData(BuiltIn.BufferWriteVectorF32X4, Effects.WriteMemory | Effects.WriteBuffer | Effects.Throw)]
    [InlineData(BuiltIn.MathAbs, Effects.Throw)]
    [InlineData(BuiltIn.Type, Effects.None)]
    [InlineData(BuiltIn.ToString, Effects.All)]
    [InlineData(BuiltIn.TableCreate, Effects.Allocate | Effects.Throw)]
    [InlineData(BuiltIn.Count, Effects.All)]
    [InlineData((BuiltIn)(-1), Effects.All)]
    public void TrustIsOptIn(BuiltIn builtin, Effects additional)
    {
        var closure = new Closure(1, false, null);
        var block = closure.AssociatedBlock;
        var ir = new LuauIR(block, closure);
        var x = block.InstructionEmitter.LoadArgument(0, new("x")).Destination;
        var call = block.InstructionEmitter.Emit(
            new FastCallInstruction(builtin, [x, x, x], [], false, false, block));

        block.InstructionEmitter.Return([], false);

        Assert.Equal(Effects.All, new AnalysisContext(ir).GetEffects(closure).Get(call));
        Assert.Equal(Effects.Call | additional, new AnalysisContext(ir, null, true).GetEffects(closure).Get(call));
    }

    /// <summary>
    /// Even trusted builtins must satisfy arity, argument and value restrictions.
    /// </summary>
    [Fact]
    public void TrustedPrimitivesStillCheckArguments()
    {
        var closure = new Closure(1, true, null);
        var block = closure.AssociatedBlock;
        var emit = block.InstructionEmitter;
        var n = emit.LoadNumber(3, new("n")).Destination;
        var s = emit.LoadString("abc", new("s")).Destination;
        var t = emit.NewTable(new("t"), 0).Destination;
        var x = emit.LoadArgument(0, new("x")).Destination;
        var abs = Fast(BuiltIn.MathAbs, [n]);
        var truthy = Fast(BuiltIn.Assert, [n]);
        var uncertain = Fast(BuiltIn.Assert, [x, n]);
        var missing = Fast(BuiltIn.Type, []);
        var shortCall = Fast(BuiltIn.RawEqual, [n]);
        var badBounds = Fast(BuiltIn.Bit32Extract, [n, n, x]);
        var bits = Fast(BuiltIn.Bit32Band, [n, n]);
        var clamp = Fast(BuiltIn.MathClamp, [n, n, n]);
        var length = Fast(BuiltIn.StringLen, [s]);
        var coercedLength = Fast(BuiltIn.StringLen, [n]);
        var rawLength = Fast(BuiltIn.RawLen, [s]);
        var rawTable = Fast(BuiltIn.RawGet, [t, s]);
        var stringify = Fast(BuiltIn.ToString, [n]);
        var inspect = Fast(BuiltIn.Typeof, [x]);
        var spread = Fast(BuiltIn.MathMax, [n], true);

        emit.Return([], false);

        var analysis = new AnalysisContext(new LuauIR(block, closure), null, true).GetEffects(closure);

        Assert.Equal(Effects.Call, analysis.Get(abs));
        Assert.Equal(Effects.Call, analysis.Get(truthy));

        Includes(analysis.Get(uncertain), Effects.Throw | Effects.Allocate);

        Assert.Equal(Effects.Call, analysis.Get(bits));
        Assert.Equal(Effects.Call, analysis.Get(length));

        Includes(analysis.Get(coercedLength), Effects.Allocate);

        Assert.Equal(Effects.Call, analysis.Get(rawLength));
        Assert.Equal(Effects.Call | Effects.ReadMemory, analysis.Get(rawTable));
        Assert.Equal(Effects.Call | Effects.Allocate, analysis.Get(stringify));

        Includes(analysis.Get(inspect), Effects.ObserveRuntime);

        foreach (var call in new[] { missing, shortCall, badBounds, clamp, spread })
        {
            Assert.Equal(Effects.Call | Effects.Throw, analysis.Get(call));
        }

        FastCallInstruction Fast(BuiltIn builtin, List<Variable> args, bool variadic = false)
        {
            return emit.Emit(new FastCallInstruction(builtin, args, [], variadic, false, block));
        }
    }

    private static void Includes(Effects actual, Effects required)
    {
        Assert.Equal(required, actual & required);
    }
}