using Hydronium.Core;
using Hydronium.Core.Instructions;

namespace Hydronium.Tests.LuauFrontend;

/// This regroups all the tests related to cell capture (upvalues) correctness,
/// specifically the "function call on the tail" / method-call / vararg fast
/// paths in local variable declarations.
public class LuauFrontend_CellTests : TestBase
{
    private static BasicBlock GetNestedClosureBlock(BasicBlock outerBlock)
    {
        var loadClosureInstruction = Assert.IsType<LoadClosureInstruction>(
            outerBlock.Instructions.Single(i => i is LoadClosureInstruction)
        );

        return loadClosureInstruction.Value.AssociatedBlock;
    }

    [Fact]
    public void Lower_LocalDeclaration_TailFunctionCall_ShouldEmitSetCell_WhenCaptured()
    {
        var block = ParseAndLower(
            """
            local x = make()
            local function inner()
                return x
            end
            """
        );

        var setCellInstruction = Assert.IsType<SetCellInstruction>(
            block.Instructions.Single(i => i is SetCellInstruction)
        );

        // The value stored into the cell must be the temporary produced by the
        // call, not an unrelated/undeclared variable.
        var callInstruction = Assert.IsType<CallInstruction>(
            block.Instructions.Single(i => i is CallInstruction)
        );

        Assert.Single(callInstruction.Destinations);
        Assert.Equal(callInstruction.Destinations[0], setCellInstruction.Value);

        // The nested closure must read the SAME cell, not mint its own
        // free-floating variable.
        var nestedBlock = GetNestedClosureBlock(block);
        var loadCellInstruction = Assert.IsType<LoadCellInstruction>(
            nestedBlock.Instructions.Single(i => i is LoadCellInstruction)
        );

        Assert.Equal(setCellInstruction.Cell, loadCellInstruction.Cell);
    }

    [Fact]
    public void Lower_LocalDeclaration_TailFunctionCall_MultipleTargets_ShouldEmitSetCell_OnlyForCapturedName()
    {
        var block = ParseAndLower(
            """
            local a, b = make()
            local function inner()
                return b
            end
            """
        );

        // Only "b" is captured, so only one SetCellInstruction should exist,
        // and it must correspond to the second call destination.
        var setCellInstruction = Assert.IsType<SetCellInstruction>(
            block.Instructions.Single(i => i is SetCellInstruction)
        );

        var callInstruction = Assert.IsType<CallInstruction>(
            block.Instructions.Single(i => i is CallInstruction)
        );

        Assert.Equal(2, callInstruction.Destinations.Count);
        Assert.Equal(callInstruction.Destinations[1], setCellInstruction.Value);

        var nestedBlock = GetNestedClosureBlock(block);
        var loadCellInstruction = Assert.IsType<LoadCellInstruction>(
            nestedBlock.Instructions.Single(i => i is LoadCellInstruction)
        );

        Assert.Equal(setCellInstruction.Cell, loadCellInstruction.Cell);
    }

    [Fact]
    public void Lower_LocalDeclaration_TailMethodCall_ShouldEmitSetCell_WhenCaptured()
    {
        var block = ParseAndLower(
            """
            local x = factory:make()
            local function inner()
                return x
            end
            """
        );

        var setCellInstruction = Assert.IsType<SetCellInstruction>(
            block.Instructions.Single(i => i is SetCellInstruction)
        );

        var nameCallInstruction = Assert.IsType<NameCallInstruction>(
            block.Instructions.Single(i => i is NameCallInstruction)
        );

        Assert.Single(nameCallInstruction.Destinations);
        Assert.Equal(nameCallInstruction.Destinations[0], setCellInstruction.Value);

        var nestedBlock = GetNestedClosureBlock(block);
        var loadCellInstruction = Assert.IsType<LoadCellInstruction>(
            nestedBlock.Instructions.Single(i => i is LoadCellInstruction)
        );

        Assert.Equal(setCellInstruction.Cell, loadCellInstruction.Cell);
    }

    [Fact]
    public void Lower_LocalDeclaration_TailVarArg_ShouldEmitSetCell_WhenCaptured()
    {
        var block = ParseAndLower(
            """
            local function outer(...)
                local a, b = ...
                local function inner()
                    return b
                end
            end
            """
        );

        var outerClosureBlock = GetNestedClosureBlock(block);

        var setCellInstruction = Assert.IsType<SetCellInstruction>(
            outerClosureBlock.Instructions.Single(i => i is SetCellInstruction)
        );

        var loadVariadicInstruction = Assert.IsType<LoadVariadicInstruction>(
            outerClosureBlock.Instructions.Single(i => i is LoadVariadicInstruction)
        );

        Assert.Equal(2, loadVariadicInstruction.Destinations.Count);
        Assert.Equal(loadVariadicInstruction.Destinations[1], setCellInstruction.Value);

        var innerClosureBlock = GetNestedClosureBlock(outerClosureBlock);
        var loadCellInstruction = Assert.IsType<LoadCellInstruction>(
            innerClosureBlock.Instructions.Single(i => i is LoadCellInstruction)
        );

        Assert.Equal(setCellInstruction.Cell, loadCellInstruction.Cell);
    }

    [Fact]
    public void Lower_LocalDeclaration_TailFunctionCall_ShouldNotEmitSetCell_WhenNotCaptured()
    {
        // Regression guard: names never referenced from a nested closure
        // should still lower to a plain SetLocal, not a cell.
        var block = ParseAndLower("local x = make()");

        Assert.DoesNotContain(block.Instructions, i => i is SetCellInstruction);
        Assert.Contains(block.Instructions, i => i is SetLocalInstruction);
    }

    [Fact]
    public void Lower_LocalDeclaration_CapturedLocalShouldEmitLoadCellInClosure()
    {
        var entry = ParseAndLower(@"
        local x = 10
        local function get()
            return x
        end
    ");

        var allInstructions = entry.GetAllInstructions().ToList();

        var loadClosureSetLocal = allInstructions
            .OfType<SetLocalInstruction>()
            .First(s => s.Destination.Name == "get");

        var closureBlock = loadClosureSetLocal.Source.GetWriteLocation();
        var closureInstructions = Assert.IsType<LoadClosureInstruction>(closureBlock).Value.AssociatedBlock
            .GetAllInstructions()
            .ToList();

        var returnInstruction = Assert.IsType<ReturnInstruction>(closureInstructions.Single(i => i is ReturnInstruction));

        var arguments = Assert.Single(returnInstruction.Arguments);

        // Captured `x` is read through a cell, not a plain SSA variable.
        var loadCellInstruction = Assert.IsType<LoadCellInstruction>(arguments.GetWriteLocation());

        Assert.Equal("x", loadCellInstruction.Cell.Name);
    }

    [Fact]
    public void Lower_LocalDeclaration_WrittenFromOuterScope_ShouldEmitSetCellInClosure()
    {
        var entry = ParseAndLower(@"
        local x = 0
        local function set()
            x = 99
        end
    ");

        var allInstructions = entry.GetAllInstructions().ToList();

        var loadClosureSetLocal = allInstructions
            .OfType<SetLocalInstruction>()
            .First(s => s.Destination.Name == "set");

        var closureBlock = loadClosureSetLocal.Source.GetWriteLocation();
        var closureInstructions = Assert.IsType<LoadClosureInstruction>(closureBlock).Value.AssociatedBlock
            .GetAllInstructions()
            .ToList();

        // The closure must write to the captured `x` through a SetCellInstruction.
        var setCellInstruction = Assert.IsType<SetCellInstruction>(
            closureInstructions.Single(i => i is SetCellInstruction sc && sc.Cell.Name == "x"));

        var loadNumberInstruction = Assert.IsType<LoadNumberInstruction>(setCellInstruction.Value.GetWriteLocation());

        Assert.Equal(99d, loadNumberInstruction.Value);
    }

    [Fact]
    public void Lower_LocalDeclaration_ShouldNotLeakAcrossClosures()
    {
        var entry = ParseAndLower(@"
            local function a()
                local secret = 42
            end
            local function b()
                return secret
            end
        ");

        var allInstructions = entry.GetAllInstructions().ToList();

        var closures = allInstructions
            .OfType<SetLocalInstruction>()
            .Where(setLocalInstruction => setLocalInstruction.Destination.Name == "a" || setLocalInstruction.Destination.Name == "b")
            .ToList();

        Assert.Equal(2, closures.Count);

        var bClosure = closures.First(
            setLocalInstruction => setLocalInstruction.Destination.Name == "b");
        var bClosureInstructions = Assert.IsType<LoadClosureInstruction>(bClosure.Source.GetWriteLocation()).Value.AssociatedBlock
            .GetAllInstructions()
            .ToList();

        // `secret` is local to `a`, invisible to `b`.
        var returnInstruction = Assert.IsType<ReturnInstruction>(bClosureInstructions.Single(i => i is ReturnInstruction));

        var arguments = Assert.Single(returnInstruction.Arguments);
        var getGlobalInstruction = Assert.IsType<GetGlobalInstruction>(arguments.GetWriteLocation());

        Assert.Equal("secret", getGlobalInstruction.Global);
    }

    [Theory]
    [InlineData("return v", "v")]
    [InlineData("return k", "k")]
    public void Lower_GenericFor_CapturedLoopVariable_ShouldBeACellOfTheBody(
        string body,
        string expectedCellName)
    {
        // The body is lowered while the loop is, so the cell standing for a captured control
        // variable has to exist before the body builds its closures. A cell created afterwards
        // leaves the name unbound in the body's scope, and the closure reads a global of that
        // name instead: nil at run time, whatever the loop was iterating.
        var entry = ParseAndLower($@"
            local fs = {{}}
            for k, v in ipairs({{ ""a"" }}) do
                fs[#fs + 1] = function() {body} end
            end
        ");

        var closureBlock = Assert.IsType<LoadClosureInstruction>(
            entry.GetAllInstructions().Single(i => i is LoadClosureInstruction)
        ).Value.AssociatedBlock;

        var loadCellInstruction = Assert.IsType<LoadCellInstruction>(
            closureBlock.Instructions.Single(i => i is LoadCellInstruction)
        );

        Assert.Equal(expectedCellName, loadCellInstruction.Cell.Name);
        Assert.DoesNotContain(closureBlock.Instructions, instruction => instruction is GetGlobalInstruction);
    }

    [Fact]
    public void Lower_GenericFor_BodyLocalDeclaredInsideTheLoop_ShouldStillBeACellOfTheBody()
    {
        var entry = ParseAndLower(@"
            local fs = {}
            for _, v in ipairs({ ""a"" }) do
                local w = v
                fs[#fs + 1] = function() return w end
            end
        ");

        var closureBlock = Assert.IsType<LoadClosureInstruction>(
            entry.GetAllInstructions().Single(i => i is LoadClosureInstruction)
        ).Value.AssociatedBlock;

        var loadCellInstruction = Assert.IsType<LoadCellInstruction>(
            closureBlock.Instructions.Single(i => i is LoadCellInstruction)
        );

        Assert.Equal("w", loadCellInstruction.Cell.Name);
        Assert.DoesNotContain(closureBlock.Instructions, instruction => instruction is GetGlobalInstruction);
    }
}