using Hydronium.Core;
using Hydronium.Core.Analysis;
using Hydronium.Core.Instructions;

namespace Hydronium.Tests.Analysis;

public class Analysis_MemorySsaTests : TestBase
{
    [Fact]
    public void InitializationAndDeletionUseRawFieldsNotTableLength()
    {
        var ir = ParseAndLowerIr(
            "local t = {} local a = t.x t.x = 2 t.y = 3 local b = t.x t.x = nil return a,b,t.x");
        var context = new AnalysisContext(ir);
        var memory = context.GetMemorySsa(ir.RootClosure);
        var code = context.GetDefUse(ir.RootClosure).Instructions;
        var reads = code.OfType<GetTableInstruction>().ToArray();
        var writes = code.OfType<SetTableInstruction>().ToArray();

        Assert.Equal(MemoryInitialization.Absent, memory.Initialization(reads[0]));
        Assert.Equal(MemoryInitialization.Present, memory.Initialization(reads[1]));
        Assert.Equal(MemoryInitialization.Absent, memory.Initialization(reads[2]));
        Assert.Equal(writes[0], Assert.Single(memory.ReachingDefinitions(reads[1])));
        Assert.False(memory.MayClobber(writes[1], reads[1]));
    }

    [Fact]
    public void ConditionalWriteMergesWithUninitializedPathAndLoopBackedge()
    {
        var ir = ParseAndLowerIr("local t = {} while flag do local y = t.a if c then t.a = 1 end end return t.a");
        var context = new AnalysisContext(ir);
        var memory = context.GetMemorySsa(ir.RootClosure);
        var code = context.GetDefUse(ir.RootClosure).Instructions;
        var store = Assert.Single(code.OfType<SetTableInstruction>());

        Assert.NotEmpty(memory.Joins);
        Assert.All(code.OfType<GetTableInstruction>(), read =>
        {
            Assert.Contains(store, memory.ReachingDefinitions(read));
            Assert.Equal(MemoryInitialization.Unknown, memory.Initialization(read));
        });
    }

    [Fact]
    public void UnknownCallsAndMetamethodsRemainClobbers()
    {
        var ir = ParseAndLowerIr("local t = {} t.x = 1 mutate(t) t[k] = 4 return t.x");
        var context = new AnalysisContext(ir);
        var memory = context.GetMemorySsa(ir.RootClosure);
        var code = context.GetDefUse(ir.RootClosure).Instructions;
        var read = Assert.Single(code.OfType<GetTableInstruction>());
        var defs = memory.ReachingDefinitions(read);

        Assert.Contains(code.OfType<CallInstruction>().Single(), defs);
        Assert.Contains(code.OfType<SetTableInstruction>().Last(), defs);
        Assert.Equal(MemoryInitialization.Unknown, memory.Initialization(read));
    }

    [Fact]
    public void TrustedBufferRangesDisambiguateDisjointWritesOnly()
    {
        var closure = new Closure(1, false, null);
        var block = closure.AssociatedBlock;
        var emit = block.InstructionEmitter;
        var b = emit.LoadArgument(0, new Variable("b")).Destination;
        var zero = emit.LoadNumber(0, new Variable("zero")).Destination;
        var end = emit.LoadNumber(4, new Variable("end")).Destination;
        var mid = emit.LoadNumber(3, new Variable("mid")).Destination;
        var write = emit.Emit(
            new FastCallInstruction(BuiltIn.BufferWriteUInt32, [b, zero, zero], [], false, false, block));
        var overlap = emit.Emit(
            new FastCallInstruction(BuiltIn.BufferReadUInt16, [b, mid], [], false, false, block));
        var disjoint = emit.Emit(
            new FastCallInstruction(BuiltIn.BufferReadUInt16, [b, end], [], false, false, block));
        var ir = new LuauIR(block, closure);
        var memory = new AnalysisContext(ir, null, true).GetMemorySsa(closure);

        Assert.Contains(write, memory.ReachingDefinitions(overlap));
        Assert.DoesNotContain(write, memory.ReachingDefinitions(disjoint));
        Assert.Contains(write, new AnalysisContext(ir).GetMemorySsa(closure).ReachingDefinitions(disjoint));
    }

    [Fact]
    public void CellDefinitionSurvivesPotentialCallback()
    {
        var ir = ParseAndLowerIr("local x = 1 local function inc() x += 1 end f(inc) return x");
        var context = new AnalysisContext(ir);
        var memory = context.GetMemorySsa(ir.RootClosure);
        var code = context.GetDefUse(ir.RootClosure).Instructions;
        var defs = memory.ReachingDefinitions(code.OfType<LoadCellInstruction>().Last());

        Assert.Contains(code.OfType<SetCellInstruction>().Last(), defs);
        Assert.Contains(Assert.Single(code.OfType<CallInstruction>()), defs);
    }

    [Fact]
    public void RawReadsOfExternalTablesCannotAssumeStrongValues()
    {
        var closure = new Closure(1, false, null);
        var block = closure.AssociatedBlock;
        var emit = block.InstructionEmitter;
        var t = emit.LoadArgument(0, new Variable("weak")).Destination;
        var key = emit.LoadNumber(1, new Variable("k")).Destination;
        var item = emit.NewTable(new Variable("value"), 0).Destination;

        emit.Emit(new FastCallInstruction(BuiltIn.RawSet, [t, key, item], [], false, false, block));
        emit.NewTable(new Variable("gc"), 0);

        var read = emit.Emit(
            new FastCallInstruction(BuiltIn.RawGet, [t, key], [], false, false, block));
        var memory = new AnalysisContext(new LuauIR(block, closure), null, true).GetMemorySsa(closure);

        Assert.Equal(MemoryInitialization.Unknown, memory.Initialization(read));
    }
}