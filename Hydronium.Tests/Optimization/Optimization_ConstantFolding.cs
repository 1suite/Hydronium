using System.Globalization;

using Hydronium.Core;
using Hydronium.Core.Instructions;
using Hydronium.Core.Optimization.Passes;

using Loretta.CodeAnalysis.Lua.Syntax;

namespace Hydronium.Tests.Optimization;

public class Optimization_ConstantFolding : TestBase
{
    [Fact]
    public void Optimization_ConstantFolding_ShouldFoldMathOperations()
    {
        var entry = ParseLowerAndOptimize(@"
            local x = 5 + 5
            return x
        ");

        var allInstructions = entry.GetAllInstructions().ToList();
        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));
        var arg = Assert.Single(returnInstruction.Arguments);

        var root = arg.GetRootWriteLocation();
        var loadNumberInstruction = Assert.IsType<LoadNumberInstruction>(root);

        Assert.Equal(10d, loadNumberInstruction.Value);
        Assert.DoesNotContain(allInstructions, i => i is BinaryInstruction);
    }

    [Fact]
    public void Optimization_ConstantFolding_ShouldFoldComparisons()
    {
        var entry = ParseLowerAndOptimize(@"
            if 10 > 5 then
                return 1
            end
            return 0
        ");

        var allInstructions = entry.GetAllInstructions().ToList();
        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));
        var argument = Assert.Single(returnInstruction.Arguments);

        var loadNumberInstruction = Assert.IsType<LoadNumberInstruction>(argument.GetRootWriteLocation());

        Assert.Equal(1, loadNumberInstruction.Value);
    }

    [Fact]
    public void Optimization_ConstantFolding_ShouldFoldClosures()
    {
        var entry = ParseLowerAndOptimize(@"
            return function() end and function()
                return 'Test pass!'
            end
        ");

        var returnInstruction = (ReturnInstruction)entry.Terminator!;
        var returnArgument = Assert.Single(returnInstruction.Arguments);
        var returnedFunction = Assert.IsType<LoadClosureInstruction>(returnArgument.GetWriteLocation()).Value;

        var closureReturnInstruction = (ReturnInstruction)returnedFunction.AssociatedBlock.Terminator!;

        var closureReturnArgument = Assert.Single(closureReturnInstruction.Arguments);
        var writeLocation = (LoadStringInstruction)closureReturnArgument.GetWriteLocation();

        Assert.Equal("Test pass!", writeLocation.Value);
    }

    [Theory]
    // `and`/`or` lower to a branch on the LHS plus a phi join, so these rows pin
    // whether that diamond collapses end to end. An unknown LHS leaves the operand
    // selection unresolved (nil and false stay distinct), so nothing folds.
    [InlineData("UNK", "and", "UNK", false)]
    [InlineData("UNK", "and", "false", false)]
    [InlineData("false", "and", "UNK", true)]
    [InlineData("true", "and", "UNK", false)]
    [InlineData("UNK", "and", "true", false)]
    // And needs to fold when both sides are known
    [InlineData("true", "and", "false", true)]
    [InlineData("false", "and", "true", true)]
    [InlineData("true", "and", "true", true)]
    [InlineData("false", "and", "false", true)]
    // Or acts on a known LHS (a truthy LHS yields itself without evaluating the
    // RHS); an unknown LHS leaves the diamond standing.
    [InlineData("UNK", "or", "UNK", false)]
    [InlineData("UNK", "or", "false", false)]
    [InlineData("UNK", "or", "true", false)]
    [InlineData("false", "or", "UNK", false)]
    [InlineData("true", "or", "UNK", true)]
    // Or may act upon known sides
    [InlineData("true", "or", "false", true)]
    [InlineData("false", "or", "true", true)]
    [InlineData("true", "or", "true", true)]
    [InlineData("false", "or", "false", true)]
    public void Optimization_ConstantFolding_FoldBinaryInstructionAndGetBooleanBinaryCircuitTruthiness_ShouldHandleTruthinessesCorrectly(
        string objA,
        string op,
        string objB,
        bool shouldFold)
    {
        var entry = ParseLowerAndOptimize(@$"
            if {objA} {op} {objB} then
                return true
            end

            return false
        ");

        // When not folded, the entry block's terminator is a JumpIf instruction.
        var isFolded = entry.Terminator is ReturnInstruction;

        Assert.Equal(shouldFold, isFolded);
    }

    [Fact]
    public void Optimization_ConstantFolding_ShouldNotFoldAndWithUnknownLhsAndFalsyRhs()
    {
        // `x and false` is nil when x is nil, so with an unknown LHS the result is
        // the LHS-or-RHS selection, not the RHS: folding to the falsy RHS would
        // coerce nil to false. Only a known-truthy LHS may fold to the RHS.
        var closure = new Closure(0, false, null);
        var block = closure.AssociatedBlock;
        var left = new Variable("a");
        var right = new Variable("b");
        var destination = new Variable("c");

        block.InstructionEmitter.GetGlobal("UNK", left);
        block.InstructionEmitter.LoadBoolean(false, right);
        block.InstructionEmitter.Binary(left, right, Operator.And, destination);
        block.InstructionEmitter.Return([destination], false);

        var changed = new ConstantFoldingPass().Run(closure);

        Assert.False(changed);
        Assert.Contains(block.Instructions, instruction => instruction is BinaryInstruction);
    }

    [Fact]
    public void Optimization_ConstantFolding_ShouldNotFoldIntegerBinaryOperations()
    {
        // Luau integer arithmetic must go through the `integer` library, so the
        // constant folder never folds operations on integer constants.
        var closure = new Closure(0, false, null);
        var block = closure.AssociatedBlock;
        var left = new Variable("a");
        var right = new Variable("b");
        var destination = new Variable("c");

        block.InstructionEmitter.LoadInteger(5, left);
        block.InstructionEmitter.LoadInteger(3, right);
        block.InstructionEmitter.Binary(left, right, Operator.Plus, destination);
        block.InstructionEmitter.Return([destination], false);

        var changed = new ConstantFoldingPass().Run(closure);

        Assert.False(changed);
        Assert.Contains(block.Instructions, instruction => instruction is BinaryInstruction);
    }

    [Fact]
    public void Optimization_ConstantFolding_ShouldNotFoldIntegerComparisons()
    {
        var closure = new Closure(0, false, null);
        var block = closure.AssociatedBlock;
        var left = new Variable("a");
        var right = new Variable("b");
        var destination = new Variable("c");

        block.InstructionEmitter.LoadInteger(5, left);
        block.InstructionEmitter.LoadNumber(3, right);
        block.InstructionEmitter.Binary(left, right, Operator.LessThan, destination);
        block.InstructionEmitter.Return([destination], false);

        var changed = new ConstantFoldingPass().Run(closure);

        Assert.False(changed);
        Assert.Contains(block.Instructions, instruction => instruction is BinaryInstruction);
    }

    [Fact]
    public void Optimization_ConstantFolding_ShouldNotFoldIntegerUnaryMinus()
    {
        var closure = new Closure(0, false, null);
        var block = closure.AssociatedBlock;
        var operand = new Variable("a");
        var destination = new Variable("b");

        block.InstructionEmitter.LoadInteger(5, operand);
        block.InstructionEmitter.Unary(operand, Operator.Minus, destination);
        block.InstructionEmitter.Return([destination], false);

        var changed = new ConstantFoldingPass().Run(closure);

        Assert.False(changed);
        Assert.Contains(block.Instructions, instruction => instruction is UnaryInstruction);
    }

    [Theory]
    [InlineData(true, false, "2.5!")]   // number .. string
    [InlineData(false, true, "!2.5")]   // string .. number
    [InlineData(true, true, "2.52.5")]  // number .. number
    public void Optimization_ConstantFolding_ShouldFormatConcatenatedNumbersInvariantly(
        bool leftIsNumber,
        bool rightIsNumber,
        string expected)
    {
        // Folding a number into a concatenation turns it into program text, so the culture of
        // the machine that compiles must never reach it: on a comma-decimal host `2.5 .. "!"`
        // used to fold to "2,5!" and the emitted program then returned a different string than
        // the source does.
        var previousCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CommaDecimalCulture();

        string? folded;

        try
        {
            var closure = new Closure(0, false, null);
            var block = closure.AssociatedBlock;
            var left = new Variable("a");
            var right = new Variable("b");
            var destination = new Variable("d");

            EmitConcatOperand(block, left, leftIsNumber);
            EmitConcatOperand(block, right, rightIsNumber);
            block.InstructionEmitter.Binary(left, right, Operator.Concat, destination);
            block.InstructionEmitter.Return([destination], false);

            var changed = new ConstantFoldingPass().Run(closure);

            Assert.True(changed);

            folded = Assert.IsType<LoadStringInstruction>(destination.GetWriteLocation()).Value;
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }

        Assert.Equal(expected, folded);
    }

    private static void EmitConcatOperand(BasicBlock block, Variable variable, bool isNumber)
    {
        if (isNumber)
        {
            block.InstructionEmitter.LoadNumber(2.5, variable);
        }
        else
        {
            block.InstructionEmitter.LoadString("!", variable);
        }
    }
}