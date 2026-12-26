using Hydronium.Core;
using Hydronium.Core.Instructions;

namespace Hydronium.Tests.LuauFrontend;

/// This regroups all the tests related to assignments (LocalDeclaration, AssignmentStatement)
public class LuauFrontend_AssignmentTests : TestBase
{
    // This test checks whether balancing of the assignment is correctly done with a lack of/excess of values.
    [Theory]
    [InlineData(
        "local a, b, c = 1, 2, 3",
        new[] { "a", "b", "c" },
        new[] { 1, 2, 3 }
    )]
    [InlineData(
        "local a = 1, 2, 3",
        new[] { "a" },
        new[] { 1 }
    )]
    [InlineData(
        "local a = 1",
        new[] { "a" },
        new[] { 1 }
    )]
    public void Lower_LocalAssignmentStatement_WithAndWithoutPairMatch_ShouldBalance(
        string source,
        string[] variableNames,
        int[] values
    )
    {
        var block = ParseAndLower(source);

        var instructions = block.Instructions
            .Where(i => i is not ReturnInstruction)
            .ToList(); // Ignore the implicit return at the end of the block.

        Assert.Equal(
            variableNames.Length * 2,
            instructions.Count); // we should have exactly 2 instructions per variable: one for the value (Load*) and one for the assignment (SetLocal

        // Ensure all values are loaded into temporaries
        var loadInstructions = instructions.OfType<LoadNumberInstruction>().ToList();

        Assert.Equal(values.Length, loadInstructions.Count);

        for (var i = 0; i < values.Length; i++)
        {
            Assert.Equal(values[i], loadInstructions[i].Value);
        }

        // Ensure all variables are assigned from the correct temporary
        var setLocalInstructions = instructions.OfType<SetLocalInstruction>().ToList();

        Assert.Equal(variableNames.Length, setLocalInstructions.Count);

        for (var i = 0; i < variableNames.Length; i++)
        {
            var setLocal = setLocalInstructions[i];

            Assert.Equal(variableNames[i], setLocal.Destination.Name);

            // Track the source operand back to verify it originated from the correct load instruction
            var writeLocation = Assert.IsType<LoadNumberInstruction>(setLocal.Source.GetWriteLocation());

            Assert.Equal(values[i], writeLocation.Value);
        }
    }

    // Prevent regression
    [Fact]
    public void Lower_LocalAssignmentStatement_ShouldAllowNoValues()
    {
        var block = ParseAndLower("local a, b, c, d");
        var instructions = block.Instructions
            .Where(i => i is not ReturnInstruction)
            .ToList(); // Ignore the implicit return at the end of the block.

        // One LoadNil & one SetLocal per declared variable.
        Assert.Equal(8, instructions.Count);

        var loadNilInstructions = instructions.OfType<LoadNilInstruction>().ToList();

        Assert.Equal(4, loadNilInstructions.Count);

        var setLocalInstructions = instructions.OfType<SetLocalInstruction>().ToList();

        Assert.Equal(4, setLocalInstructions.Count);

        var expectedNames = new[] { "a", "b", "c", "d" };

        for (var i = 0; i < expectedNames.Length; i++)
        {
            var setLocal = setLocalInstructions[i];

            Assert.Equal(expectedNames[i], setLocal.Destination.Name);

            var writeLocation = Assert.IsType<LoadNilInstruction>(setLocal.Source.GetWriteLocation());

            Assert.Same(loadNilInstructions[i], writeLocation);
        }
    }

    // This test checks whether the "function call on the tail" edge case is respected.
    [Theory]
    [InlineData("local a = f()", 1)]
    [InlineData("local a, b, c = f()", 3)]
    [InlineData("local a, b, c = 1, f()", 2)]
    [InlineData("local a, b, c = f(), 1, 2", 1)]
    [InlineData("local a, b, c = f(), 1", 1)]
    public void Lower_LocalAssignmentStatement_WithFunctionCall_ShouldBalance(
        string source,
        int expectedDestinationCount)
    {
        var block = ParseAndLower(source);

        var call = Assert.Single(
            block.Instructions.OfType<CallInstruction>());

        Assert.Equal(
            expectedDestinationCount,
            call.Destinations.Count);
    }

    // This test checks whether the "function call on the tail" edge case is respected for standard assignments.
    [Theory]
    [InlineData(
        "a = f()",
        new[] { "a" } // In order
    )]
    [InlineData(
        "a, b, c = f()",
        new[] { "a", "b", "c" }
    )]
    [InlineData(
        "a, b, c = 1, f()",
        new[] { "b", "c" }
    )]
    [InlineData(
        "a, b, c = f(), 1, 2",
        new[] { "a" }
    )]
    [InlineData(
        "a, b, c = f(), 1",
        new[] { "a" }
    )]
    public void Lower_AssignmentStatement_WithFunctionCall_ShouldBalance(
        string source,
        string[] orderedOccupiedGlobalNames)
    {
        var block = ParseAndLower(source);

        int i = 0;

        foreach (var instruction in block.Instructions)
        {
            if (instruction is CallInstruction callInstruction)
            {
                Assert.Equal(orderedOccupiedGlobalNames.Length, callInstruction.Destinations.Count);

                foreach (var variable in callInstruction.Destinations)
                {
                    var expectedGlobalName = orderedOccupiedGlobalNames[i];
                    var readLocations = variable.GetReadLocations();

                    Assert.Single(readLocations);

                    var setGlobalInstruction = Assert.IsType<SetGlobalInstruction>(readLocations[0]);

                    Assert.Equal(expectedGlobalName, setGlobalInstruction.Global);

                    i++;
                }
            }
        }

        Assert.Equal(orderedOccupiedGlobalNames.Length, i); // All variables must be present.
    }

    // This test checks whether balancing of the assignment is correctly done with a lack of/excess of values.
    [Theory]
    [InlineData(
        "a, b, c = 1, 2, 3",
        new[] { "a", "b", "c" },
        new[] { 1, 2, 3 }
    )]
    [InlineData(
        "a = 1, 2, 3",
        new[] { "a" },
        new[] { 1 }
    )]
    [InlineData(
        "a = 1",
        new[] { "a" },
        new[] { 1 }
    )]
    public void Lower_AssignmentStatement_WithAndWithoutPairMatch_ShouldBalance(
        string source,
        string[] globalNames,
        int[] values
    )
    {
        var block = ParseAndLower(source);

        var loweredValuesByGlobal = new Dictionary<string, double?>(globalNames.Length);

        foreach (var instruction in block.Instructions)
        {
            switch (instruction)
            {
                case LoadNumberInstruction loadNumberInstruction:
                    {
                        var setGlobalInstruction = Assert.IsType<SetGlobalInstruction>(
                            Assert.Single(loadNumberInstruction.Destination.GetReadLocations())
                        );
                        loweredValuesByGlobal[setGlobalInstruction.Global] = loadNumberInstruction.Value;
                    }

                    break;

                case LoadNilInstruction loadNilInstruction:
                    {
                        var setGlobalInstruction = Assert.IsType<SetGlobalInstruction>(
                            Assert.Single(loadNilInstruction.Destination.GetReadLocations())
                        );
                        loweredValuesByGlobal[setGlobalInstruction.Global] = null;
                    }

                    break;
            }
        }

        Assert.Equal(globalNames.Length, loweredValuesByGlobal.Count);

        for (var i = 0; i < globalNames.Length; i++)
        {
            var expectedGlobal = globalNames[i];

            Assert.True(loweredValuesByGlobal.ContainsKey(expectedGlobal));

            if (i < values.Length)
            {
                Assert.Equal(values[i], loweredValuesByGlobal[expectedGlobal]);
            }
            else
            {
                Assert.Null(loweredValuesByGlobal[expectedGlobal]);
            }
        }
    }

    [Theory]
    [InlineData(
        "local a, b",
        "a, b, c = 1, 2",
        new[] { "a", "b" },
        new[] { "c" }
    )]
    [InlineData(
        "",
        "a, b, c = 1, 2, 3",
        new string[0],
        new[] { "a", "b", "c" }
    )]
    [InlineData(
        "local a",
        "a, b, c, d = f()",
        new[] { "a" },
        new[] { "b", "c", "d" }
    )]
    public void Lower_AssignmentStatement_MultipleTargets_ShouldChooseCorrectly(
        string declarationSource,
        string assignmentSource,
        string[] localNames,
        string[] globalNames)
    {
        var prefixBlock = string.IsNullOrEmpty(declarationSource)
            ? null
            : ParseAndLower(declarationSource);
        var prefixInstructionCount = prefixBlock?.Instructions.Count(i => i is not ReturnInstruction) ?? 0;

        var block = ParseAndLower(declarationSource + "\n" + assignmentSource);

        // Skip past whatever instructions the declaration prefix emitted; only
        // inspect instructions belonging to the assignment statement itself.
        var assignmentInstructions = block.Instructions
            .Where(i => i is not ReturnInstruction)
            .Skip(prefixInstructionCount)
            .ToList();

        var (localIndex, globalIndex) = (0, 0);

        foreach (var instruction in assignmentInstructions)
        {
            switch (instruction)
            {
                case SetLocalInstruction setLocalInstruction:
                    Assert.Equal(localNames[localIndex], setLocalInstruction.Destination.Name);

                    localIndex++;
                    break;

                case SetGlobalInstruction setGlobalInstruction:
                    Assert.Equal(globalNames[globalIndex], setGlobalInstruction.Global);

                    globalIndex++;
                    break;

                default:
                    break;
            }
        }

        Assert.Equal(localNames.Length, localIndex);
        Assert.Equal(globalNames.Length, globalIndex);
    }

    [Fact]
    public void Lower_AssignmentStatement_GlobalSwap_ShouldEvaluateRightHandSideBeforeWrites()
    {
        var block = ParseAndLower("a, b = b, a");

        var allInstructions = block.Instructions.ToList();

        var rhsReads = allInstructions
            .Select((instruction, index) => (instruction, index))
            .Where(
                pair => pair.instruction is GetGlobalInstruction getGlobalInstruction && (getGlobalInstruction.Global is "a" or "b"))
            .Select(pair => pair.index)
            .ToList();

        var lhsWrites = allInstructions
            .Select((instruction, index) => (instruction, index))
            .Where(
                pair => pair.instruction is SetGlobalInstruction setGlobalInstruction && (setGlobalInstruction.Global is "a" or "b"))
            .Select(pair => pair.index)
            .ToList();

        Assert.Equal(2, rhsReads.Count);
        Assert.Equal(2, lhsWrites.Count);

        Assert.True(rhsReads.Max() < lhsWrites.Min());
    }

    [Fact]
    public void Lower_LocalAssignmentStatement_WithTailMethodCall_ShouldBalance()
    {
        var block = ParseAndLower("local a, b = obj:m()");

        var nameCallInstruction = Assert.IsType<NameCallInstruction>(
            block.Instructions.Single(i => i is NameCallInstruction)
        );

        Assert.Equal(2, nameCallInstruction.Destinations.Count);
        Assert.DoesNotContain(
            block.Instructions,
            i => i is LoadNilInstruction loadNilInstruction && loadNilInstruction.Destination.Name == "b"
        );
    }

    [Fact]
    public void Lower_AssignmentStatement_WithTailMethodCall_ShouldBalance()
    {
        var block = ParseAndLower("a, b = obj:m()");

        var nameCallInstruction = Assert.IsType<NameCallInstruction>(
            block.Instructions.Single(i => i is NameCallInstruction)
        );

        Assert.Equal(2, nameCallInstruction.Destinations.Count);
    }

    [Fact]
    public void Lower_CompoundAssignment_OnElementAccess_ShouldNotEvaluateTableOrKeyTwice()
    {
        var block = ParseAndLower("getT()[nextK()] += 1");

        var callInstructions = block.Instructions.OfType<CallInstruction>().ToList();

        Assert.Equal(2, callInstructions.Count);

        var globalCallees = callInstructions
            .Select(callInstruction => callInstruction.Callee.GetWriteLocation() switch
                {
                    GetGlobalInstruction getGlobalInstruction => getGlobalInstruction.Global,
                    SetLocalInstruction setLocalInstruction
                        when setLocalInstruction.Source.GetWriteLocation() is GetGlobalInstruction getGlobalInstruction
                        => getGlobalInstruction.Global,
                    _ => string.Empty
                })
            .ToList();

        Assert.Equal(1, globalCallees.Count(global => global == "getT"));
        Assert.Equal(1, globalCallees.Count(global => global == "nextK"));
    }

    // Test basic compound assignments
    // TODO: check value
    [Theory]
    [InlineData("local a = 5\na += 10", Operator.Plus)]
    [InlineData("local a = 5\na -= 3", Operator.Minus)]
    [InlineData("local a = 5\na *= 2", Operator.Multiply)]
    [InlineData("local a = 10\na /= 2", Operator.Divide)]
    [InlineData("local a = 10\na //= 3", Operator.FloorDivide)]
    [InlineData("local a = 10\na %= 3", Operator.Mod)]
    [InlineData("local a = 2\na ^= 3", Operator.Pow)]
    [InlineData("local a = \"hello\"\na ..= \" world\"", Operator.Concat)]
    public void Lower_CompoundAssignment_LocalVariable_ShouldEmitCorrectInstructions(
        string source,
        Operator expectedOperator
    )
    {
        var block = ParseAndLower(source);

        var binaryInstruction = block.Instructions
            .OfType<BinaryInstruction>()
            .Single();

        Assert.Equal(expectedOperator, binaryInstruction.Operator);

        Assert.NotNull(binaryInstruction.Left);
        Assert.NotNull(binaryInstruction.Right);
        Assert.NotNull(binaryInstruction.Destination);

        var setLocal = block.Instructions
            .OfType<SetLocalInstruction>()
            .Last();

        Assert.Equal("a", setLocal.Destination.Name);
        Assert.Equal(binaryInstruction.Destination, setLocal.Source);
    }
}