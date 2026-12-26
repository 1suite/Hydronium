using Hydronium.Core;
using Hydronium.Core.Instructions;

namespace Hydronium.Tests.Optimization;

public class Optimization_LocalFunctionInlining : TestBase
{
    [Fact]
    public void Inliner_ShouldInlineSimpleLocalFunction()
    {
        var ir = ParseLowerAndOptimizeIr(@"
            local function add(a, b)
                return a + b
            end
            local x = add(1, 2)
            return x
        ");

        var allInstructions = ir.EntryBlock.GetAllInstructions().ToList();

        Assert.DoesNotContain(allInstructions, i => i is CallInstruction);

        // The inlined body constant-folds: the returned value is 3.
        var returnInstruction = Assert.Single(allInstructions.OfType<ReturnInstruction>());
        var root = returnInstruction.Arguments.Single().GetRootWriteLocation();
        var constant = Assert.IsAssignableFrom<IConstantInstruction>(root);

        Assert.Equal(3d, Convert.ToDouble(constant.Value));

        // The callee had a single read, so it is torn down as orphaned.
        Assert.Single(ir.GetAllClosures(), c => !c.IsTornDown);
    }

    [Fact]
    public void Inliner_ShouldInlineMultipleReturnValues()
    {
        var entry = ParseLowerAndOptimize(@"
            local function pair(a, b)
                return a, b
            end
            local x, y = pair(1, 2)
            return x + y
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        Assert.DoesNotContain(allInstructions, i => i is CallInstruction);

        var returnInstruction = Assert.Single(allInstructions.OfType<ReturnInstruction>());
        var root = returnInstruction.Arguments.Single().GetRootWriteLocation();
        var constant = Assert.IsAssignableFrom<IConstantInstruction>(root);

        Assert.Equal(3d, Convert.ToDouble(constant.Value));
    }

    [Fact]
    public void Inliner_ShouldMergeSeveralReturnSitesWithAPhi()
    {
        var entry = ParseLowerAndOptimize(@"
            local function sign(x)
                if x < 0 then
                    return -1
                end
                return 1
            end
            local s = sign(5)
            return s
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        Assert.DoesNotContain(allInstructions, i => i is CallInstruction);

        var returnInstruction = Assert.Single(allInstructions.OfType<ReturnInstruction>());
        var root = returnInstruction.Arguments.Single().GetRootWriteLocation();
        var constant = Assert.IsAssignableFrom<IConstantInstruction>(root);

        Assert.Equal(1d, Convert.ToDouble(constant.Value));
    }

    [Fact]
    public void Inliner_ShouldBindMissingArgumentsToNil()
    {
        var entry = ParseLowerAndOptimize(@"
            local function f(a, b)
                return b
            end
            local r = f(1)
            return r
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        Assert.DoesNotContain(allInstructions, i => i is CallInstruction);

        var returnInstruction = Assert.Single(allInstructions.OfType<ReturnInstruction>());
        var root = returnInstruction.Arguments.Single().GetRootWriteLocation();

        Assert.IsType<LoadNilInstruction>(root);
    }

    [Fact]
    public void Inliner_ShouldInlineClosureCapturingAnUpvalue()
    {
        var entry = ParseLowerAndOptimize(@"
            local x = 10
            local function get()
                return x
            end
            local r = get()
            return r
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        Assert.DoesNotContain(allInstructions, i => i is CallInstruction);

        var returnInstruction = Assert.Single(allInstructions.OfType<ReturnInstruction>());
        var root = returnInstruction.Arguments.Single().GetRootWriteLocation();
        var constant = Assert.IsAssignableFrom<IConstantInstruction>(root);

        Assert.Equal(10d, Convert.ToDouble(constant.Value));
    }

    [Fact]
    public void Inliner_ShouldInlineCallSiteInsideALoop()
    {
        var entry = ParseLowerAndOptimize(@"
            local function inc(x)
                return x + 1
            end
            local s = 0
            local t = {}
            for i = 1, t[1] do
                s = inc(s)
            end
            return s
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        Assert.DoesNotContain(allInstructions, i => i is CallInstruction);
        Assert.Contains(allInstructions, i => i is NumericForLoopInstruction);
    }

    [Fact]
    public void Inliner_ShouldInlineCalleeWithALoop()
    {
        var entry = ParseLowerAndOptimize(@"
            local function sum(n)
                local s = 0
                for i = 1, n do
                    s = s + i
                end
                return s
            end
            local r = sum(10)
            return r
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        Assert.DoesNotContain(allInstructions, i => i is CallInstruction);
        Assert.Contains(allInstructions, i => i is NumericForLoopInstruction);
    }

    [Fact]
    public void Inliner_ShouldNotInlineWhenCalleeExceedsTheCostModel()
    {
        // 30 non-foldable assignments chained on the parameter push the callee
        // past the instruction-count gate of the cost model, so the call must
        // survive (constants would fold away before the inliner runs).
        var chain = string.Join(" ", Enumerable.Range(1, 30).Select(i => $"a = a + {i}"));
        var entry = ParseLowerAndOptimize($@"
            local function big(n)
                local a = n
                {chain}
                return a
            end
            local r = big(1)
            return r
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        Assert.Contains(allInstructions, i => i is CallInstruction);
    }

    [Fact]
    public void Inliner_ShouldNotInlineACalleeThatIsNotLocal()
    {
        var entry = ParseLowerAndOptimize(@"
            local t = {}
            t.f = function(x)
                return x + 1
            end
            return t.f(1)
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        Assert.Contains(allInstructions, i => i is CallInstruction);
    }

    [Fact]
    public void Inliner_ShouldNotInlineVariadicTailCalls()
    {
        var entry = ParseLowerAndOptimize(@"
            local function f()
                return 1
            end
            return f()
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        Assert.Contains(allInstructions, i => i is CallInstruction { SetsVariadic: true });
    }
}