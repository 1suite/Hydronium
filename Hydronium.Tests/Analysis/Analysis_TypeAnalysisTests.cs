using Hydronium.Core;
using Hydronium.Core.Analysis;
using Hydronium.Core.Instructions;

using T = Hydronium.Core.Analysis.RuntimeTypes;

namespace Hydronium.Tests.Analysis;

/// <summary>
/// Runtime types observed on lowered and synthetic SSA graphs.
/// </summary>
public class Analysis_TypeAnalysisTests : TestBase
{
    /// <summary>
    /// Constants and copies keep their runtime tags, independent of names and annotations.
    /// </summary>
    [Fact]
    public void LiteralAndAllocationTypes()
    {
        var ir = ParseAndLowerIr("local x: string = 42 return nil, false, x, 'str', {}, function() end, 5i, -5i");

        Assert.Equal([T.Nil, T.Boolean, T.Number, T.String, T.Table, T.Function, T.Integer, T.Unknown], Returns(ir));
    }

    /// <summary>
    /// Operators with unknown dispatch cannot promise numeric or string results.
    /// </summary>
    [Fact]
    public void PrimitiveOperatorsAndPossibleMetamethods()
    {
        var ir = ParseAndLowerIr("""
            local t = {}
            return 2 + 3, 10 // 2, -2, #'abc', 'a' .. 2, t + 3, 3 * t, -t, #t, t .. 'b',
                t < x, x == y, x ~= y, not x
            """);

        Assert.Equal([T.Number, T.Number, T.Number, T.Number, T.String, T.Unknown, T.Unknown,
            T.Unknown, T.Unknown, T.Unknown, T.Boolean, T.Boolean, T.Boolean, T.Boolean], Returns(ir));
    }

    /// <summary>
    /// Arguments, unknown calls and dynamic memory reads remain open.
    /// </summary>
    [Fact]
    public void NoAnnotationOrGlobalAssumptions()
    {
        var ir = ParseAndLowerIr("""
            return function(x: number, ...)
                local a, b = ...
                local c, d = f()
                local n = math.abs(x)
                return x, x + 1, a, b, c, d, n, foo, foo.field
            end
            """);

        var closure = Assert.Single(ir.RootClosure.NestedClosures);
        var results = Returns(ir, closure, true);

        Assert.Equal(9, results.Length);
        Assert.All(results, static result => Assert.Equal(T.Unknown, result));
    }

    /// <summary>
    /// Phi joins must widen and revisit their consumers as backedges become available.
    /// </summary>
    [Fact]
    public void LoopFixedPoint()
    {
        var ir = ParseAndLowerIr("""
            local n, x, y = 0, 'start', 1
            while cond do
                n += 1
                x, y = y, {}
            end
            return n, x, y, x + 2
            """);

        Assert.Equal([T.Number, T.String | T.Number | T.Table, T.Number | T.Table, T.Unknown], Returns(ir));
    }

    /// <summary>
    /// Short-circuit phi inputs are evaluated on the incoming edge, not at the merge.
    /// </summary>
    [Fact]
    public void ShortCircuitBranches()
    {
        var ir = ParseAndLowerIr("local x = f() return x and 1, x or 'default', x");

        Assert.Equal([T.Nil | T.Boolean | T.Number, T.Unknown & ~T.Nil, T.Unknown], Returns(ir));
    }

    /// <summary>
    /// A nil check on an SSA copy narrows only values on the corresponding branch.
    /// </summary>
    [Fact]
    public void NilGuardDoesNotLeakAcrossJoin()
    {
        var ir = ParseAndLowerIr("local x = f() local y = if nil ~= x then x else 1 return x, y");

        Assert.Equal([T.Unknown, T.Unknown & ~T.Nil], Returns(ir));
    }

    /// <summary>
    /// A guard on a copy also applies to an earlier alias, but not another global load.
    /// </summary>
    [Fact]
    public void GuardedAliasesAndFreshReads()
    {
        var ir = ParseAndLowerIr("""
            local x = foo
            local old = x
            local y = if not x then old else false
            local z = if not foo then foo else false
            return x, y, z
            """);

        Assert.Equal([T.Unknown, T.Nil | T.Boolean, T.Unknown], Returns(ir));
    }

    /// <summary>
    /// The result of a trusted conversion on a primitive is known even without folding.
    /// </summary>
    [Fact]
    public void TrustedPrimitiveConversionAndAssert()
    {
        var closure = new Closure(1, false, null);
        var block = closure.AssociatedBlock;
        var emit = block.InstructionEmitter;
        var value = emit.LoadArgument(0, new("arg")).Destination;
        var number = emit.LoadNumber(3, new("n")).Destination;
        var text = new Variable("str");
        var identity = new Variable("ok");
        var extra = new Variable("extra");
        var padding = new Variable("padding");

        emit.Emit(new FastCallInstruction(BuiltIn.ToString, [number], [text], false, false, block));
        emit.Emit(
            new FastCallInstruction(BuiltIn.Assert, [value, number], [identity, extra, padding], false, false, block));
        emit.Return([text, identity, extra, padding], false);

        var ir = new LuauIR(block, closure);

        Assert.Equal([T.String, T.Unknown & ~T.Nil, T.Number, T.Nil], Returns(ir, trust: true));
    }

    /// <summary>
    /// Trusted results depend on the built-in and the particular destination slot.
    /// </summary>
    [Theory]
    [InlineData(BuiltIn.MathAbs, T.Number, T.Nil, T.Nil)]
    [InlineData(BuiltIn.MathFrexp, T.Number, T.Number, T.Nil)]
    [InlineData(BuiltIn.MathModf, T.Number, T.Number, T.Nil)]
    [InlineData(BuiltIn.StringByte, T.Number | T.Nil, T.Number | T.Nil, T.Number | T.Nil)]
    [InlineData(BuiltIn.Type, T.String, T.Nil, T.Nil)]
    [InlineData(BuiltIn.ToNumber, T.Number | T.Nil, T.Nil, T.Nil)]
    [InlineData(BuiltIn.RawEqual, T.Boolean, T.Nil, T.Nil)]
    [InlineData(BuiltIn.VectorCreate, T.Vector, T.Nil, T.Nil)]
    [InlineData(BuiltIn.TableCreate, T.Table, T.Nil, T.Nil)]
    [InlineData(BuiltIn.TableUnpack, T.Unknown, T.Unknown, T.Unknown)]
    [InlineData(BuiltIn.Count, T.Unknown, T.Unknown, T.Unknown)]
    public void FastCallResultSlots(BuiltIn builtin, T first, T second, T third)
    {
        var closure = new Closure(0, true, null);
        var block = closure.AssociatedBlock;
        var ir = new LuauIR(block, closure);
        List<Variable> slots = [new("a"), new("b"), new("c")];

        block.InstructionEmitter.Emit(new FastCallInstruction(builtin, [], slots, true, false, block));
        block.InstructionEmitter.Return(slots, false);

        Assert.Equal([T.Unknown, T.Unknown, T.Unknown], Returns(ir));
        Assert.Equal([first, second, third], Returns(ir, trust: true));
    }

    /// <summary>
    /// Only a trusted type call, not a customizable typeof name, proves a numeric type.
    /// </summary>
    [Theory]
    [InlineData(BuiltIn.Type, true, T.Number)]
    [InlineData(BuiltIn.Type, false, T.Unknown)]
    [InlineData(BuiltIn.Typeof, true, T.Unknown)]
    public void TypeGuard(BuiltIn builtin, bool trust, T expected)
    {
        var closure = new Closure(1, false, null);
        var entry = closure.AssociatedBlock;
        var yes = new BasicBlock(closure, null);
        var no = new BasicBlock(closure, null);
        var x = new Variable("x");
        var kind = new Variable("kind");
        var number = new Variable("number");
        var test = new Variable("test");
        var result = new Variable("result");
        var emit = entry.InstructionEmitter;

        emit.LoadArgument(0, x);
        emit.Emit(new FastCallInstruction(builtin, [x], [kind], false, false, entry));
        emit.LoadString("number", number);
        emit.Binary(kind, number, Operator.EqualEqual, test);
        entry.AddSuccessor(yes);
        entry.AddSuccessor(no);
        emit.JumpIf(test, yes, no);
        yes.InstructionEmitter.Unary(x, Operator.Minus, result);
        yes.InstructionEmitter.Return([result], false);
        no.InstructionEmitter.Return([x], false);

        var context = new AnalysisContext(new LuauIR(entry, closure), null, trust);
        var types = context.GetTypes(closure);

        Assert.Equal(expected, types.Get(result));
        Assert.Equal(T.Unknown, types.Get(x));
        Assert.Equal(expected, types.GetAt(x, yes));
        Assert.Equal(expected == T.Number ? T.Unknown & ~T.Number : T.Unknown, types.GetAt(x, no));
    }

    /// <summary>
    /// Coincident targets give no facts; a definition-free cycle is not proof of any type.
    /// </summary>
    [Fact]
    public void DegenerateEdgesAndUnseededCycles()
    {
        var closure = new Closure(1, false, null);
        var entry = closure.AssociatedBlock;
        var join = new BasicBlock(closure, null);
        var x = new Variable("x");
        var y = new Variable("y");
        var cycle = new Variable("cycle");

        entry.InstructionEmitter.LoadArgument(0, x);
        entry.AddSuccessor(join);
        entry.InstructionEmitter.JumpIf(x, join, join);
        join.InstructionEmitter.Phi([new(x, entry)], y);
        join.InstructionEmitter.Phi([new(cycle, join)], cycle);
        join.InstructionEmitter.Return([y], false);

        var context = new AnalysisContext(new LuauIR(entry, closure));
        var types = context.GetTypes(closure);

        Assert.Same(types, context.GetTypes(closure));
        Assert.Equal(T.Unknown, types.Get(y));
        Assert.Equal(T.Unknown, types.Get(cycle));
        Assert.Equal(T.Unknown, types.Get(new Variable("x")));
    }

    private static T[] Returns(LuauIR ir, Closure? closure = null, bool trust = false)
    {
        closure ??= ir.RootClosure;

        var context = new AnalysisContext(ir, null, trust);
        var types = context.GetTypes(closure);
        var result = Assert.Single(context.GetDefUse(closure).Instructions.OfType<ReturnInstruction>());

        return [.. result.Arguments.Select(types.Get)];
    }
}