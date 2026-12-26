using Hydronium.Core.Instructions;

namespace Hydronium.Tests.LuauFrontend;

/// This regroups all the tests related to tables
public class LuauFrontend_TableTests : TestBase
{

    [Fact]
    public void Lower_TableConstructorExpression_ShouldProperlyBuildList()
    {
        var block = ParseAndLower("local a = {1, 2, 3, 4, 5}");

        var instructions = block.Instructions;

        var newTableInstruction = Assert.IsType<NewTableInstruction>(instructions.ElementAt(0));
        var tableVariable = newTableInstruction.Destination;

        for (var i = 1; i < 15; i += 3) // 3 * 5 = 15, check each element in the table ctor
        {
            Assert.IsType<LoadNumberInstruction>(instructions.ElementAt(i));

            var temporaryValue = Assert.IsType<LoadNumberInstruction>(instructions.ElementAt(i + 1)).Destination;
            var setTableInstruction = Assert.IsType<SetTableInstruction>(instructions.ElementAt(i + 2));

            Assert.Equal(temporaryValue, setTableInstruction.Value);
            Assert.Equal(tableVariable, setTableInstruction.Table);
        }
    }

    [Fact]
    public void Lower_TableConstructorExpression_ShouldProperlyBuildDictionary()
    {
        var block = ParseAndLower("local a = {a = 1, ['b'] = 2, c = 3, ['d'] = 4}");

        var instructions = block.Instructions;

        var newTableInstruction = Assert.IsType<NewTableInstruction>(instructions.ElementAt(0));
        var tableVariable = newTableInstruction.Destination;

        for (var i = 1; i < 12; i += 3)
        {
            Assert.IsType<LoadStringInstruction>(instructions.ElementAt(i));

            var temporaryValue = Assert.IsType<LoadNumberInstruction>(instructions.ElementAt(i + 1)).Destination;
            var setTableInstruction = Assert.IsType<SetTableInstruction>(instructions.ElementAt(i + 2));

            Assert.Equal(temporaryValue, setTableInstruction.Value);
            Assert.Equal(tableVariable, setTableInstruction.Table);
        }
    }

    [Theory]
    [InlineData(
        "local a = {}\na.b, a.c = 1, 2",
        new[] { "b", "c" }
    )]
    [InlineData(
        "local t = {}\nt.x, t.y = 2, 3",
        new[] { "x", "y" }
    )]
    public void Lower_MemberAccessAssignment_ShouldIndexProperly(
        string source,
        string[] expectedKeys
    )
    {
        var block = ParseAndLower(source);

        var setTableInstructions = block.Instructions.OfType<SetTableInstruction>().ToList();

        Assert.Equal(expectedKeys.Length, setTableInstructions.Count);

        for (var i = 0; i < expectedKeys.Length; i++)
        {
            var setTableInstruction = Assert.IsType<SetTableInstruction>(setTableInstructions.ElementAt(i));
            var loadStringInstruction = Assert.IsType<LoadStringInstruction>(setTableInstruction.Key.GetWriteLocation());

            Assert.Equal(expectedKeys[i], loadStringInstruction.Value);
        }
    }

    [Theory]
    [InlineData("local t = {head(), 1}")]
    [InlineData("local t = {1, head(), 2}")]
    [InlineData("local t = {head(), mid(), 3}")]
    public void Lower_TableConstructorExpression_ListOnly_ShouldNotEmitAppendListVariadic_WhenFunctionCallIsNotTailListElement(
        string source
    )
    {
        var block = ParseAndLower(source);

        Assert.DoesNotContain(block.Instructions, i => i is AppendListVariadicInstruction);
    }

    [Theory]
    [InlineData("local t = {1, tail()}")]
    [InlineData("local t = {1, 2, tail()}")]
    [InlineData("local t = {head, 2, tail()}")]
    public void Lower_TableConstructorExpression_ListOnly_ShouldEmitAppendListVariadic_WhenFunctionCallIsTailListElement(
        string source
    )
    {
        var block = ParseAndLower(source);

        var newTableInstruction = Assert.IsType<NewTableInstruction>(
            block.Instructions.Single(i => i is NewTableInstruction)
        );

        var appendInstruction = Assert.IsType<AppendListVariadicInstruction>(
            block.Instructions.Single(i => i is AppendListVariadicInstruction)
        );

        Assert.Equal(newTableInstruction.Destination, appendInstruction.Table);
    }

    [Theory]
    [InlineData("local t = {1, x = 2, tail()}")]
    [InlineData("local t = {x = 1, 2, y = 3, tail()}")]
    [InlineData("local t = {1, tail(), x = 2}")]
    public void Lower_TableConstructorExpression_MixedTable_ShouldEmitAppendListVariadic_WhenFunctionCallIsLastListElement(
        string source
    )
    {
        var block = ParseAndLower(source);

        var newTableInstruction = Assert.IsType<NewTableInstruction>(
            block.Instructions.Single(i => i is NewTableInstruction)
        );

        var appendInstruction = Assert.IsType<AppendListVariadicInstruction>(
            block.Instructions.Single(i => i is AppendListVariadicInstruction)
        );

        Assert.Equal(newTableInstruction.Destination, appendInstruction.Table);
    }

    [Theory]
    [InlineData("local t = {tail(), x = 1, 2}")]
    [InlineData("local t = {x = 1, tail(), 2, y = 3}")]
    [InlineData("local t = {1, tail(), x = 2, 3}")]
    public void Lower_TableConstructorExpression_MixedTable_ShouldNotEmitAppendListVariadic_WhenFunctionCallIsNotLastListElement(
        string source
    )
    {
        var block = ParseAndLower(source);

        Assert.DoesNotContain(block.Instructions, i => i is AppendListVariadicInstruction);
    }
}