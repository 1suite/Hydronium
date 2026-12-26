using Hydronium.Core.Instructions;

namespace Hydronium.Tests.LuauFrontend;

/// Covers the syntax that only matters to the type checker or the VM, and that the frontend
/// therefore has to drop instead of rejecting: type declarations and type casts.
public class LuauFrontend_SyntaxCoverageTests : TestBase
{
    [Fact]
    public void Lower_TypeDeclaration_ShouldBeIgnored()
    {
        var block = ParseAndLower("""
            type Point = { x: number, y: number }
            local a = 1
            """);

        var setLocal = Assert.Single(block.Instructions.OfType<SetLocalInstruction>());

        Assert.Equal("a", setLocal.Destination.Name);
        Assert.Equal(1d, Assert.IsType<LoadNumberInstruction>(setLocal.Source.GetWriteLocation()).Value);
    }

    [Fact]
    public void Lower_ExportedTypeDeclaration_ShouldBeIgnored()
    {
        var block = ParseAndLower("""
            export type Point = { x: number }
            local a = 2
            """);

        var setLocal = Assert.Single(block.Instructions.OfType<SetLocalInstruction>());

        Assert.Equal("a", setLocal.Destination.Name);
        Assert.Equal(2d, Assert.IsType<LoadNumberInstruction>(setLocal.Source.GetWriteLocation()).Value);
    }

    [Fact]
    public void Lower_TypeCast_ShouldLowerTheCastedExpression()
    {
        var block = ParseAndLower("local a = 5 :: any");

        var setLocal = Assert.Single(block.Instructions.OfType<SetLocalInstruction>());

        Assert.Equal("a", setLocal.Destination.Name);
        Assert.Equal(5d, Assert.IsType<LoadNumberInstruction>(setLocal.Source.GetWriteLocation()).Value);
    }

    [Fact]
    public void Lower_TypeCastOnIndexedExpression_ShouldLowerTheCastedExpression()
    {
        var block = ParseAndLower("""
            local t = { 3 }
            local a = (t :: any)[1]
            """);

        var assignment = block.Instructions
            .OfType<SetLocalInstruction>()
            .Single(setLocal => setLocal.Destination.Name == "a");

        Assert.IsType<GetTableInstruction>(assignment.Source.GetWriteLocation());
    }
}