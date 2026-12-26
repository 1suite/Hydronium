using Hydronium.Core;
using Hydronium.Core.Instructions;

namespace Hydronium.Tests.Optimization;

public class Optimization_DeadCodeElimination : TestBase
{
    // Fuzzer finding: pruning a dead branch deleted an assignment that a phi candidate keyed to a
    // surviving edge still named, so the candidate was left without a definition.
    [Fact]
    public void Optimization_DeadCodeElimination_ShouldKeepDefinitionsReadOnSurvivingEdges()
    {
        var _ = ParseLowerAndOptimize("""
            local l0 = 3
            if l0 > l0 then
                l0 ..= "x"
                while v2 < 3 do
                end
            end
            repeat
                if v13 > v13 then
                    if l0 ~= nil then
                    end
                end
            until v13 >= 3
            """);
    }

    // Bug found by @daily3014
    [Fact]
    public void Optimization_DeadCodeElimination_ShouldNotThrow_WithNumericLoopAsTerminator()
    {
        // We don't expect to throw
        var _ = ParseLowerAndOptimize(@"
            if false and false == 0/0 then --// Generates BIN[false && BIN[false == 0/0]]. Fails when equality is folded.
                return
            end

            for _ = _, _ do
                return --// need an explicit terminator here, like return or break
            end
        ");
    }

    // Bug found by @daily3014
    [Fact]
    public void Optimization_DeadCodeElimination_ShouldNotThrow_WithGenericLoopAsTerminator()
    {
        // We don't expect to throw
        var _ = ParseLowerAndOptimize(@"
            if false == 0/0 then
                return
            end

            for _ in _ do
                return --// need an explicit terminator here, like return or break
            end
        ");
    }

    // Not buggy, but we still add this as a matter of precaution.
    [Fact]
    public void Optimization_DeadCodeElimination_ShouldNotThrow_WithWhileLoopAsTerminator()
    {
        // We don't expect to throw
        var _ = ParseLowerAndOptimize(@"
            if false == 0/0 then
                return
            end

            while _ do
                --return --// need an explicit terminator here, like return or break
            end
        ");
    }

    // same here
    [Fact]
    public void Optimization_DeadCodeElimination_ShouldNotThrow_WithJumpIfAsTerminator() // JumpIf is actually being inside the while loop
    {
        // We don't expect to throw
        var _ = ParseLowerAndOptimize(@"
            while _ do
                if false == 0/0 then
                    return
                end

                --// JumpIf here
            end
        ");
    }

    [Fact]
    public void Optimization_DeadCodeElimination_ShouldRemoveUnreachableBranches()
    {
        var entry = ParseLowerAndOptimize(@"
            if true then
                return 1
            else
                return 0
            end
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        // The false branch should be entirely eradicated
        Assert.DoesNotContain(allInstructions, i => i is LoadNumberInstruction ln && ln.Value == 0d);

        // We should return directly to the truthy path
        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));
        var arg = Assert.Single(returnInstruction.Arguments);
        var loadNumberInstruction = Assert.IsType<LoadNumberInstruction>(arg.GetRootWriteLocation());

        Assert.Equal(1d, loadNumberInstruction.Value);
    }

    [Fact]
    public void Optimization_DeadCodeElimination_KnownBlockWithPhiNodes_ShouldNotBeSpliced()
    {
        // `until false` makes the loop header the known block of the `break` branch. Splicing
        // it into the branch would leave its phis without candidates for the merged block.
        var entry = ParseLowerAndOptimize(@"
            local i = 0
            repeat
                i = i + 1
                if i == 3 then
                    break
                end
            until false
            return i
        ");

        foreach (var block in entry.AssociatedClosure.Blocks)
        {
            foreach (var phi in block.Instructions.OfType<PhiInstruction>())
            {
                Assert.NotEmpty(phi.Candidates);
                Assert.All(phi.Candidates, candidate => Assert.Contains(candidate.Predecessor, block.Predecessors));
            }
        }
    }

    [Fact]
    public void Optimization_DeadCodeElimination_SharedKnownBlockPredecessorPreserved()
    {
        var entry = ParseLowerAndOptimize(@"
            local function target()
                return 99
            end

            if true then
                return target()
            end

            if true then
                return target()
            end

            return 0
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        Assert.DoesNotContain(allInstructions, i => i is LoadNumberInstruction ln && ln.Value == 0d);
    }

    [Fact]
    public void Optimization_DeadCodeElimination_ShouldNotLeaveEmptyKnownBlockBehind()
    {
        var entry = ParseLowerAndOptimize(@"
            if 10 > 5 then
                return 1
            end
            return 0
        ");

        var closure = entry.AssociatedClosure;

        // No block should be empty and lack a terminator while still being registered.
        foreach (var block in closure.Blocks)
        {
            var isEmptyHusk = block.Instructions.Count == 0 && block.Terminator is null;

            Assert.False(
                isEmptyHusk,
                "Found an orphaned empty block with no terminator still registered in the closure.");
        }

        var allInstructions = entry.GetAllInstructions().ToList();

        Assert.DoesNotContain(allInstructions, i => i is LoadNumberInstruction ln && ln.Value == 0d);

        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));
        var arg = Assert.Single(returnInstruction.Arguments);
        var loadNumberInstruction = Assert.IsType<LoadNumberInstruction>(arg.GetRootWriteLocation());

        Assert.Equal(1d, loadNumberInstruction.Value);
    }

    [Fact]
    public void Optimization_DeadCodeElimination_KnownBlockShouldNotBeReachable()
    {
        var entry = ParseLowerAndOptimize(@"
            if 1 == 1 then
                return 42
            end
            return 0
        ");

        var closure = entry.AssociatedClosure;

        var visited = new HashSet<BasicBlock>();
        var queue = new Queue<BasicBlock>();

        queue.Enqueue(entry);

        while (queue.Count > 0)
        {
            var block = queue.Dequeue();

            if (!visited.Add(block))
            {
                continue;
            }

            Assert.Contains(block, closure.Blocks);

            foreach (var successor in block.Successors)
            {
                queue.Enqueue(successor);
            }
        }
    }

    [Fact]
    public void Optimization_DeadCodeElimination_ElseIfChain_AllFalseUntilElse_ShouldReturnElseBranch()
    {
        var entry = ParseLowerAndOptimize(@"
        local x
        if false then
            x = 1
        elseif false then
            x = 2
        elseif false then
            x = 3
        else
            x = 4
        end
        return x
    ");

        var allInstructions = entry.GetAllInstructions().ToList();

        Assert.DoesNotContain(allInstructions, i => i is LoadNumberInstruction ln && ln.Value == 1d);
        Assert.DoesNotContain(allInstructions, i => i is LoadNumberInstruction ln && ln.Value == 2d);
        Assert.DoesNotContain(allInstructions, i => i is LoadNumberInstruction ln && ln.Value == 3d);

        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));
        var arg = Assert.Single(returnInstruction.Arguments);
        var root = arg.GetRootWriteLocation();

        while (root is SetLocalInstruction sl)
        {
            root = sl.Source.GetRootWriteLocation();
        }

        var loadNumberInstruction = Assert.IsType<LoadNumberInstruction>(root);

        Assert.Equal(4d, loadNumberInstruction.Value);
    }

    [Fact]
    public void Optimization_DeadCodeElimination_ElseIfChain_TrueInMiddle_ShouldReturnThatBranch()
    {
        var entry = ParseLowerAndOptimize(@"
        local x
        if false then
            x = 1
        elseif false then
            x = 2
        elseif true then
            x = 3
        else
            x = 4
        end
        return x
    ");

        var allInstructions = entry.GetAllInstructions().ToList();

        Assert.DoesNotContain(allInstructions, i => i is LoadNumberInstruction ln && ln.Value == 1d);
        Assert.DoesNotContain(allInstructions, i => i is LoadNumberInstruction ln && ln.Value == 2d);
        Assert.DoesNotContain(allInstructions, i => i is LoadNumberInstruction ln && ln.Value == 4d);

        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));
        var arg = Assert.Single(returnInstruction.Arguments);
        var root = arg.GetRootWriteLocation();

        while (root is SetLocalInstruction sl)
        {
            root = sl.Source.GetRootWriteLocation();
        }

        var loadNumberInstruction = Assert.IsType<LoadNumberInstruction>(root);

        Assert.Equal(3d, loadNumberInstruction.Value);
    }

    [Fact]
    public void Optimization_DeadCodeElimination_ElseIfChain_LongChain_ShouldFullyFoldInOnePass()
    {
        var entry = ParseLowerAndOptimize(@"
        local x
        if false then x = 1
        elseif false then x = 2
        elseif false then x = 3
        elseif false then x = 4
        elseif false then x = 5
        elseif true  then x = 6
        else               x = 7
        end
        return x
    ");

        var allInstructions = entry.GetAllInstructions().ToList();

        for (double dead = 1; dead <= 5; dead++)
        {
            Assert.DoesNotContain(allInstructions, i => i is LoadNumberInstruction ln && ln.Value == dead);
        }

        Assert.DoesNotContain(allInstructions, i => i is LoadNumberInstruction ln && ln.Value == 7d);

        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));
        var arg = Assert.Single(returnInstruction.Arguments);
        var root = arg.GetRootWriteLocation();

        while (root is SetLocalInstruction sl)
        {
            root = sl.Source.GetRootWriteLocation();
        }

        var loadNumberInstruction = Assert.IsType<LoadNumberInstruction>(root);

        Assert.Equal(6d, loadNumberInstruction.Value);
    }


    // Regression guard for the phi candidates of the edge a branch removal leaves alone: the
    // dead branch keeps its own edges to the blocks it still reaches, so those candidates must
    // survive. `SsaDestructor` looks a candidate up per predecessor and throws when one is gone.
    [Theory]
    [InlineData(@"
        local a = 0
        local i = 0
        while i < 3 do
            i = i + 1
            if true then
                a = a + i
            else
                a = a - i
            end
        end
        return a
    ")]
    [InlineData(@"
        local a = 0
        for i = 1, 3 do
            if true then
                a = a + i
            else
                a = a - i
            end
        end
        return a
    ")]
    [InlineData(@"
        local a = 0
        local i = 0
        repeat
            i = i + 1
            if true then
                a = a + i
            else
                a = a - i
            end
        until i > 3
        return a
    ")]
    [InlineData(@"
        local i = 0
        repeat
            i = i + 1
            if i > 3 then
                break
            end
        until false
        return i
    ")]
    public void Optimization_DeadCodeElimination_ShouldKeepEveryPhiCandidateOfALiveEdge(string source)
    {
        var entry = ParseLowerAndOptimize(source);

        foreach (var closure in GetAllClosures(entry.AssociatedClosure))
        {
            foreach (var block in closure.Blocks)
            {
                foreach (var phi in block.Instructions.OfType<PhiInstruction>())
                {
                    Assert.All(
                        block.Predecessors,
                        predecessor => Assert.Contains(
                            phi.Candidates,
                            candidate => candidate.Predecessor == predecessor)
                    );
                    Assert.All(
                        phi.Candidates,
                        candidate => Assert.Contains(candidate.Predecessor, block.Predecessors)
                    );
                }
            }
        }
    }


    private static IEnumerable<Closure> GetAllClosures(Closure root)
    {
        var visited = new HashSet<Closure>();
        var queue = new Queue<Closure>();

        queue.Enqueue(root);

        while (queue.Count > 0)
        {
            var closure = queue.Dequeue();

            if (!visited.Add(closure))
            {
                continue;
            }

            yield return closure;

            foreach (var nested in closure.NestedClosures)
            {
                queue.Enqueue(nested);
            }
        }
    }
}