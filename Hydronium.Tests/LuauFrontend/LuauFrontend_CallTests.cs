using Hydronium.Core.Instructions;

namespace Hydronium.Tests.LuauFrontend;

/// This regroups all the tests related to function calls (Method calls, ...)
public class LuauFrontend_CallTests : TestBase
{
    [Fact]
    public void Lower_FunctionCallExpression_ShouldTrackArgumentReadsAndFinalizeDestinations()
    {
        var block = ParseAndLower("local a, b = f(1, 2)");


        var callInstruction = Assert.IsType<CallInstruction>(
            block.Instructions.Single(i => i is CallInstruction)
        );

        Assert.Equal(2, callInstruction.Arguments.Count);

        foreach (var argument in callInstruction.Arguments)
        {
            Assert.Contains(callInstruction, argument.GetReadLocations());
        }

        Assert.Equal(2, callInstruction.Destinations.Count);

        foreach (var destination in callInstruction.Destinations)
        {
            Assert.Same(callInstruction, destination.GetWriteLocation());
        }
    }

    // This tests checks for whether a variable is read multiple times from the same location
    // Note: Optimizations allows read duplicates via Copy Propagation Elimination.
    [Theory]
    [InlineData(
        "local a, b, c\ncallee(a, a, a, nil, 1, 2, {}, b, b, b, c, c, c, a, b, c)"
    )]
    [InlineData(
        "local a, b, c\nuserdata:method(a, a, a, nil, 1, 2, {}, b, b, b, c, c, c, a, b, c)"
    )]
    [InlineData(
        "local a, b, c\nprint(a, a, a, nil, 1, 2, {}, b, b, b, c, c, c, a, b, c)"
    )]
    public void Lower_ShouldRespectNoReadDuplicates(string source)
    {
        var block = ParseAndLower(source);

        // ICallInstruction interface because we test for Namecall et al
        var callInstruction = (ICallInstruction)block.Instructions.Where(i => i is ICallInstruction).First();


        // If we know those are equal, we already know there aren't any duplicates.
        // That way we don't waste time performing the computing below of `duplicateVariables`
        if (callInstruction.Arguments.Distinct().Count() == callInstruction.Arguments.Count)
        {
            return;
        }

        // https://stackoverflow.com/a/5080587
        var duplicateVariables = string.Join(
            ", ",

            callInstruction.Arguments
            .GroupBy(a => a)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key.Name)
        );

        Assert.Fail($"Duplicates are present: '{duplicateVariables}'");
    }

    [Fact]
    public void Lower_MethodCallExpression_ShouldTrackArgumentReadsAndFinalizeDestinations()
    {
        var block = ParseAndLower("local a = obj:method('x')");


        var nameCallInstruction = Assert.IsType<NameCallInstruction>(
            block.Instructions.Single(i => i is NameCallInstruction)
        );

        Assert.Single(nameCallInstruction.Arguments);
        Assert.Contains(nameCallInstruction, nameCallInstruction.Arguments[0].GetReadLocations());

        Assert.Single(nameCallInstruction.Destinations);
        Assert.Same(nameCallInstruction, nameCallInstruction.Destinations[0].GetWriteLocation());
    }

    [Fact]
    public void Lower_FunctionCallExpression_WithTailFunctionCallArgument_ShouldSetVariadicFlags()
    {
        var block = ParseAndLower("local a = outer(1, inner())");

        var callInstructions = block.Instructions.OfType<CallInstruction>().ToList();

        Assert.Equal(2, callInstructions.Count);

        var outerCall = callInstructions.Single(i => i.Destinations.Count == 1);
        var innerCall = callInstructions.Single(i => i.Destinations.Count == 0);

        Assert.True(outerCall.UsesVariadic);
        Assert.False(outerCall.SetsVariadic);

        Assert.False(innerCall.UsesVariadic);
        Assert.True(innerCall.SetsVariadic);
    }

    [Fact]
    public void Lower_TableConstructorExpression_WithTailFunctionCall_ShouldSetVariadicFlags()
    {
        var block = ParseAndLower("local t = {1, inner()}");

        var callInstruction = Assert.IsType<CallInstruction>(
            block.Instructions.Single(i => i is CallInstruction)
        );

        Assert.False(callInstruction.UsesVariadic);
        Assert.True(callInstruction.SetsVariadic);
    }

    [Theory]
    [InlineData(
            "local a = obj:method('argumentString')",
            "method",
            new[] { "argumentString" }
        )]
    [InlineData(
            "local a = game:FindFirstChild('testString')",
            "FindFirstChild",
            new[] { "testString" }
        )]
    public void Lower_MethodCallExpression_ShouldProduceCorrectOutput(
            string source,
            string methodName,
            string[] expectedArgumentValues
        )
    {
        var block = ParseAndLower(source);

        var nameCall = Assert.Single(
            block.Instructions.OfType<NameCallInstruction>()
        ); // there should only be one NameCallInstruction

        Assert.Equal(methodName, nameCall.Method);
        Assert.Equal(expectedArgumentValues.Length, nameCall.Arguments.Count);

        for (var i = 0; i < expectedArgumentValues.Length; i++)
        {
            var loadStringInstruction = Assert.IsType<LoadStringInstruction>(nameCall.Arguments[i].GetWriteLocation());

            Assert.Equal(expectedArgumentValues[i], loadStringInstruction.Value);
        }
    }

    [Fact]
    public void Lower_VarArgExpression_ShouldExposeConstantVariadicFlags()
    {
        // The flags are fixed placeholders on LoadVariadicInstruction; reading them
        // must return the documented constants instead of recursing into themselves.
        var ir = ParseAndLowerIr("local function f(...) local a = ... return a end return f(1)");

        var loadVariadic = ir.GetAllClosures()
            .SelectMany(closure => closure.GetAllInstructions())
            .OfType<LoadVariadicInstruction>()
            .Single();

        Assert.True(loadVariadic.SetsVariadic);
        Assert.False(loadVariadic.UsesVariadic);
    }

}