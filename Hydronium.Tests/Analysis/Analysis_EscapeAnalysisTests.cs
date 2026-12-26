using Hydronium.Core;
using Hydronium.Core.Analysis;
using Hydronium.Core.Instructions;

namespace Hydronium.Tests.Analysis;

/// <summary>
/// Escape facts for lowered programs and synthetic SSA edges.
/// </summary>
public class Analysis_EscapeAnalysisTests : TestBase
{
    /// <summary>
    /// Allocation and initialization remain effects even when the object stays private.
    /// </summary>
    [Fact]
    public void FreshLiteral_StaysPrivateThroughCopiesAndIndexing()
    {
        var ir = ParseAndLowerIr("local t = {name = 'x', 1} local a = t a.n = 2 return a.name");
        var context = new AnalysisContext(ir);
        var facts = context.GetEscapes(ir.RootClosure);
        var instructions = context.GetDefUse(ir.RootClosure).Instructions;
        var table = Assert.Single(instructions.OfType<NewTableInstruction>()).Destination;
        var copy = Assert.Single(instructions.OfType<GetTableInstruction>()).Table;

        Assert.True(facts.IsAllocation(table));
        Assert.False(facts.MayEscape(table));
        Assert.Equal(EscapeReason.None, facts.GetReasons(copy));
        Assert.Same(facts, context.GetEscapes(ir.RootClosure));
    }

    /// <summary>
    /// Every way to publish a reference matters, including implicit invocations.
    /// </summary>
    [Theory]
    [InlineData("return t", EscapeReason.Return)]
    [InlineData("g = t", EscapeReason.Global)]
    [InlineData("f(t, ...)", EscapeReason.Argument | EscapeReason.UnknownCall)]
    [InlineData("t:method()", EscapeReason.UnknownCall)]
    [InlineData("t()", EscapeReason.UnknownCall)]
    [InlineData("for x in iter, t do end", EscapeReason.UnknownCall)]
    [InlineData("local x = external[t]", EscapeReason.Metamethod)]
    [InlineData("external[t] = 0", EscapeReason.Aggregate)]
    [InlineData("external.x = t", EscapeReason.Aggregate)]
    [InlineData("local x = external + t", EscapeReason.Metamethod)]
    [InlineData("local x = {f(t)}", EscapeReason.Argument)]
    [InlineData("local x = t local function read() return x end", EscapeReason.Capture)]
    public void EscapeRoutes(string use, EscapeReason required)
    {
        var (facts, tables) = Analyze("local t = {} " + use);

        Assert.True(facts.MayEscape(tables[0]));
        Assert.True(facts.GetReasons(tables[0]).HasFlag(required));
    }

    /// <summary>
    /// A join with an external receiver cannot prove a plain table write.
    /// </summary>
    [Fact]
    public void MixedReceiver_LeaksThroughMetamethod()
    {
        var (facts, tables) = Analyze("local t = {} local obj = if cond then {} else external obj.x = t");

        Assert.True(facts.GetReasons(tables[0]).HasFlag(EscapeReason.Metamethod));
    }

    /// <summary>
    /// Escaping a closure exposes cells referenced even by grandchildren and late writes.
    /// </summary>
    [Fact]
    public void EscapingClosure_ReachesIndirectCapture()
    {
        var ir = ParseAndLowerIr("""
            local x
            local function f() return function() return x end end
            x = {}
            return {f}
            """);

        var context = new AnalysisContext(ir);
        var facts = context.GetEscapes(ir.RootClosure);
        var instructions = context.GetDefUse(ir.RootClosure).Instructions;
        var captured = instructions.OfType<NewTableInstruction>().First().Destination;
        var function = Assert.Single(instructions.OfType<LoadClosureInstruction>()).Destination;

        Assert.True(facts.IsAllocation(function));
        Assert.True(facts.GetReasons(function).HasFlag(EscapeReason.Aggregate | EscapeReason.Return));
        Assert.True(facts.GetReasons(captured).HasFlag(EscapeReason.Capture | EscapeReason.Return));
    }

    /// <summary>
    /// Neither containment nor a cycle alone establishes an escape.
    /// </summary>
    [Theory]
    [InlineData("return 1", false)]
    [InlineData("if cond then g = a end", true)]
    [InlineData("return if cond then b else nil", true)]
    public void CyclicStorage_PropagatesOnlyFromASink(string tail, bool escapes)
    {
        var (facts, tables) = Analyze("local a, b, k = {}, {}, {} a[k] = b b.x = a " + tail);

        Assert.Equal(3, tables.Length);
        Assert.All(tables, table => Assert.Equal(escapes, facts.MayEscape(table)));
    }

    /// <summary>
    /// Loading a field can expose the stored reference without exposing the container.
    /// </summary>
    [Fact]
    public void ReturnedField_EscapesThroughReceiverAliases()
    {
        var (facts, tables) = Analyze("local v = {} local box = {item = v} local copy = box return copy.item");

        Assert.True(facts.GetReasons(tables[0]).HasFlag(EscapeReason.Return));
        Assert.False(facts.MayEscape(tables[1]));
    }

    /// <summary>
    /// A spread alone is not a call on the fresh object; explicit inputs still count.
    /// </summary>
    [Fact]
    public void SpreadAndAppend_AreNotInterchangeableWithCallArguments()
    {
        var (facts, tables) = Analyze("local v = {} local box = {v, ...} return ...");

        Assert.Equal(2, tables.Length);
        Assert.All(tables, table => Assert.False(facts.MayEscape(table)));
    }

    /// <summary>
    /// All sources of a list append escape with the table, independent of read lists.
    /// </summary>
    [Fact]
    public void AppendAndBackedge_ReachAllOrigins()
    {
        var closure = new Closure(1, false, null);
        var entry = closure.AssociatedBlock;
        var loop = new BasicBlock(closure, null);
        var exit = new BasicBlock(closure, null);
        var emit = entry.InstructionEmitter;
        var condition = emit.LoadArgument(0, new("cond")).Destination;
        var initial = emit.NewTable(new("initial"), 0).Destination;
        var other = emit.NewTable(new("other"), 0).Destination;
        var source = emit.NewTable(new("source"), 0).Destination;

        emit.Jump(loop);
        entry.AddSuccessor(loop);

        var phi = loop.InstructionEmitter.Phi([new(initial, entry)], new("current"));
        var next = loop.InstructionEmitter.NewTable(new("next"), 0).Destination;

        phi.AddCandidate(next, loop);
        loop.InstructionEmitter.Emit(new AppendListInstruction(phi.Destination, [source, other], loop));
        loop.InstructionEmitter.JumpIf(condition, loop, exit);
        loop.AddSuccessor(loop);
        loop.AddSuccessor(exit);
        exit.InstructionEmitter.Return([initial], false);

        var facts = new AnalysisContext(new(entry, closure)).GetEscapes(closure);

        Assert.True(facts.MayEscape(phi.Destination));
        Assert.False(facts.MayEscape(next));
        Assert.True(facts.GetReasons(source).HasFlag(EscapeReason.Aggregate));
        Assert.True(facts.GetReasons(other).HasFlag(EscapeReason.Return));
        Assert.True(facts.MayEscape(condition));
    }

    /// <summary>
    /// Untrusted built-ins are external calls. A tombstone is not a use.
    /// </summary>
    [Fact]
    public void FastCallAndForeignQueries_AreConservative()
    {
        var closure = new Closure(0, false, null);
        var block = closure.AssociatedBlock;
        var emit = block.InstructionEmitter;
        var argument = emit.NewTable(new("arg"), 0).Destination;
        var privateTable = emit.NewTable(new("private"), 0).Destination;
        var call = emit.Emit(
            new FastCallInstruction(BuiltIn.Type, [argument], [], false, false, block));
        var dead = emit.SetGlobal(privateTable, "g");

        emit.Return([], false);

        var instructions = block.Instructions;
        block.RemoveInstruction(dead);

        var context = new AnalysisContext(new(block, closure));
        var facts = context.GetEscapes(closure);

        Assert.True(facts.GetReasons(argument).HasFlag(EscapeReason.UnknownCall));
        Assert.False(facts.MayEscape(privateTable));
        Assert.True(facts.MayEscape(new("foreign")));
        Assert.Contains(dead, instructions);

        call.Arguments.Clear();
        context.Invalidate(closure);

        Assert.False(context.GetEscapes(closure).MayEscape(argument));
        Assert.True(facts.MayEscape(argument));
    }

    /// <summary>
    /// A live access in a cloned body can outlast the frontend upvalue metadata.
    /// </summary>
    [Fact]
    public void SyntheticCapture_FollowsLiveCellIdentity()
    {
        var closure = new Closure(0, false, null);
        var block = closure.AssociatedBlock;
        var emit = block.InstructionEmitter;
        var child = new Closure(0, false, null);
        var live = new Cell("x", closure);
        var stale = new Cell("x", closure);

        child.Upvalues.Add(stale);
        child.AssociatedBlock.InstructionEmitter.LoadCell(live, new("read"));
        child.AssociatedBlock.InstructionEmitter.Return([], false);

        var a = emit.NewTable(new("a"), 0).Destination;
        var b = emit.NewTable(new("b"), 0).Destination;

        emit.SetCell(live, a);
        emit.SetCell(stale, b);

        var function = emit.LoadClosure(child, new("f")).Destination;
        emit.Return([function], false);

        var facts = new AnalysisContext(new(block, closure)).GetEscapes(closure);

        Assert.True(facts.GetReasons(a).HasFlag(EscapeReason.Capture | EscapeReason.Return));
        Assert.Equal(EscapeReason.Capture, facts.GetReasons(b));
    }

    /// <summary>
    /// Table creation only carries fresh allocation semantics with explicit builtin trust.
    /// </summary>
    [Fact]
    public void TrustedCreate_HoldsItsFillValue()
    {
        var closure = new Closure(0, false, null);
        var block = closure.AssociatedBlock;
        var emit = block.InstructionEmitter;
        var count = emit.LoadNumber(3, new("n")).Destination;
        var fill = emit.NewTable(new("fill"), 0).Destination;
        var result = new Variable("result");

        emit.Emit(new FastCallInstruction(BuiltIn.TableCreate, [count, fill], [result], false, false, block));
        emit.Return([result], false);

        var ir = new LuauIR(block, closure);
        var trusted = new AnalysisContext(ir, null, true).GetEscapes(closure);

        Assert.True(trusted.IsAllocation(result));
        Assert.True(trusted.GetReasons(fill).HasFlag(EscapeReason.Aggregate | EscapeReason.Return));

        var untrusted = new AnalysisContext(ir).GetEscapes(closure);

        Assert.False(untrusted.IsAllocation(result));
        Assert.True(untrusted.GetReasons(fill).HasFlag(EscapeReason.UnknownCall));
    }

    /// <summary>
    /// A spread append through a loaded reference must account for implicit dispatch.
    /// </summary>
    [Fact]
    public void SpreadOnUnknownReceiver_ReachesStoredValue()
    {
        var closure = new Closure(0, true, null);
        var block = closure.AssociatedBlock;
        var emit = block.InstructionEmitter;
        var outer = emit.NewTable(new("outer"), 0).Destination;
        var inner = emit.NewTable(new("inner"), 0).Destination;
        var key = emit.LoadInteger(1, new("key")).Destination;

        emit.SetTable(outer, key, inner);

        var read = emit.GetTable(outer, key, new("read")).Destination;
        emit.AppendListVariadic(read);
        emit.Return([], false);

        var facts = new AnalysisContext(new(block, closure)).GetEscapes(closure);

        Assert.True(facts.GetReasons(inner).HasFlag(EscapeReason.Metamethod));
        Assert.False(facts.MayEscape(outer));
        Assert.False(facts.MayEscape(key));
    }

    /// <summary>
    /// Once another function can change the metatable a read may publish its key.
    /// </summary>
    [Fact]
    public void EscapedReceiver_CanPassReadKeyToIndex()
    {
        var (facts, tables) = Analyze("local obj, key = {}, {} f(obj) local unused = obj[key]");

        Assert.True(facts.GetReasons(tables[1]).HasFlag(EscapeReason.Metamethod));
    }

    private static (EscapeAnalysis Facts, Variable[] Tables) Analyze(string source)
    {
        var ir = ParseAndLowerIr(source);
        var context = new AnalysisContext(ir);
        var tables = context.GetDefUse(ir.RootClosure).Instructions.OfType<NewTableInstruction>();

        return (context.GetEscapes(ir.RootClosure), [.. tables.Select(static table => table.Destination)]);
    }
}