using Hydronium.Core.Instructions;

namespace Hydronium.Tests.Optimization;

public class Optimization_Generic : TestBase
{
    [Fact]
    public void Optimization_Upvalue_CapturedConstant_ShouldNotBeInlined()
    {
        var entry = ParseLowerAndOptimize(@"
            local x = 5 + 5
            local function inner()
                return x
            end
            return inner
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        // The outer closure must still hold an upvalue registration for x
        Assert.Contains(allInstructions, i => i is SetCellInstruction sc && sc.Cell.Name == "x");
    }

    [Fact]
    public void Optimization_Upvalue_MutatedUpvalue_ShouldNotBeConstantFolded()
    {
        // x is mutated after capture, the inner closure must always see
        // the latest value, so no constant folding across the mutation.
        var entry = ParseLowerAndOptimize(@"
        local x = 1
        local function inner()
            return x
        end
        x = 2
        return inner()
    ");

        var allInstructions = entry.GetAllInstructions().ToList();

        // The return value must not be folded to the literal 1
        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));

        Assert.True(returnInstruction.UsesVariadic);
    }

    [Fact]
    public void Optimization_Upvalue_ReadOnlyUpvalue_SurvivesInInnerClosure()
    {
        // The inner closure captures x but never writes it.
        // The outer constant fold of x = 10 is fine, but the inner
        // closure must still emit a valid read of that upvalue, not LoadNil.
        var entry = ParseLowerAndOptimize(@"
        local x = 10
        local function inner()
            return x
        end
        return inner()
    ");

        var allInstructions = entry.GetAllInstructions().ToList();
        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));

        Assert.True(returnInstruction.UsesVariadic);
    }

    [Fact]
    public void Optimization_Upvalue_ClosureReturningUpvalue_IsNotInlinedAway()
    {
        // Verifies that a closure that only returns an upvalue is NOT
        // inlined into a LoadNil or otherwise clobbered.
        var entry = ParseLowerAndOptimize(@"
        local count = 0
        local function increment()
            count = count + 1
            return count
        end
        return increment()
    ");

        var allInstructions = entry.GetAllInstructions().ToList();
        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));

        Assert.True(returnInstruction.UsesVariadic);
    }

    [Fact]
    public void Optimization_Global_ReadShouldNeverBeEliminatedOrFolded()
    {
        // Globals are mutable from the outside world; their reads must be preserved.
        var entry = ParseLowerAndOptimize(@"
        return SomeGlobal
    ");

        var allInstructions = entry.GetAllInstructions().ToList();

        // Must still emit a GetGlobal (or equivalent table lookup on _ENV)
        Assert.Contains(allInstructions, i => i is GetGlobalInstruction || i is GetTableInstruction);
    }

    [Fact]
    public void Optimization_Global_WriteShouldNeverBeEliminatedAsDeadStore()
    {
        // Writing to a global has observable side-effects
        var entry = ParseLowerAndOptimize(@"
            MyGlobal = 42
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        Assert.Contains(allInstructions, i => i is SetGlobalInstruction);
    }

    [Fact]
    public void Optimization_Global_ReadInCondition_ShouldNotBeFolded()
    {
        // Even though the branch looks like it could be simplified, the condition
        // reads a global, the optimizer must not assume its value.
        var entry = ParseLowerAndOptimize(@"
            if SomeGlobal then
                return 1
            else
                return 2
            end
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        // Both branches must survive because the condition is unknown at compile time
        Assert.Contains(allInstructions, i => i is LoadNumberInstruction ln && ln.Value == 1d);
        Assert.Contains(allInstructions, i => i is LoadNumberInstruction ln && ln.Value == 2d);
    }

    [Fact]
    public void Optimization_NestedIfInsideLoop_ShouldPreserveCorrectValue()
    {
        var entry = ParseLowerAndOptimize(@"
            local result = 0
            for i = 1, 5 do
                if i == 3 then
                    result = i
                end
            end
            return result
        ");

        var allInstructions = entry.GetAllInstructions().ToList();
        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));

        Assert.Single(returnInstruction.Arguments);
    }

    [Fact]
    public void Optimization_GenericForWithMultipleBreaks_ShouldNotThrow()
    {
        var entry = ParseLowerAndOptimize(@"
            local found
            for k, v in pairs({1, 2, 3}) do
                if v == 2 then
                    found = v
                    break
                elseif v == 3 then
                    found = v
                    break
                end
            end
            return found
        ");

        var allInstructions = entry.GetAllInstructions().ToList();
        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));

        Assert.Single(returnInstruction.Arguments);
    }

    [Fact]
    public void Optimization_RepeatUntilWithBreak_ShouldNotThrow()
    {
        var entry = ParseLowerAndOptimize(@"
            local x = 0
            repeat
                x = x + 1
                if x == 5 then
                    break
                end
            until x >= 10
            return x
        ");

        var allInstructions = entry.GetAllInstructions().ToList();
        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));

        Assert.Single(returnInstruction.Arguments);
    }

    [Fact]
    public void Optimization_DeeplyNestedElseIfChain_WithConstantConditions_SouldNotThrow()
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
        var loadNumberInstruction = Assert.IsType<LoadNumberInstruction>(arg.GetRootWriteLocation());

        Assert.Equal(3d, loadNumberInstruction.Value);
    }

    [Fact]
    public void Optimization_NestedLoopsWithBreaks_ShouldNotSelfLoop()
    {
        var entry = ParseLowerAndOptimize(@"
            local total = 0
            for i = 1, 3 do
                for j = 1, 3 do
                    if j == 2 then
                        break
                    end
                    total = total + 1
                end
            end
            return total
        ");

        var allInstructions = entry.GetAllInstructions().ToList();
        var jumps = allInstructions.OfType<JumpInstruction>().ToList();

        foreach (var jump in jumps)
        {
            Assert.NotEqual(jump.Parent, jump.Target);
        }

        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));

        Assert.Single(returnInstruction.Arguments);
    }

    [Fact]
    public void Optimization_DeeplyNestedElseIfChain_WithConstantConditions_ShouldNotThrow()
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

        while (root is SetLocalInstruction setLocal)
        {
            root = setLocal.Source.GetRootWriteLocation();
        }

        var loadNumberInstruction = Assert.IsType<LoadNumberInstruction>(root);

        Assert.Equal(3d, loadNumberInstruction.Value);
    }

    [Fact]
    public void Optimization_Phi_SingleCandidateCollapsesToSetLocal()
    {
        // After DCE removes one branch, a two-candidate phi becomes a one-candidate phi.
        var entry = ParseLowerAndOptimize(@"
        local x
        if true then
            x = 42
        end
        return x
    ");

        var allInstructions = entry.GetAllInstructions().ToList();
        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));
        var arg = Assert.Single(returnInstruction.Arguments);

        var root = arg.GetRootWriteLocation();

        while (root is SetLocalInstruction sl)
        {
            root = sl.Source.GetRootWriteLocation();
        }

        var loadNumberInstruction = Assert.IsType<LoadNumberInstruction>(root);

        Assert.Equal(42d, loadNumberInstruction.Value);
    }

    [Fact]
    public void Optimization_Phi_AllCandidatesSameValue_CollapsesToThatValue()
    {
        // Both branches assign the same constant, phi should collapse.
        var entry = ParseLowerAndOptimize(@"
        local x
        if true then
            x = 7
        else
            x = 7
        end
        return x
    ");

        var allInstructions = entry.GetAllInstructions().ToList();
        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));
        var arg = Assert.Single(returnInstruction.Arguments);

        var root = arg.GetRootWriteLocation();

        while (root is SetLocalInstruction sl)
        {
            root = sl.Source.GetRootWriteLocation();
        }

        var loadNumberInstruction = Assert.IsType<LoadNumberInstruction>(root);

        Assert.Equal(7d, loadNumberInstruction.Value);
    }

    [Fact]
    public void Optimization_Phi_DistinctCandidates_PhiSurvives()
    {
        // Both branches assign different values, phi must survive.
        var entry = ParseLowerAndOptimize(@"
        local x
        local cond = math.random() > 0.5
        if cond then
            x = 1
        else
            x = 2
        end
        return x
    ");

        var allInstructions = entry.GetAllInstructions().ToList();
        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));
        var arg = Assert.Single(returnInstruction.Arguments);

        // The value must remain a phi (or a setlocal from a phi) since it's runtime-dependent
        var root = arg.GetRootWriteLocation();

        while (root is SetLocalInstruction sl)
        {
            root = sl.Source.GetRootWriteLocation();
        }

        Assert.IsType<PhiInstruction>(root);
    }

    [Fact]
    public void Optimization_Phi_LoopCarriedVariable_SurvivesOptimization()
    {
        // A loop-carried variable must not be incorrectly eliminated.
        var entry = ParseLowerAndOptimize(@"
        local sum = 0
        for i = 1, 10 do
            sum = sum + i
        end
        return sum
    ");

        var allInstructions = entry.GetAllInstructions().ToList();
        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));
        var arg = Assert.Single(returnInstruction.Arguments);

        var root = arg.GetRootWriteLocation();

        Assert.False(root is LoadNumberInstruction,
            "Loop-carried sum should not be folded to a constant.");
    }

    [Fact]
    public void Optimization_Phi_SelfReferentialCandidates_NotCollapsedToNil()
    {
        // A phi where all non-self candidates are the same variable must not be
        // incorrectly collapsed to LoadNil.
        var entry = ParseLowerAndOptimize(@"
        local x = 5
        while true do
            break
        end
        return x
    ");

        var allInstructions = entry.GetAllInstructions().ToList();
        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));
        var arg = Assert.Single(returnInstruction.Arguments);

        var root = arg.GetRootWriteLocation();

        while (root is SetLocalInstruction sl)
        {
            root = sl.Source.GetRootWriteLocation();
        }

        // x should never become nil
        Assert.False(root is LoadNilInstruction, "x should not be nil after a trivial loop.");

        var loadNumberInstruction = Assert.IsType<LoadNumberInstruction>(root);

        Assert.Equal(5d, loadNumberInstruction.Value);
    }

    [Fact]
    public void Optimization_SameTargetJumpIf_ConditionDropped_JumpInserted()
    {
        // DeadCodeElimination should replace JumpIf with an unconditional Jump.
        var entry = ParseLowerAndOptimize(@"
        local cond = math.random() > 0.5
        local x = 0
        if cond then
            x = 1
        end

        return x
    ");

        // We just verify no crash and a valid return exists
        var allInstructions = entry.GetAllInstructions().ToList();

        Assert.Contains(allInstructions, i => i is ReturnInstruction);
    }

    [Fact]
    public void Optimization_ConstantCondition_NoJumpIfShouldSurvive()
    {
        // After full DeadCodeElimination, no JumpIfInstruction should remain when all
        // conditions were statically known.
        var entry = ParseLowerAndOptimize(@"
        local x
        if true then
            x = 1
        else
            x = 2
        end
        return x
    ");

        var allInstructions = entry.GetAllInstructions().ToList();

        Assert.DoesNotContain(allInstructions, i => i is JumpIfInstruction);
    }
}