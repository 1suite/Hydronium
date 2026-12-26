using Hydronium.Core;
using Hydronium.Core.Analysis;
using Hydronium.Core.Instructions;
using Hydronium.Core.Optimization;
using Hydronium.Core.Ssa;
using Hydronium.Emitters.IR;

namespace Hydronium.Tests.Analysis;

public class Analysis_SemanticIntegrationTests : TestBase
{
    private static object[] Query(AnalysisContext context, Closure closure)
    {
        return
        [
            context.GetDefUse(closure),
            context.GetTypes(closure),
            context.GetEffects(closure),
            context.GetRanges(closure),
            context.GetAliases(closure),
            context.GetEscapes(closure),
            context.GetMemorySsa(closure),
            context.GetLiveness(closure),
            context.Captures,
            context.Summaries,
            context.GetLoopDependences(closure),
            context.GetScalarEvolution(closure),
            context.GetTableShapes(closure),
        ];
    }

    [Fact]
    public void ParallelReadersPublishOnceAndInvalidationRebuildsDependencies()
    {
        var ir = ParseAndLowerIr("""
            local sum, box = 0, {}
            local function f(n)
                if n < 1 then return box, nil, sum end
                sum += n
                return f(n - 1)
            end
            for i = 1, 4 do
                for j = 1, i do
                    if test() then box[j] = f(i) end
                end
            end
            return box, f(3)
            """);

        var context = new AnalysisContext(ir);
        var before = new PseudoEmitter().Emit(ir.RootClosure);
        var results = new object[16][];

        Parallel.For(0, results.Length, index => results[index] = Query(context, ir.RootClosure));

        Assert.All(results, row => Assert.All(row.Zip(results[0]), pair => Assert.Same(pair.First, pair.Second)));

        context.Invalidate(Assert.Single(ir.RootClosure.NestedClosures));

        var second = Query(context, ir.RootClosure);

        Assert.All(second.Zip(results[0]), pair => Assert.NotSame(pair.First, pair.Second));

        context.InvalidateAll();

        Assert.All(second.Zip(Query(context, ir.RootClosure)), pair => Assert.NotSame(pair.First, pair.Second));

        foreach (var closure in ir.GetAllClosures())
        {
            SsaVerifier.Verify(closure, "after concurrent analysis");
        }

        Assert.Equal(before, new PseudoEmitter().Emit(ir.RootClosure));
    }

    [Fact]
    public void RebuildsAndWorkerCountsAgreeOnSemanticFacts()
    {
        var ir = ParseAndLowerIr("local t = { 2 } for i = 1, 3 do local n = 2*i end return t, nil");
        var root = ir.RootClosure;

        var shared = new AnalysisContext(ir);
        var expected = Snapshot(new AnalysisContext(ir));
        var results = new string[16];

        Parallel.For(0, results.Length, i => results[i] = Snapshot(i % 2 == 0 ? shared : new AnalysisContext(ir)));

        Assert.All(results, actual => Assert.Equal(expected, actual));

        string Snapshot(AnalysisContext context)
        {
            var loop = Assert.Single(context.GetLoopDependences(root).Headers);
            var trips = context.GetScalarEvolution(root).TryGetTripCount(loop, out var count);
            var index = context.GetDefUse(root);
            var allocation = Assert.Single(index.Instructions.OfType<NewTableInstruction>()).Destination;
            var store = Assert.Single(index.Instructions.OfType<SetTableInstruction>());
            var shape = context.GetTableShapes(root).After(allocation, store);
            var summary = context.Summaries.Get(root);

            var facts = index.Instructions
                .SelectMany(index.Definitions)
                .Select(value => (
                    context.GetTypes(root).Get(value),
                    context.GetRanges(root).Get(value),
                    context.GetEscapes(root).MayEscape(value),
                    context.GetAliases(root).Compare(value, allocation),
                    index.Uses(value).Count));

            return $"{trips}/{count}/{shape.Kind}/{summary.Effects}/{summary.MinimumReturnCount}/"
                + $"{context.GetLiveness(root).AcrossBackEdges.Count}/{context.GetMemorySsa(root).Joins.Count}/"
                + $"{context.GetEffects(root).Total}/{context.Captures.Cells.Count}/"
                + string.Join(";", facts);
        }
    }

    [Fact]
    public void CaptureEditsInvalidateParentAndProgramFacts()
    {
        var ir = ParseAndLowerIr("local x = 1 return function() return x end");
        var context = new AnalysisContext(ir);
        var child = Assert.Single(ir.RootClosure.NestedClosures);
        var original = Assert.Single(context.Captures.GetCapturedCells(child));
        var parent = context.GetEscapes(ir.RootClosure);
        var read = Assert.Single(context.Captures.Get(original).Reads);
        var replacement = new Cell("y", ir.RootClosure);
        var block = read.Parent;

        block.PatchInstruction(read, new LoadCellInstruction(replacement, read.Destination, block));
        context.Invalidate(child);

        Assert.Same(replacement, Assert.Single(context.Captures.GetCapturedCells(child)));
        Assert.NotSame(parent, context.GetEscapes(ir.RootClosure));
    }

    [Fact]
    public void PhiEditsAndNewEdgesAreNotHiddenByEarlierResults()
    {
        var ir = ParseAndLowerIr("local x = if test then 2 else 'b' return x");
        var context = new AnalysisContext(ir);
        var closure = ir.RootClosure;
        var index = context.GetDefUse(closure);
        var phi = Assert.Single(index.Instructions.OfType<PhiInstruction>());

        Assert.Equal(RuntimeTypes.Number | RuntimeTypes.String, context.GetTypes(closure).Get(phi.Destination));

        var candidate = phi.Candidates.First(
            input => context.GetTypes(closure).Get(input.Value) == RuntimeTypes.String);
        var replacement = new Variable("nil");
        var load = new LoadNilInstruction(replacement, candidate.Predecessor);

        candidate.Predecessor.Instructions.Insert(candidate.Predecessor.Instructions.Count - 1, load);
        phi.PatchOperands(candidate.Value, replacement);
        context.Invalidate(closure);

        Assert.Equal(RuntimeTypes.Number | RuntimeTypes.Nil, context.GetTypes(closure).Get(phi.Destination));

        var extra = new BasicBlock(closure, null);
        ir.EntryBlock.AddSuccessor(extra);
        context.InvalidateAll();

        Assert.True(context.GetDominators(closure).Dominates(ir.EntryBlock, extra));
    }

    [Fact]
    public void SharedContextFollowsPipelineAndCallTargetChanges()
    {
        var ir = ParseAndLowerIr(
            "local function f() return 1 end local function g() return false end return f(), g()");
        var context = ir.Analysis = new AnalysisContext(ir);
        var root = ir.RootClosure;
        var initial = Query(context, root);
        var calls = context.CallGraph.GetCallSites(root).Select(site => (CallInstruction)site.Instruction).ToArray();
        var target = context.CallGraph.GetCallSites(root)[1].Callee;

        calls[0].PatchOperands(calls[0].Callee, calls[1].Callee);
        context.Invalidate(root);

        Assert.Same(target, context.CallGraph.GetCallSites(root)[0].Callee);
        Assert.All(initial.Zip(Query(context, root)), pair => Assert.NotSame(pair.First, pair.Second));

        var fold = ParseAndLowerIr("return 1 + 2");
        var shared = fold.Analysis = new AnalysisContext(fold);
        var before = Query(shared, fold.RootClosure);

        OptimizationPipeline.CreateDefault().Run(fold);

        Assert.All(before.Zip(Query(shared, fold.RootClosure)), pair => Assert.NotSame(pair.First, pair.Second));
        Assert.DoesNotContain(shared.GetDefUse(fold.RootClosure).Instructions, i => i is BinaryInstruction);
    }
}