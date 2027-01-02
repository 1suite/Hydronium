using Hydronium.Core.Instructions;
using Hydronium.Core.Ssa;

namespace Hydronium.Tests.LuauFrontend;

public class LuauFrontend_ControlFlowTests : TestBase
{
    [Fact]
    public void Lower_DoStatement_LocalDeclaredInside_ShouldNotLeakOutsideStatement()
    {
        var entry = ParseAndLower(@"
            do
                local scoped = 1
            end
            print(scoped)
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        var callInstruction = Assert.IsType<CallInstruction>(
            allInstructions.Single(i => i is CallInstruction)
        );

        var argument = Assert.Single(callInstruction.Arguments);
        var getGlobalInstruction = Assert.IsType<GetGlobalInstruction>(argument.GetWriteLocation());

        Assert.Equal("scoped", getGlobalInstruction.Global);
    }

    [Fact]
    public void Lower_DoStatement_ShouldCreateSeparateBodyBlock()
    {
        var entry = ParseAndLower(@"
            do
                local value = 'inner'
            end
        ");

        var jumpInstruction = Assert.IsType<JumpInstruction>(entry.Terminator);
        var bodyBlock = jumpInstruction.Target;

        Assert.Contains(bodyBlock.Instructions, i => i is LoadStringInstruction);
        Assert.IsType<JumpInstruction>(bodyBlock.Terminator);
    }

    [Fact]
    public void Lower_IfStatement_WithElseIfChain_ShouldLinkFalsyBranchesInOrder()
    {
        var entry = ParseAndLower(@"
            if a then
                local branch = 1
            elseif b then
                local branch = 2
            elseif c then
                local branch = 3
            else
                local branch = 4
            end
        ");

        var allInstructions = entry.GetAllInstructions().ToList();
        var jumpIfs = allInstructions.OfType<JumpIfInstruction>().ToList();

        Assert.Equal(3, jumpIfs.Count);

        Assert.Equal("a", Assert.IsType<GetGlobalInstruction>(jumpIfs[0].Condition.GetWriteLocation()).Global);
        Assert.Equal("b", Assert.IsType<GetGlobalInstruction>(jumpIfs[1].Condition.GetWriteLocation()).Global);
        Assert.Equal("c", Assert.IsType<GetGlobalInstruction>(jumpIfs[2].Condition.GetWriteLocation()).Global);

        Assert.Equal(
            1d,
            Assert.IsType<LoadNumberInstruction>(jumpIfs[0].TruthyTarget.Instructions.First(i => i is LoadNumberInstruction)).Value);
        Assert.Equal(
            2d,
            Assert.IsType<LoadNumberInstruction>(jumpIfs[1].TruthyTarget.Instructions.First(i => i is LoadNumberInstruction)).Value);
        Assert.Equal(
            3d,
            Assert.IsType<LoadNumberInstruction>(jumpIfs[2].TruthyTarget.Instructions.First(i => i is LoadNumberInstruction)).Value);
        Assert.Equal(
            4d,
            Assert.IsType<LoadNumberInstruction>(jumpIfs[2].FalsyTarget.Instructions.First(i => i is LoadNumberInstruction)).Value);

        Assert.Equal(jumpIfs[1].Parent, jumpIfs[0].FalsyTarget);
        Assert.Equal(jumpIfs[2].Parent, jumpIfs[1].FalsyTarget);
    }

    [Fact]
    public void Lower_IfStatement_LocalDeclaredInThen_ShouldNotLeakOutsideStatement()
    {
        var entry = ParseAndLower(@"
            if cond then
                local scoped = 1
            end
            print(scoped)
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        var callInstruction = Assert.IsType<CallInstruction>(allInstructions.Single(i => i is CallInstruction));
        var argument = Assert.Single(callInstruction.Arguments);
        var getGlobalInstruction = Assert.IsType<GetGlobalInstruction>(argument.GetWriteLocation());

        Assert.Equal("scoped", getGlobalInstruction.Global);
    }

    [Fact]
    public void Lower_IfStatement_LocalDeclaredInThen_ShouldNotBeVisibleInElseIfCondition()
    {
        var entry = ParseAndLower(@"
            if cond then
                local scoped = true
            elseif scoped then
                x = 1
            end
        ");

        var allInstructions = entry.GetAllInstructions().ToList();
        var jumpIfs = allInstructions.OfType<JumpIfInstruction>().ToList();

        Assert.Equal(2, jumpIfs.Count);

        var elseIfCondWrite = jumpIfs[1].Condition.GetWriteLocation();
        var getGlobal = Assert.IsType<GetGlobalInstruction>(elseIfCondWrite);

        Assert.Equal("scoped", getGlobal.Global);
    }

    [Fact]
    public void Lower_IfStatement_LocalDeclaredInOuterScope_ShouldBeOverwrittenInInnerScope()
    {
        var entry = ParseAndLower(@"
            local unscoped = 'outer'
            if cond then
                unscoped = 'inner'
            end
            print(unscoped)
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        var firstLoad = Assert.IsType<LoadStringInstruction>(entry.Instructions.First());
        var oldVariable = firstLoad.Destination;

        var jumpIf = Assert.IsType<JumpIfInstruction>(entry.Terminator);
        var thenBlock = jumpIf.TruthyTarget;

        var innerLoad = Assert.IsType<LoadStringInstruction>(
            thenBlock.Instructions.Single(i => i is LoadStringInstruction));

        var setLocal = Assert.IsType<SetLocalInstruction>(
            thenBlock.Instructions.Single(i => i is SetLocalInstruction));

        var phiInstruction = Assert.IsType<PhiInstruction>(
            allInstructions.Single(i => i is PhiInstruction));

        Assert.Equal("unscoped", phiInstruction.Destination.Name);
        Assert.Equal(2, phiInstruction.Candidates.Count);
        Assert.All(phiInstruction.Candidates, c => Assert.Equal("unscoped", c.Value.Name));

        var call = Assert.IsType<CallInstruction>(
            allInstructions.Single(i => i is CallInstruction));

        var arg = Assert.Single(call.Arguments);

        Assert.Equal(phiInstruction.Destination, GetUnderlyingVariable(arg));
    }

    [Fact]
    public void Lower_IfStatement_WithElseIfElseAndLocalOverwrite_ShouldEmitPhiWithAllBranchValues()
    {
        var entry = ParseAndLower(@"
local value = 0
if a then
    value = 1
elseif b then
    value = 2
else
    value = 3
end
print(value)
");
        var allInstructions = entry.GetAllInstructions().ToList();

        var phi = Assert.IsType<PhiInstruction>(allInstructions.Single(i => i is PhiInstruction));

        Assert.Equal("value", phi.Destination.Name);
        Assert.Equal(3, phi.Candidates.Count);

        var mergedValues = phi.Candidates
            .Select(c => Assert.IsType<SetLocalInstruction>(c.Value.GetWriteLocation()).Source)
            .Select(s => Assert.IsType<LoadNumberInstruction>(s.GetWriteLocation()).Value)
            .OrderBy(v => v)
            .ToList();

        Assert.Equal([1d, 2d, 3d], mergedValues);

        var call = Assert.IsType<CallInstruction>(allInstructions.Single(i => i is CallInstruction));
        var arg = Assert.Single(call.Arguments);

        Assert.Equal(phi.Destination, GetUnderlyingVariable(arg));
    }

    [Fact]
    public void Lower_IfStatement_NestedOverwrite_ShouldEmitOuterPhiForOuterMerge()
    {
        var entry = ParseAndLower(@"
local value = 0
if a then
    if b then
        value = 1
    end
end
print(value)
");
        var allInstructions = entry.GetAllInstructions().ToList();

        var phis = allInstructions.OfType<PhiInstruction>().ToList();

        var call = Assert.IsType<CallInstruction>(allInstructions.Single(i => i is CallInstruction));
        var arg = Assert.Single(call.Arguments);
        var outerPhi = Assert.IsType<PhiInstruction>(GetUnderlyingVariable(arg).GetWriteLocation());

        Assert.Equal("value", outerPhi.Destination.Name);
        Assert.Equal(2, outerPhi.Candidates.Count);
    }

    [Fact]
    public void Lower_ReturnStatement_Empty_ShouldEmitReturnWithoutValues()
    {
        var entry = ParseAndLower("return");

        var ret = Assert.IsType<ReturnInstruction>(entry.Instructions.Single());

        Assert.Empty(ret.Arguments);
        Assert.False(ret.UsesVariadic);
    }

    [Fact]
    public void Lower_ReturnStatement_FixedValues_ShouldEmitReturnWithArguments()
    {
        var entry = ParseAndLower("return 1, 2");

        var ret = Assert.IsType<ReturnInstruction>(entry.Instructions.Last());

        Assert.False(ret.UsesVariadic);
        Assert.Equal(2, ret.Arguments.Count);

        Assert.Equal(1d, Assert.IsType<LoadNumberInstruction>(ret.Arguments[0].GetWriteLocation()).Value);
        Assert.Equal(2d, Assert.IsType<LoadNumberInstruction>(ret.Arguments[1].GetWriteLocation()).Value);
    }

    [Fact]
    public void Lower_ReturnStatement_TailFunctionCall_ShouldUseVariadicReturn()
    {
        var entry = ParseAndLower("return f()");
        var allInstructions = entry.GetAllInstructions().ToList();

        var call = Assert.IsType<CallInstruction>(allInstructions.Single(i => i is CallInstruction));
        var ret = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));

        Assert.True(call.SetsVariadic);
        Assert.True(ret.UsesVariadic);
        Assert.Empty(ret.Arguments);
    }

    [Fact]
    public void Lower_ReturnStatement_WithPrefixAndTailFunctionCall_ShouldPreservePrefixAndUseVariadicReturn()
    {
        var entry = ParseAndLower("return a, f()");
        var allInstructions = entry.GetAllInstructions().ToList();

        var call = Assert.IsType<CallInstruction>(allInstructions.Single(i => i is CallInstruction));
        var ret = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));

        Assert.True(call.SetsVariadic);
        Assert.True(ret.UsesVariadic);
        Assert.Single(ret.Arguments);
        Assert.IsType<GetGlobalInstruction>(ret.Arguments[0].GetWriteLocation());
    }

    [Fact]
    public void Lower_ReturnStatement_NonTailFunctionCall_ShouldNotUseVariadicReturn()
    {
        var entry = ParseAndLower("return f(), a");
        var allInstructions = entry.GetAllInstructions().ToList();

        var call = Assert.IsType<CallInstruction>(allInstructions.Single(i => i is CallInstruction));
        var ret = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));

        Assert.False(call.SetsVariadic);
        Assert.False(ret.UsesVariadic);
        Assert.Equal(2, ret.Arguments.Count);
    }

    [Fact]
    public void Lower_LocalFunctionDeclaration_ShouldCreateClosureAndNotLeakToOuterScope()
    {
        var entry = ParseAndLower(@"
            local function m()
                local x = 1;
            end
            print(m)
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        var closureLoad = allInstructions.OfType<SetLocalInstruction>().First();

        Assert.Equal("m", closureLoad.Destination.Name);

        var parentLoads = entry.Instructions.OfType<LoadNumberInstruction>().ToList();

        Assert.Empty(parentLoads);
    }

    [Fact]
    public void Lower_RepeatStatement_LocalDeclaredInsideBody_ShouldBeVisibleInUntilCondition()
    {
        var entry = ParseAndLower(@"
            repeat
                local scoped = true
            until scoped
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        var jumpIfInstruction = Assert.IsType<JumpIfInstruction>(allInstructions.Single(i => i is JumpIfInstruction));

        var setLocalInstruction = Assert.IsType<SetLocalInstruction>(jumpIfInstruction.Condition.GetWriteLocation());

        Assert.Equal("scoped", setLocalInstruction.Source.Name);
        Assert.IsType<LoadBooleanInstruction>(setLocalInstruction.Source.GetRootWriteLocation());
    }

    [Fact]
    public void Lower_RepeatStatement_LocalDeclaredInsideBody_ShouldNotLeakPastUntilStatement()
    {
        var entry = ParseAndLower(@"
        repeat
            local scoped = 1
        until true
        print(scoped)
        ");
        var allInstructions = entry.GetAllInstructions().ToList();

        var callInstruction = Assert.IsType<CallInstruction>(allInstructions.Single(i => i is CallInstruction));
        var argument = Assert.Single(callInstruction.Arguments);

        // Since the local dies after the repeat, it should be treated as a global.
        var getGlobalInstruction = Assert.IsType<GetGlobalInstruction>(argument.GetWriteLocation());

        Assert.Equal("scoped", getGlobalInstruction.Global);
    }

    [Fact]
    public void Lower_WhileStatement_ShouldCreateLoopStructuresAndEvaluateConditionFirst()
    {
        // Just ensuring proper loop logic here
        var entry = ParseAndLower(@"
            while true do
                local x = 1
            end
        ");
        var allInstructions = entry.GetAllInstructions().ToList();

        var headerJump = Assert.IsType<JumpInstruction>(entry.Terminator);
        var headerBlock = headerJump.Target;

        var jumpIf = Assert.IsType<JumpIfInstruction>(headerBlock.Terminator);

        Assert.IsType<LoadBooleanInstruction>(jumpIf.Condition.GetWriteLocation());

        var bodyBlock = jumpIf.TruthyTarget;

        Assert.Contains(bodyBlock.Instructions, i => i is LoadNumberInstruction);

        var bodyTerminator = Assert.IsType<JumpInstruction>(bodyBlock.Terminator);

        Assert.Equal(headerBlock, bodyTerminator.Target);
    }

    [Fact]
    public void Lower_WhileStatement_ShouldEmitLoopPhiInHeader()
    {
        var entry = ParseAndLower(@"
            local x = 0
            while cond do
                x = 1
            end
        ");

        var headerBlock = Assert.IsType<JumpInstruction>(entry.Terminator).Target;
        var phi = Assert.IsType<PhiInstruction>(headerBlock.Instructions.First());

        Assert.Equal("x", phi.Destination.Name);
        Assert.Equal(2, phi.Candidates.Count);
    }

    [Fact]
    public void Lower_WhileStatement_ConditionShouldReadPhiMergedVariable()
    {
        var entry = ParseAndLower(@"
            local x = 0
            while x < 10 do
                x = x + 1
            end
            return x
        ");

        var headerBlock = Assert.IsType<JumpInstruction>(entry.Terminator).Target;

        var phi = Assert.IsType<PhiInstruction>(headerBlock.Instructions.First());

        Assert.Equal("x", phi.Destination.Name);

        var jumpIf = Assert.IsType<JumpIfInstruction>(headerBlock.Terminator);

        var binary = Assert.IsType<BinaryInstruction>(jumpIf.Condition.GetWriteLocation());
        var lhs = GetUnderlyingVariable(binary.Left);

        Assert.Equal(phi.Destination, lhs);
    }

    [Fact]
    public void Lower_WhileStatement_BreakShouldExitLoop()
    {
        var entry = ParseAndLower(@"
            while true do
                break
            end
            return 1
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        var headerBlock = Assert.IsType<JumpInstruction>(entry.Terminator).Target;
        var jumpIf = Assert.IsType<JumpIfInstruction>(headerBlock.Terminator);
        var bodyBlock = jumpIf.TruthyTarget;
        var exitBlock = jumpIf.FalsyTarget;

        // Body should jump directly to the exit block
        var bodyJump = Assert.IsType<JumpInstruction>(bodyBlock.Terminator);

        Assert.Equal(exitBlock, bodyJump.Target);

        // The return should be reachable from the exit block.
        Assert.Contains(exitBlock.Instructions, i => i is ReturnInstruction);
    }

    [Fact]
    public void Lower_WhileStatement_ContinueShouldJumpToHeader()
    {
        var entry = ParseAndLower(@"
            local x = 0
            while x < 10 do
                x = x + 1
                continue
                x = 99
            end
            return x
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        var headerBlock = Assert.IsType<JumpInstruction>(entry.Terminator).Target;
        var jumpIfInstruction = Assert.IsType<JumpIfInstruction>(headerBlock.Terminator);
        var bodyBlock = jumpIfInstruction.TruthyTarget;

        var jumpInstruction = bodyBlock.Instructions
            .OfType<JumpInstruction>()
            .Single(j => j.Target == headerBlock);

        Assert.NotNull(jumpInstruction);


        var loadNumberInstructions = bodyBlock.Instructions.OfType<LoadNumberInstruction>().ToList();

        Assert.DoesNotContain(loadNumberInstructions, l => l.Value == 99d);
    }

    [Fact]
    public void Lower_RepeatUntil_LocalOverwriteInBody_ShouldPhiAtBodyEntry()
    {
        var entry = ParseAndLower(@"
            local x = 0
            repeat
                x = x + 1
            until x >= 10
            return x
        ");

        // The body block entry should have a phi for x merging pre-loop and back-edge.
        var bodyBlock = Assert.IsType<JumpInstruction>(entry.Terminator).Target;
        var phiInstruction = Assert.IsType<PhiInstruction>(bodyBlock.Instructions.First());

        Assert.Equal("x", phiInstruction.Destination.Name);
        Assert.Equal(2, phiInstruction.Candidates.Count);
    }

    [Fact]
    public void Lower_NestedLoops_BreakShouldOnlyExitInnerLoop()
    {
        var entry = ParseAndLower(@"
            local found = false
            for i = 1, 10 do
                for j = 1, 10 do
                    if i == j then
                        found = true
                        break
                    end
                end
            end
            return found
        ");
        var allInstructions = entry.GetAllInstructions().ToList();

        var forNumericLoopInstructions = allInstructions.OfType<NumericForLoopInstruction>().ToList();

        Assert.Equal(2, forNumericLoopInstructions.Count);

        var outerNumericForLoopInstruction = forNumericLoopInstructions.First(
            f => f.Body.GetAllInstructions().OfType<NumericForLoopInstruction>().Any());
        var innerNumericForLoopInstruction = forNumericLoopInstructions.First(f => f != outerNumericForLoopInstruction);

        var outerExitBlock = outerNumericForLoopInstruction.Exit;
        var innerExitBlock = innerNumericForLoopInstruction.Exit;

        var breakBlock = allInstructions
            .OfType<JumpInstruction>()
            .Where(jumpInstruction => jumpInstruction.Target == innerExitBlock)
            .Select(jumpInstruction => jumpInstruction.Parent)
            .FirstOrDefault(block => block.Instructions.Any(instruction => instruction is SetLocalInstruction setLocalInstruction && setLocalInstruction.Destination.Name == "found"));

        Assert.NotNull(breakBlock);
        Assert.Contains(breakBlock.Successors, breakBlockSuccessors => breakBlockSuccessors == innerExitBlock);
        Assert.DoesNotContain(breakBlock.Successors, breakBlockSuccessors => breakBlockSuccessors == outerExitBlock);
    }

    [Fact]
    public void Lower_NumericFor_CounterShouldBeReadOnlyInBody()
    {
        var entry = ParseAndLower(@"
            for i = 1, 10 do
                print(i)
            end
        ");
        var allInstructions = entry.GetAllInstructions().ToList();

        var headerBlock = Assert.IsType<JumpInstruction>(entry.Terminator).Target;
        var forLoop = Assert.IsType<NumericForLoopInstruction>(headerBlock.Terminator);

        // The counter variable defined by the for loop header.
        var counter = forLoop.Counter;

        var bodyBlock = forLoop.Body;
        var counterCopy = Assert.IsType<SetLocalInstruction>(
            bodyBlock.Instructions.First(i =>
                i is SetLocalInstruction s && s.Source == counter));

        var callInstruction = Assert.IsType<CallInstruction>(
            allInstructions.Single(i => i is CallInstruction));

        var arg = Assert.Single(callInstruction.Arguments);

        Assert.Equal(counterCopy.Destination, GetUnderlyingVariable(arg));
    }

    [Fact]
    public void Lower_DoStatement_OuterLocalOverwrittenInside_ShouldBeVisibleAfter()
    {
        var entry = ParseAndLower(@"
            local x = 1
            do
                x = 2
            end
            return x
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));
        var returnArguments = Assert.Single(returnInstruction.Arguments);

        var rootWriteLocation = returnArguments.GetRootWriteLocation();
        var loadNumberInstruction = Assert.IsType<LoadNumberInstruction>(rootWriteLocation);

        Assert.Equal(2d, loadNumberInstruction.Value);
    }

    [Fact]
    public void Lower_RepeatUntil_BreakShouldExitLoop()
    {
        var entry = ParseAndLower(@"
            local x = 0
            repeat
                x = x + 1
                if x == 5 then break end
            until x >= 10
            return x
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        var ret = Assert.IsType<ReturnInstruction>(
            allInstructions.Single(i => i is ReturnInstruction));

        var variable = GetUnderlyingVariable(
            Assert.Single(ret.Arguments));

        Assert.Equal("x", variable.Name);
    }

    [Theory]
    [InlineData(@"
        local function o()
            local e
            local m = function()
                if g then
                    local i = function()
                        local e
                        if h then
                            e = 1
                        else
                        end
                    end
                end
            end
        end
    ")]
    [InlineData(@"
        local function o()
            local value
            local middle = function()
                if g then
                    local inner = function()
                        local value
                        if h then
                            value = 1
                        else
                            value = 2
                        end
                        return value
                    end
                    return inner
                end
            end
            value = 0
            return middle, value
        end
    ")]
    public void Lower_BranchInsideAClosureShadowingALocalOfAnEnclosingOne_ShouldMergeOnlyItsOwnVariable(string source)
    {
        // The inner closure declares a local an enclosing closure also declares, so the
        // assignment inside its branch belongs to the inner closure alone. Adding that
        // name to the enclosing closures' branch merges makes them build a phi over a
        // variable they never define, which is what the verifier reports.
        var ir = ParseAndLowerIr(source);

        foreach (var closure in ir.GetAllClosures())
        {
            SsaVerifier.Verify(closure, "lowered");
        }
    }

    [Fact]
    public void Lower_ShadowedLocalInElseIf_ShouldNotLeakIntoOuterMergePhi()
    {
        var ir = ParseLowerAndOptimizeIr(@"
            local function f(o)
                local l = 162
                if o <= 2 then
                    l = 1
                elseif o > 3 then
                    local l = 9
                    print(l)
                else
                    l = 2
                end
                l = l + 1
                return l
            end
            return f
        ");

        foreach (var closure in ir.GetAllClosures())
        {
            SsaVerifier.Verify(closure, "optimized");
        }

        var emitted = new Hydronium.Emitters.Luau.LuauEmitter().Emit(ir.RootClosure);
        Assert.Contains("print(9)", emitted);
        Assert.Contains("162", emitted);
        Assert.DoesNotContain("v1 = 9", emitted);
    }

    [Fact]
    public void Lower_OuterAssignmentFollowedByShadowedLocalInBranch_ShouldMergePreShadowValue()
    {
        var ir = ParseLowerAndOptimizeIr(@"
            local function f(cond)
                local l = 10
                if cond then
                    l = 20
                    local l = 99
                    l = 100
                    print(l)
                end
                return l
            end
            return f
        ");

        foreach (var closure in ir.GetAllClosures())
        {
            SsaVerifier.Verify(closure, "optimized");
        }

        var emitted = new Hydronium.Emitters.Luau.LuauEmitter().Emit(ir.RootClosure);
        Assert.Contains("print(100)", emitted);
        Assert.Contains("20", emitted);
        Assert.DoesNotContain("= 100", emitted);
    }
}