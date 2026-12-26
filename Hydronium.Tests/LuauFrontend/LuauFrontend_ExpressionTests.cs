using Hydronium.Core;
using Hydronium.Core.Instructions;

namespace Hydronium.Tests.LuauFrontend;

/// This regroups all the tests related to expressions (Unary, Binary)
public class LuauFrontend_ExpressionTests : TestBase
{
    [Theory]
    [InlineData(
        "local a = -5",
        "a",
        Operator.Minus,
        5d
     )]
    [InlineData(
        "local a = not true",
        "a",
        Operator.Not,
        true
     )]
    [InlineData(
        "local a = #'hello'",
        "a",
        Operator.Length,
        "hello"
     )]
    public void Lower_UnaryExpression_ShouldProduceCorrectOutput(
        string source,
        string variableName,
        Operator expectedOperator,
        object expectedOperandValue
     )
    {
        var block = ParseAndLower(source);
        var instructions = block.Instructions.Where(i => i is not ReturnInstruction).ToList();

        var setLocalInstruction = Assert.IsType<SetLocalInstruction>(
            instructions.Single(instruction =>
                instruction is SetLocalInstruction setLocalInstruction
                && setLocalInstruction.Destination.Name == variableName));

        var unaryInstruction = Assert.IsType<UnaryInstruction>(setLocalInstruction.Source.GetWriteLocation());

        Assert.Equal(expectedOperator, unaryInstruction.Operator);

        switch (expectedOperandValue)
        {
            case double d:
                Assert.Equal(d, Assert.IsType<LoadNumberInstruction>(
                    unaryInstruction.Operand.GetWriteLocation()).Value);
                break;

            case bool b:
                Assert.Equal(b, Assert.IsType<LoadBooleanInstruction>(
                    unaryInstruction.Operand.GetWriteLocation()).Value);
                break;

            case string s:
                Assert.Equal(s, Assert.IsType<LoadStringInstruction>(
                    unaryInstruction.Operand.GetWriteLocation()).Value);
                break;
        }
    }

    [Theory]
    [InlineData(
        "local a = 2 + 3",
        "a",
        Operator.Plus,
        2d,
        3d
    )]
    [InlineData(
        "local a = 5 * 2",
        "a",
        Operator.Multiply,
        5d,
        2d
    )]
    // `and`/`or` no longer lower to a BinaryInstruction: they branch on the LHS and
    // join with a phi, which LuauFrontend_ShortCircuitTests pins.
    public void Lower_BinaryExpression_ShouldProduceCorrectOutput(
        string source,
        string variableName,
        Operator expectedOperator,
        object leftValue,
        object rightValue
    )
    {
        var block = ParseAndLower(source);
        var instructions = block.Instructions.Where(i => i is not ReturnInstruction).ToList();

        var setLocalInstruction = Assert.IsType<SetLocalInstruction>(
            instructions.Single(instruction =>
                instruction is SetLocalInstruction setLocalInstruction
                && setLocalInstruction.Destination.Name == variableName));

        var binaryInstruction = Assert.IsType<BinaryInstruction>(setLocalInstruction.Source.GetWriteLocation());

        Assert.Equal(expectedOperator, binaryInstruction.Operator);

        switch (leftValue)
        {
            case double d:
                Assert.Equal(d, Assert.IsType<LoadNumberInstruction>(
                    binaryInstruction.Left.GetWriteLocation()).Value);
                break;

            case bool b:
                Assert.Equal(b, Assert.IsType<LoadBooleanInstruction>(
                    binaryInstruction.Left.GetWriteLocation()).Value);
                break;
        }

        switch (rightValue)
        {
            case double d:
                Assert.Equal(d, Assert.IsType<LoadNumberInstruction>(
                    binaryInstruction.Right.GetWriteLocation()).Value);
                break;

            case bool b:
                Assert.Equal(b, Assert.IsType<LoadBooleanInstruction>(
                    binaryInstruction.Right.GetWriteLocation()).Value);
                break;
        }
    }

    [Theory]
    [InlineData(
         "local a = b.c",
         "c"
     )]
    [InlineData(
         "local a = table.concat",
         "concat"
     )]
    public void Lower_MemberAccessExpression_ShouldReadCorrectly(
         string source,
         string memberName
     )
    {
        var block = ParseAndLower(source);
        var instructions = block.Instructions.Where(i => i is not ReturnInstruction).ToList();

        var setLocalInstruction = Assert.IsType<SetLocalInstruction>(
            instructions.Single(instruction =>
                instruction is SetLocalInstruction setLocalInstruction
                && setLocalInstruction.Destination.Name == "a"));

        var getTableInstruction = Assert.IsType<GetTableInstruction>(setLocalInstruction.Source.GetWriteLocation());

        var loadStringInstruction = Assert.IsType<LoadStringInstruction>(getTableInstruction.Key.GetWriteLocation());

        Assert.Equal(memberName, loadStringInstruction.Value);
    }

    [Theory]
    [InlineData(
        "local a = b[1]",
        "b",
        1d
    )]
    [InlineData(
        "local a = table['concat']",
        "table",
        "concat"
    )]
    public void Lower_ElementAccessExpression_ShouldReadCorrectly(
        string source,
        string tableName,
        object keyValue
    )
    {
        var block = ParseAndLower(source);
        var allInstructions = block.Instructions.Where(i => i is not ReturnInstruction).ToList();

        var setLocalInstruction = Assert.IsType<SetLocalInstruction>(
            allInstructions.Single(instruction =>
                instruction is SetLocalInstruction setLocalInstruction
                && setLocalInstruction.Destination.Name == "a"));

        var getTableInstruction = Assert.IsType<GetTableInstruction>(setLocalInstruction.Source.GetWriteLocation());
        var getGlobalInstruction = Assert.IsType<GetGlobalInstruction>(getTableInstruction.Table.GetWriteLocation());

        Assert.Equal(tableName, getGlobalInstruction.Global);

        switch (keyValue)
        {
            case double d:
                Assert.Equal(d, Assert.IsType<LoadNumberInstruction>(
                    getTableInstruction.Key.GetWriteLocation()).Value);
                break;

            case string s:
                Assert.Equal(s, Assert.IsType<LoadStringInstruction>(
                    getTableInstruction.Key.GetWriteLocation()).Value);
                break;
        }
    }

    [Fact]
    public void Lower_IfExpression_ShouldLowerToBranchAndPhi()
    {
        var entry = ParseAndLower("local x = if true then 'A' else 'B'");
        var allInstructions = entry.GetAllInstructions().Where(i => i is not ReturnInstruction).ToList();

        var jumpIfInstruction = Assert.IsType<JumpIfInstruction>(
            allInstructions.Single(i => i is JumpIfInstruction)
        );

        var phiInstruction = Assert.IsType<PhiInstruction>(
            allInstructions.Single(i => i is PhiInstruction)
        );

        Assert.Equal(2, phiInstruction.Candidates.Count);

        var conditionLoad = Assert.IsType<LoadBooleanInstruction>(jumpIfInstruction.Condition.GetWriteLocation());

        Assert.True(conditionLoad.Value);

        var mergedValues = phiInstruction.Candidates
            .Select(c => Assert.IsType<LoadStringInstruction>(c.Value.GetWriteLocation()).Value)
            .OrderBy(v => v)
            .ToList();

        Assert.Equal(["A", "B"], mergedValues);
    }

    [Fact]
    public void Lower_IfExpression_WithElseIf_ShouldLowerToJumpChainAndPhi()
    {
        var block = ParseAndLower("local x = if a then 1 elseif b then 2 else 3");
        var allInstructions = block.GetAllInstructions().Where(i => i is not ReturnInstruction).ToList();

        var jumps = allInstructions.Where(i => i is JumpIfInstruction).Cast<JumpIfInstruction>().ToList();

        Assert.Equal(2, jumps.Count);

        var firstJump = jumps[0];
        var secondJump = jumps[1];

        var firstCond = Assert.IsType<GetGlobalInstruction>(
            firstJump.Condition.GetWriteLocation()
        );

        Assert.Equal("a", firstCond.Global);

        var secondCond = Assert.IsType<GetGlobalInstruction>(
            secondJump.Condition.GetWriteLocation()
        );

        Assert.Equal("b", secondCond.Global);

        var phi = Assert.IsType<PhiInstruction>(
            allInstructions.Single(i => i is PhiInstruction)
        );

        Assert.Equal(3, phi.Candidates.Count);

        var merged = phi.Candidates
            .Select(c => Assert.IsType<LoadNumberInstruction>(c.Value.GetWriteLocation()).Value)
            .OrderBy(v => v)
            .ToArray();

        Assert.Equal([1d, 2d, 3d], merged);
    }

    [Theory]
    [InlineData(
       "local a, b, c = 1, 2, 3\nfunc(a, b, c)",
       new[] { "a", "b", "c" },
       new string[0]
    )]
    [InlineData(
       "d, e, f = 1, 2, 3\nfunc(d, e, f)",
       new string[0],
       new[] { "d", "e", "f" }
    )]
    [InlineData(
       "local h, i = 1, 2\nfunc(g, h, i)",
       new[] { "h", "i" },
       new[] { "g" }
    )]
    public void Lower_IdentifierName_ShouldCopyOverValue(
        string source,
        string[] localNames,
        string[] globalNames)
    {
        var block = ParseAndLower(source);


        var callInstruction = (CallInstruction)block.Instructions
            .Where(instruction => instruction is CallInstruction)
            .First();

        var (globalIndex, localIndex) = (0, 0);

        Assert.Equal(globalNames.Length + localNames.Length, callInstruction.Arguments.Count);

        foreach (var argument in callInstruction.Arguments)
        {
            var writeLocation = argument.GetWriteLocation();

            if (writeLocation is GetGlobalInstruction getGlobalInstruction) // Global temporary
            {
                Assert.Equal(globalNames[globalIndex], getGlobalInstruction.Global);

                globalIndex++;
                continue;
            }

            Assert.Equal(localNames[localIndex], ((SetLocalInstruction)writeLocation).Source.Name);

            localIndex++;
        }
    }
}