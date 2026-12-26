using Hydronium.Core;
using Hydronium.Core.Instructions;

using Loretta.CodeAnalysis.Lua;
using Loretta.CodeAnalysis.Lua.Syntax;

namespace Hydronium.Tests.LuauFrontend;

/// This regroups all the tests related to the mapping of IR elements back to their syntax node (IMappedToNode).
public class LuauFrontend_NodeMappingTests : TestBase
{
    [Fact]
    public void Lower_Program_ShouldMapToCompilationUnit()
    {
        var ir = ParseAndLowerIr("local a = 1");

        Assert.IsType<CompilationUnitSyntax>(ir.Node);
    }

    [Fact]
    public void Lower_RootClosure_ShouldMapToCompilationUnit()
    {
        var ir = ParseAndLowerIr("local a = 1");

        Assert.IsType<CompilationUnitSyntax>(ir.RootClosure.Node);
    }

    [Fact]
    public void Lower_Constant_ShouldMapToItsLiteralNode()
    {
        var entry = ParseAndLower("local a = 42");

        var loadInstruction = Assert.IsType<LoadNumberInstruction>(
            entry.Instructions.Single(i => i is LoadNumberInstruction)
        );

        var literal = Assert.IsType<LiteralExpressionSyntax>(loadInstruction.Node);

        Assert.Equal("42", literal.Token.Text);
    }

    [Fact]
    public void Lower_BinaryExpression_ShouldMapToTheWholeExpression()
    {
        var entry = ParseAndLower("local a = 1 + 2");

        var binaryInstruction = Assert.IsType<BinaryInstruction>(
            entry.Instructions.Single(i => i is BinaryInstruction)
        );

        var binaryExpression = Assert.IsType<BinaryExpressionSyntax>(binaryInstruction.Node);

        Assert.Equal("1 + 2", binaryExpression.ToString());
    }

    [Fact]
    public void Lower_Assignment_ShouldMapToItsTarget()
    {
        var entry = ParseAndLower(@"
            local a = 1
            a = 2
        ");

        // `local a = 1` sets the local from the declaration, `a = 2` sets it from an assignment,
        // which maps to the assigned name rather than to the whole statement.
        var setLocalInstruction = entry.GetAllInstructions()
            .OfType<SetLocalInstruction>()
            .Single(i => i.Node is IdentifierNameSyntax);

        var target = Assert.IsType<IdentifierNameSyntax>(setLocalInstruction.Node);

        Assert.Equal("a", target.Name);
        Assert.IsType<AssignmentStatementSyntax>(target.Parent);
    }

    [Fact]
    public void Lower_ControlFlow_ShouldMapToTheEnclosingStatement()
    {
        var ir = ParseAndLowerIr(@"
            local i = 0
            while i < 10 do
                i = i + 1
            end
        ");

        var jumpIfInstruction = Assert.IsType<JumpIfInstruction>(
            ir.EntryBlock.GetAllInstructions().Single(i => i is JumpIfInstruction)
        );

        Assert.IsType<WhileStatementSyntax>(jumpIfInstruction.Node);

        // The blocks of the loop are created while the whole statement is being lowered.
        Assert.All(
            ir.GetAllBlocks().Where(b => b != ir.EntryBlock),
            block => Assert.IsType<WhileStatementSyntax>(block.Node)
        );
    }

    [Fact]
    public void Lower_PhiInstruction_ShouldMapToTheEnclosingStatement()
    {
        var entry = ParseAndLower(@"
            local a = 1
            if a then
                a = 2
            end
        ");

        var phiInstruction = Assert.IsType<PhiInstruction>(
            entry.GetAllInstructions().Single(i => i is PhiInstruction)
        );

        Assert.IsType<IfStatementSyntax>(phiInstruction.Node);
    }

    [Fact]
    public void Lower_Parameter_ShouldMapToItsParameterNode()
    {
        var ir = ParseAndLowerIr("local function f(parameter) return parameter end");

        var loadArgumentInstruction = Assert.IsType<LoadArgumentInstruction>(
            ir.RootClosure.NestedClosures.Single().GetAllInstructions().Single(i => i is LoadArgumentInstruction)
        );

        var parameter = Assert.IsType<NamedParameterSyntax>(loadArgumentInstruction.Node);

        Assert.Equal("parameter", parameter.Name);
    }

    [Fact]
    public void Lower_LocalFunctionDeclaration_ShouldMapClosureToTheDeclaration()
    {
        var ir = ParseAndLowerIr("local function f() return 1 end");

        var closure = Assert.Single(ir.RootClosure.NestedClosures);

        Assert.IsType<LocalFunctionDeclarationStatementSyntax>(closure.Node);
    }

    [Fact]
    public void Lower_AnonymousFunctionExpression_ShouldMapClosureToTheExpression()
    {
        var ir = ParseAndLowerIr("local f = function() return 1 end");

        var closure = Assert.Single(ir.RootClosure.NestedClosures);

        Assert.IsType<AnonymousFunctionExpressionSyntax>(closure.Node);
    }

    [Fact]
    public void Clone_ShouldKeepTheMappedNode()
    {
        var entry = ParseAndLower("local a = 1 + 2");

        var binaryInstruction = entry.Instructions.OfType<BinaryInstruction>().Single();
        var cloneBlock = new BasicBlock(new Closure(0, false, null), null);

        var clone = binaryInstruction.Clone([], [], cloneBlock);

        Assert.NotNull(clone);
        Assert.NotSame(binaryInstruction, clone);
        Assert.Same(binaryInstruction.Node, clone.Node);
    }

    [Fact]
    public void Optimize_ShouldKeepTheMappedNodes()
    {
        var ir = ParseLowerAndOptimizeIr(@"
            local total = 0
            for i = 1, 10 do
                total = total + i
            end
            print(total)
        ");

        var instructions = ir.GetAllBlocks().SelectMany(b => b.Instructions).ToList();

        // Instructions that went through a pass, folded or cloned, are still mapped to the source.
        Assert.Contains(instructions, i => i.Node is not null);

        // And every mapped node belongs to the tree that was lowered.
        Assert.All(
            instructions.Where(i => i.Node is not null),
            i => Assert.Same(ir.Node!.SyntaxTree, i.Node!.SyntaxTree)
        );
    }

    [Fact]
    public void Instruction_CreatedOutsideOfLowering_ShouldHaveNoNode()
    {
        var block = new BasicBlock(new Closure(0, false, null), null);

        var instruction = new LoadNilInstruction(new Variable("manual"), block);

        Assert.Null(instruction.Node);
        Assert.Null(block.Node);
    }
}