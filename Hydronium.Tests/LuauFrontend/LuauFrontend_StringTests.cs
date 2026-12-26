using Hydronium.Core.Instructions;

namespace Hydronium.Tests.LuauFrontend;

/// This regroups all the tests related to strings (ensure proper formatting?, )
public class LuauFrontend_StringTests : TestBase
{

    [Theory]
    [InlineData(
        "local name = 'Bob'\nlocal msg = `Hello, {name}`",
        "Hello, %*",
        new[] { "name" }
    )]
    [InlineData(
        "local a, b = 'Alice', 42\nlocal msg = `Score of {a} is {b}`",
        "Score of %* is %*",
        new[] { "a", "b" }
    )]
    [InlineData(
        "local msg = `Just text`",
        "Just text",
        new string[0]
    )]
    [InlineData(
        "local msg = `%d%d%d%d`",
        "%d%d%d%d",
        new string[0]
    )]
    [InlineData(
        "local some_expr = 1\nlocal msg = `{some_expr}%d%d%d%d`", // `some_expr` to force string fmt call
        "%*%%d%%d%%d%%d",
        new[] { "some_expr" }
    )]
    [InlineData(
        "local empty = ``",
        "",
        new string[0]
    )]
    public void Lower_InterpolatedStringExpression_ShouldProduceCorrectOutput(
        string source,
        string expectedString,
        string[] expectedArgs
    )
    {
        var block = ParseAndLower(source);
        var instructions = block.Instructions.ToList();
        var nameCall = instructions.OfType<NameCallInstruction>().FirstOrDefault();

        if (expectedArgs.Length == 0)
        {
            // This should only be LoadString
            var loadStringInstruction = instructions
                .OfType<LoadStringInstruction>()
                .FirstOrDefault();

            Assert.NotNull(loadStringInstruction);
            Assert.Equal(expectedString, loadStringInstruction.Value);
        }
        else
        {
            Assert.NotNull(nameCall);
            Assert.Equal("format", nameCall.Method);

            var firstArg = instructions
                .OfType<LoadStringInstruction>()
                .First(i => i.Value == expectedString);

            Assert.Equal(firstArg.Destination, nameCall.Userdata);

            for (var i = 0; i < expectedArgs.Length; i++)
            {
                Assert.Equal(expectedArgs[i], GetUnderlyingVariable(nameCall.Arguments[i]).Name);
            }
        }
    }


    [Fact]
    public void Lower_InterpolatedStringExpression_ShouldTrackFormatArgumentReadsAndFinalizeDestination()
    {
        var block = ParseAndLower("local name = 'Bob'\nlocal msg = `Hello, {name}`");

        var nameCallInstruction = Assert.IsType<NameCallInstruction>(
            block.Instructions.Single(i => i is NameCallInstruction)
        );

        Assert.Single(nameCallInstruction.Arguments);
        Assert.Contains(nameCallInstruction, nameCallInstruction.Arguments[0].GetReadLocations());

        Assert.Single(nameCallInstruction.Destinations);
        Assert.Same(nameCallInstruction, nameCallInstruction.Destinations[0].GetWriteLocation());
    }
}