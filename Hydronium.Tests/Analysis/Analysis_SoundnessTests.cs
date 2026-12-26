using Hydronium.Core;
using Hydronium.Core.Analysis;
using Hydronium.Core.Instructions;

namespace Hydronium.Tests.Analysis;

/// <summary>
/// Cross-analysis regression cases for implicit runtime behavior and stale auxiliary indexes.
/// </summary>
public class Analysis_SoundnessTests : TestBase
{
    [Fact]
    public void UnreachableStoreDoesNotProveOneSharedBox()
    {
        var ir = ParseAndLowerIr("""
            while running do
                local x = nextItem()
                register(function() return x end)
                if stop then break else continue end
                x = 0
            end
            """);

        var captures = new AnalysisContext(ir).Captures;
        var slot = captures.Get(Assert.Single(captures.Cells));

        Assert.True(slot.MayBePerIteration);
        Assert.True(slot.MayHaveMultipleInstances);
    }

    [Fact]
    public void LiveClosureWriterMissingFromNestingIndexPreventsDirectSummary()
    {
        var root = new Closure(1, false, null);
        var block = root.AssociatedBlock;
        var emit = block.InstructionEmitter;
        var target = new Closure(0, false, null);

        root.NestedClosures.Add(target);

        var make = target.AssociatedBlock.InstructionEmitter;
        make.Return([make.NewTable(new("fresh"), 0).Destination], false);

        var cell = new Cell("f", root);
        emit.SetCell(cell, emit.LoadClosure(target, new("f")).Destination);

        var writer = new Closure(1, false, null);
        var change = writer.AssociatedBlock.InstructionEmitter;
        var input = change.LoadArgument(0, new("input")).Destination;
        var store = change.Emit(new SetCellInstruction(cell, input, writer.AssociatedBlock));

        input.AddReadLocation(store);
        change.Return([], false);

        var argument = emit.LoadArgument(0, new("external")).Destination;
        emit.Call(emit.LoadClosure(writer, new("writer")).Destination, [argument], [], false, false);
        emit.Call(emit.LoadCell(cell, new("callee")).Destination, [], [], false, true);
        emit.Return([], true);

        var context = new AnalysisContext(new(block, root));

        Assert.Same(target, context.CallGraph.CallSites.Last().Callee);

        var summary = context.Summaries.Get(root);

        Assert.False(summary.ReturnsFresh(0));
        Assert.Null(summary.MaximumReturnCount);
    }

    [Fact]
    public void TrustedFilledTableIsAMemoryDefinition()
    {
        var closure = new Closure(0, false, null);
        var block = closure.AssociatedBlock;
        var emit = block.InstructionEmitter;
        var one = emit.LoadNumber(1, new("one")).Destination;
        var table = new Variable("table");
        var create = emit.Emit(
            new FastCallInstruction(BuiltIn.TableCreate, [one, one], [table], false, false, block));
        var read = emit.Emit(
            new FastCallInstruction(BuiltIn.RawGet, [table, one], [new("value")], false, false, block));
        var memory = new AnalysisContext(new(block, closure), null, true).GetMemorySsa(closure);

        Assert.True(memory.MayClobber(create, read));
        Assert.Contains(create, memory.ReachingDefinitions(read));
        Assert.NotEqual(MemoryInitialization.Absent, memory.Initialization(read));
    }

    [Fact]
    public void TrustedReturnedArgumentCarriesTheReturnReason()
    {
        var closure = new Closure(0, false, null);
        var block = closure.AssociatedBlock;
        var emit = block.InstructionEmitter;
        var original = emit.NewTable(new("t"), 0).Destination;
        var result = new Variable("x");

        emit.Emit(new FastCallInstruction(BuiltIn.Assert, [original], [result], false, false, block));
        emit.Return([result], false);

        var escapes = new AnalysisContext(new(block, closure), null, true).GetEscapes(closure);

        Assert.True(escapes.GetReasons(original).HasFlag(EscapeReason.Return));
    }

    [Fact]
    public void NumericForWithNoLatchDoesNotProveAStringBodyBinding()
    {
        var closure = new Closure(0, false, null);
        var block = closure.AssociatedBlock;
        var body = new BasicBlock(closure, null);
        var exit = new BasicBlock(closure, null);
        var emit = block.InstructionEmitter;
        var initial = emit.LoadString("1", new("start")).Destination;
        var one = emit.LoadNumber(1, new("one")).Destination;

        block.AddSuccessor(body);
        block.AddSuccessor(exit);
        emit.NumericForLoop(initial, one, one, body, exit);

        var binding = body.InstructionEmitter.SetLocal(initial, new("i")).Destination;
        var table = body.InstructionEmitter.NewTable(new("t"), 0).Destination;
        var store = body.InstructionEmitter.SetTable(table, binding, one);
        var length = body.InstructionEmitter.Unary(binding, Operator.Length, new("len"));

        body.InstructionEmitter.Return([length.Destination], false);
        exit.InstructionEmitter.Return([], false);

        var context = new AnalysisContext(new(block, closure));

        Assert.True(context.GetTypes(closure).Get(binding).HasFlag(RuntimeTypes.Number));
        Assert.True(context.GetEffects(closure).Get(length).HasFlag(Effects.Throw));
        Assert.NotEqual(AliasResult.MustAlias, context.GetAliases(closure).Compare(initial, binding));

        var shape = context.GetTableShapes(closure).After(table, store);

        Assert.NotEqual(MemoryInitialization.Absent, shape.Initialization(1));
    }
}