using Hydronium.Core.Analysis;

namespace Hydronium.Tests.Analysis;

public class Analysis_CallGraphAnalysisTests : TestBase
{
    [Fact]
    public void DirectCall_IsRecordedWithItsCalleeAndBlock()
    {
        var ir = ParseAndLowerIr(@"
            local function helper()
                return 1
            end

            local value = helper()

            return value
        ");

        var graph = new CallGraphAnalysis(ir.RootClosure);
        var site = Assert.Single(graph.GetCallSites(ir.RootClosure));

        Assert.Equal(CallSiteKind.Direct, site.Kind);
        Assert.True(site.IsResolved);
        Assert.NotNull(site.Callee);
        Assert.Equal(ir.RootClosure, site.Caller);
        Assert.Same(site.Block.AssociatedClosure, site.Caller);
        Assert.Equal(UnresolvedCalleeReason.None, site.Reason);
        Assert.False(site.IsCrossClosure);
        Assert.Contains(site.Block.Instructions, instruction => ReferenceEquals(instruction, site.Instruction));
    }

    [Fact]
    public void TailCall_IsResolvedButCannotBeInlined()
    {
        var ir = ParseAndLowerIr(@"
            local function helper()
                return 1
            end

            return helper()
        ");

        var graph = new CallGraphAnalysis(ir.RootClosure);
        var site = Assert.Single(graph.GetCallSites(ir.RootClosure));

        Assert.Equal(CallSiteKind.Direct, site.Kind);
        Assert.True(site.IsResolved);
        Assert.Equal(UnresolvedCalleeReason.CalleeIsVariadic, site.Reason);
        Assert.Equal(1, graph.GetFanIn(site.Callee!));
        Assert.Empty(graph.UnresolvedSites);
    }

    [Fact]
    public void DirectCall_IsVisibleFromBothEnds()
    {
        var ir = ParseAndLowerIr(@"
            local function helper()
                return 1
            end

            local a = helper()
            local b = helper()

            return a + b
        ");

        var graph = new CallGraphAnalysis(ir.RootClosure);
        var helper = Assert.Single(graph.GetCallees(ir.RootClosure));

        Assert.Equal(2, graph.GetFanIn(helper));
        Assert.Equal(1, graph.GetCallerCount(helper));
        Assert.Equal([ir.RootClosure], graph.GetCallers(helper));
        Assert.Empty(graph.GetCallees(helper));
        Assert.False(graph.HasRecursiveEdge(helper));
    }

    [Fact]
    public void CallSite_KeepsTheFrequencyOfItsBlock()
    {
        var ir = ParseAndLowerIr(@"
            local function helper()
                return 1
            end

            local total = 0

            for i = 1, 25 do
                total = total + helper()
            end

            return total
        ");

        var graph = new CallGraphAnalysis(ir.RootClosure);
        var helper = Assert.Single(graph.GetCallees(ir.RootClosure));
        var site = Assert.Single(graph.GetCallSites(ir.RootClosure));

        var cost = new AnalysisContext(ir).Cost;

        // The call sits inside a loop, so the block runs more than once per entry.
        Assert.True(cost.GetBlockCost(site.Block).Frequency > 1);
        Assert.Equal(1, graph.GetFanIn(helper));
    }

    [Fact]
    public void RecursiveCall_IsRecordedAsAnEdgeToItself()
    {
        var ir = ParseAndLowerIr(@"
            local function countdown(n)
                if n <= 0 then
                    return 0
                end

                return countdown(n - 1)
            end

            return countdown(3)
        ");

        var graph = new CallGraphAnalysis(ir.RootClosure);
        var countdown = Assert.Single(graph.GetCallees(ir.RootClosure));

        Assert.True(graph.HasRecursiveEdge(countdown));
        Assert.Contains(countdown, graph.GetCallers(countdown));
        Assert.Equal(2, graph.GetFanIn(countdown));
        Assert.Equal(2, graph.GetCallerCount(countdown));
    }

    [Fact]
    public void MethodCall_IsKeptAsAnUnresolvedSite()
    {
        var ir = ParseAndLowerIr(@"
            local object = { value = 1 }

            return object:Get()
        ");

        var graph = new CallGraphAnalysis(ir.RootClosure);
        var site = Assert.Single(graph.GetCallSites(ir.RootClosure));

        Assert.Equal(CallSiteKind.Method, site.Kind);
        Assert.False(site.IsResolved);
        Assert.Null(site.Callee);
        Assert.Equal(UnresolvedCalleeReason.CalleeIsMethod, site.Reason);
        Assert.Equal(1, graph.GetUnresolvedSiteCount(ir.RootClosure));
    }

    [Fact]
    public void GlobalCall_IsKeptAsABuiltinSite()
    {
        var ir = ParseAndLowerIr("print(1)");

        var graph = new CallGraphAnalysis(ir.RootClosure);
        var site = Assert.Single(graph.GetCallSites(ir.RootClosure));

        Assert.Equal(CallSiteKind.Builtin, site.Kind);
        Assert.False(site.IsResolved);
        Assert.Equal(UnresolvedCalleeReason.CalleeIsGlobal, site.Reason);
    }

    [Fact]
    public void ParameterCallee_IsKeptWithItsReason()
    {
        var ir = ParseAndLowerIr(@"
            local function apply(f)
                return f()
            end

            return apply(function()
                return 1
            end)
        ");
        var graph = new CallGraphAnalysis(ir.RootClosure);
        var apply = Assert.Single(graph.GetCallees(ir.RootClosure));
        var site = Assert.Single(graph.GetCallSites(apply));

        Assert.Equal(CallSiteKind.Unresolved, site.Kind);
        Assert.Equal(UnresolvedCalleeReason.CalleeIsParameter, site.Reason);
        Assert.Equal(1, graph.GetUnresolvedSiteCount(apply));
    }

    [Fact]
    public void ClosurePassedAsArgument_IsAddressTaken()
    {
        var ir = ParseAndLowerIr(@"
            local function callback()
                return 1
            end

            local function apply(f)
                return f()
            end

            return apply(callback)
        ");

        var graph = new CallGraphAnalysis(ir.RootClosure);
        var apply = Assert.Single(graph.GetCallees(ir.RootClosure));
        var callback = Assert.Single(graph.AddressTakenClosures);

        Assert.NotSame(apply, callback);
        Assert.True(graph.IsAddressTaken(callback));
        Assert.False(graph.IsAddressTaken(apply));
    }

    [Fact]
    public void ClosureOnlyEverCalled_IsNotAddressTaken()
    {
        var ir = ParseAndLowerIr(@"
            local function helper()
                return 1
            end

            return helper()
        ");

        var graph = new CallGraphAnalysis(ir.RootClosure);

        Assert.Empty(graph.AddressTakenClosures);
        Assert.All(ir.GetAllClosures(), closure => Assert.False(graph.IsAddressTaken(closure)));
    }

    [Fact]
    public void UnresolvedSiteCount_CoversEveryCallWithoutATarget()
    {
        var ir = ParseAndLowerIr(@"
            local object = { value = 1 }

            local function use(f)
                object:Get()
                return f() + 1
            end

            return use(print)
        ");

        var graph = new CallGraphAnalysis(ir.RootClosure);
        var use = Assert.Single(graph.GetCallees(ir.RootClosure));

        Assert.Equal(2, graph.GetUnresolvedSiteCount(use));
        Assert.Equal(2, graph.UnresolvedSites.Count);
    }
}