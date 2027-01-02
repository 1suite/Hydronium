using Hydronium.Core;
using Hydronium.Core.Instructions;
using Hydronium.Emitters.Luau;

using Loretta.CodeAnalysis;
using Loretta.CodeAnalysis.Lua;
using Loretta.CodeAnalysis.Lua.Syntax;

namespace Hydronium.Tests.Emitters;

/// Checks that emission keeps the control flow of the program it lowers: loops
/// stay loops, `break`/`continue` stay inside the loop they belong to, and the
/// emitted source keeps the shape the emitter produced it from.
public class LuauEmitter_ControlFlowTests : TestBase
{
    private static readonly LuaParseOptions ParseOptions = Core.LuauFrontend.ParseOptions;

    private static string Emit(string source)
    {
        return new LuauEmitter().Emit(ParseLowerAndOptimizeIr(source).RootClosure);
    }

    private static CompilationUnitSyntax ParseLuau(string code)
    {
        return LuaSyntaxTree.ParseText(code, ParseOptions).GetCompilationUnitRoot();
    }

    private static int Count<T>(SyntaxNode root) where T : SyntaxNode
    {
        return root.DescendantNodes().Count(node => node is T);
    }

    private static int CountTerminators<T>(LuauIR ir) where T : Instruction
    {
        return ir.GetAllBlocks().Count(block => block.Terminator is T);
    }

    [Theory]
    [InlineData("local s = 0 for i = 1, 5 do s = s + i end return s")]
    [InlineData("local s = 0 for i = 10, 1, -2 do s = s + i end return s")]
    [InlineData("local s = 0 for _, v in ipairs({ 1, 2, 3 }) do s = s + v end return s")]
    [InlineData("local s = 0 for k, v in pairs({ a = 1 }) do s = s + v end return s")]
    [InlineData("local s = 0 for i = 1, 9 do if i == 4 then break end s = s + i end return s")]
    [InlineData("local s = 0 for i = 1, 9 do if i % 2 == 0 then continue end s = s + i end return s")]
    [InlineData("local s = 0 for i = 1, 3 do for j = 1, 3 do s = s + i * j end end return s")]
    [InlineData("local i = 0 while i < 5 do i = i + 1 end return i")]
    [InlineData("local i = 0 while i < 5 do i = i + 1 if i == 3 then continue end end return i")]
    [InlineData("local i = 0 while true do i = i + 1 if i > 3 then break end end return i")]
    [InlineData("local i = 0 repeat i = i + 1 until i >= 3 return i")]
    [InlineData("local i = 0 repeat i = i + 1 if i == 2 then continue end until i >= 4 return i")]
    [InlineData("local a = 0 if a > 1 then a = 1 else a = 2 end return a")]
    [InlineData("local function f(c) local r if c then r = 1 else r = 2 end return r end return f(true)")]
    [InlineData("local function f(n) local r = 0 if n == 1 then r = 10 elseif n == 2 then r = 20 else r = 30 end return r end return f(2)")]
    [InlineData("local function f(t, target) for i, v in ipairs(t) do if v == target then return i end end return 0 end return f({ 5, 6 }, 6)")]
    [InlineData("local x = 0 local function bump() x = x + 1 return x end bump() return bump()")]
    [InlineData("local i = 0 repeat i = i + 1 if i == 3 then break end until false return i")]
    [InlineData("local i = 0 repeat for j = 1, 2 do end i = i + 1 until i >= 3 return i")]
    [InlineData("local total = 0 local trace = {} for i = 1, 5 do if i == 3 then break end total = total + i end trace[#trace + 1] = 'after' trace[#trace + 1] = total return table.concat(trace, ':')")]
    public void Emit_ShouldPreserveEveryBranchLoopAndReturn(string source)
    {
        var ir = ParseLowerAndOptimizeIr(source);

        int branches = CountTerminators<JumpIfInstruction>(ir);
        int numericFors = CountTerminators<NumericForLoopInstruction>(ir);
        int genericFors = CountTerminators<GenericForLoopInstruction>(ir);
        int returns = CountTerminators<ReturnInstruction>(ir);
        int closures = ir.GetAllClosures().Count();

        var emittedTree = ParseLuau(new LuauEmitter().Emit(ir.RootClosure));

        // Every conditional branch, loop and return the optimized IR contains is
        // emitted once: no branch is dropped, split or reordered into another kind.
        // A branch prints as an `if` or as an `elseif` arm of one, and Loretta parses
        // an elseif chain flat, so both kinds of arm count toward the branch total.
        var ifStatements = emittedTree.DescendantNodes().OfType<IfStatementSyntax>().ToList();
        int emittedBranches = ifStatements.Count + ifStatements.Sum(branch => branch.ElseIfClauses.Count);

        Assert.Equal(branches, emittedBranches);
        Assert.Equal(numericFors, Count<NumericForStatementSyntax>(emittedTree));
        Assert.Equal(genericFors, Count<GenericForStatementSyntax>(emittedTree));
        Assert.Equal(returns, Count<ReturnStatementSyntax>(emittedTree));

        Assert.Equal(closures - 1, Count<AnonymousFunctionExpressionSyntax>(emittedTree));
    }

    [Fact]
    public void Emit_Break_ShouldNotEscapeTheInnermostLoop()
    {
        const string source =
            "local s = 0 for i = 1, 3 do for j = 1, 2 do if j == 2 then break end s = s + j end s = s + i end return s";

        var emittedTree = ParseLuau(Emit(source));
        var innermost = emittedTree
            .DescendantNodes()
            .OfType<NumericForStatementSyntax>()
            .OrderByDescending(loop => loop.Ancestors().Count(ancestor => ancestor is NumericForStatementSyntax))
            .First();
        var breakStatement = Assert.Single(
            emittedTree.DescendantNodes().OfType<BreakStatementSyntax>());

        Assert.Contains(innermost.Body, breakStatement.Ancestors());
    }

    [Fact]
    public void Emit_Continue_ShouldStayInsideTheLoopItBelongsTo()
    {
        const string source =
            "local i = 0 local s = 0 while i < 2 do i = i + 1 repeat s = s + 1 "
            + "if s % 2 == 0 then continue end s = s + 10 until s >= 6 end return s";

        var emittedTree = ParseLuau(Emit(source));
        var innermost = emittedTree
            .DescendantNodes()
            .OfType<WhileStatementSyntax>()
            .OrderByDescending(loop => loop.Ancestors().Count(ancestor => ancestor is WhileStatementSyntax))
            .First();
        var continues = emittedTree.DescendantNodes().OfType<ContinueStatementSyntax>().ToList();

        // Every #ContinueStatementSyntax has a loop above it, and the one the inner
        // loop jumps back with stays inside that loop's body.
        Assert.NotEmpty(continues);
        Assert.All(continues, statement =>
            Assert.Contains(statement.Ancestors(), ancestor => ancestor is WhileStatementSyntax));
        Assert.Contains(continues, statement => statement.Ancestors().Contains(innermost));
    }

    // Both arms of the inner if jump back to the loop header, and that if is the last
    // statement of the body: falling off the body jumps back too, so neither arm needs
    // a continue of its own.
    [Fact]
    public void Emit_ContinueOnBothArmsOfATailIf_ShouldNotBeWritten()
    {
        const string source =
            "local n = 0 while n < 10 do if n % 2 == 0 then n = n + 1 else n = n + 2 end end return n";

        var emittedTree = ParseLuau(Emit(source));

        Assert.Empty(emittedTree.DescendantNodes().OfType<ContinueStatementSyntax>());
    }

    [Fact]
    public void Emit_TrailingContinue_ShouldBeDropped()
    {
        // Jumping back to the header of the body that just ended is what falling off
        // the body already does, so the emitter does not print it.
        const string source = "local i = 0 while i < 5 do i = i + 1 if i > 3 then break end print(i) end return i";

        var emittedTree = ParseLuau(Emit(source));
        var loops = emittedTree
            .DescendantNodes()
            .OfType<WhileStatementSyntax>()
            .Select(loop => loop.Body)
            .Concat<SyntaxNode>(
                emittedTree.DescendantNodes().OfType<NumericForStatementSyntax>().Select(loop => loop.Body))
            .Concat(emittedTree.DescendantNodes().OfType<GenericForStatementSyntax>().Select(loop => loop.Body));

        foreach (var body in loops)
        {
            var statements = body.DescendantNodesAndSelf().OfType<StatementSyntax>().ToList();

            Assert.NotEmpty(statements);
        }

        Assert.DoesNotContain(
            emittedTree.DescendantNodes().OfType<WhileStatementSyntax>(),
            loop => loop.Body.Statements.LastOrDefault() is ContinueStatementSyntax);
        Assert.DoesNotContain(
            emittedTree.DescendantNodes().OfType<NumericForStatementSyntax>(),
            loop => loop.Body.Statements.LastOrDefault() is ContinueStatementSyntax);
        Assert.DoesNotContain(
            emittedTree.DescendantNodes().OfType<GenericForStatementSyntax>(),
            loop => loop.Body.Statements.LastOrDefault() is ContinueStatementSyntax);
    }

    [Fact]
    public void Emit_WhileLoop_ShouldRecheckTheConditionInsideTheBody()
    {
        const string source = "local i = 0 while i < 3 do i = i + 1 end return i";

        var emittedTree = ParseLuau(Emit(source));
        var loop = Assert.Single(emittedTree.DescendantNodes().OfType<WhileStatementSyntax>());

        Assert.Contains(loop.Body.DescendantNodes(), node => node is IfStatementSyntax);
        Assert.Equal(0, Count<GotoStatementSyntax>(emittedTree));
    }

    [Fact]
    public void Emit_ConditionalBranch_ShouldEmitBothArms()
    {
        const string source = "local function f(c) local r if c then r = 1 else r = 2 end return r end return f(true)";

        var emittedTree = ParseLuau(Emit(source));
        var branch = Assert.Single(emittedTree.DescendantNodes().OfType<IfStatementSyntax>());

        Assert.NotNull(branch.ElseClause);
        Assert.Empty(branch.ElseIfClauses);
    }

    // An elseif chain whose else-blocks carry nothing but their branch collapses into
    // a single if with elseif arms, instead of nesting one if per branch. This pins the
    // flattened shape; the old test expected the nested form, which the emitter no longer
    // produces for chains it can prove side-effect free.
    [Fact]
    public void Emit_ElseIfChain_ShouldFlattenIntoElseIfArms()
    {
        const string source =
            "local function f(n) local r = 0 if n == 1 then r = 10 elseif n == 2 then r = 20 else r = 30 end return r end return f(2)";

        var emittedTree = ParseLuau(Emit(source));

        var branch = Assert.Single(emittedTree.DescendantNodes().OfType<IfStatementSyntax>());

        Assert.Single(branch.ElseIfClauses);
        Assert.NotNull(branch.ElseClause);
    }

    // An else-block that runs a real statement before the next branch cannot become an
    // elseif arm: the statement executes when the outer condition fails and has no place
    // in an elseif header, so the chain stays nested rather than change behaviour.
    [Fact]
    public void Emit_ElseIfChain_WithStatementInElseBlock_ShouldStayNested()
    {
        const string source =
            "local function f(n) local r = 0 if n == 1 then r = 10 else local x = n print(x) if x == 2 then r = 20 else r = 30 end end return r end return f(2)";

        var emittedTree = ParseLuau(Emit(source));

        Assert.Equal(2, Count<IfStatementSyntax>(emittedTree));
        Assert.All(
            emittedTree.DescendantNodes().OfType<IfStatementSyntax>(),
            branch => Assert.Empty(branch.ElseIfClauses));
    }

    // A break can leave its loop without running the blocks the loop's own exit goes
    // through. The emitted `break` lands after the loop, all the same, so the code
    // that only the exit runs has to know the loop was left past it.
    [Fact]
    public void Emit_BreakOutOfANestedLoop_ShouldGuardTheCodeAfterTheLoop()
    {
        const string source =
            "local a = 0 local b = 0 local done = false while not done do a = a + 1 "
            + "for i = 1, 3 do b = b + i if b > 20 then done = true break end end end return a, b, done";

        var emittedTree = ParseLuau(Emit(source));
        var whileLoop = Assert.Single(emittedTree.DescendantNodes().OfType<WhileStatementSyntax>());
        var numericFor = Assert.Single(
            emittedTree.DescendantNodes().OfType<NumericForStatementSyntax>());
        var breakStatement = Assert.Single(
            emittedTree.DescendantNodes().OfType<BreakStatementSyntax>());
        var exitReturn = Assert.Single(emittedTree
            .DescendantNodes()
            .OfType<ReturnStatementSyntax>());

        // The break belongs to the `for`, not to the `while` it sits in.
        Assert.Contains(numericFor.Body, breakStatement.Ancestors());

        // The return only runs when the loop was not left by that break.
        var guard = Assert.Single(exitReturn.Ancestors().OfType<IfStatementSyntax>());

        Assert.IsType<UnaryExpressionSyntax>(guard.Condition);
        Assert.Contains(whileLoop, guard.Ancestors());
    }

    // A break aimed at the block the loop's normal exit runs through reaches the
    // code after the loop like that exit does, so nothing past the loop is guarded.
    [Fact]
    public void Emit_BreakOnTheLoopExit_ShouldNotGuardTheCodeAfterTheLoop()
    {
        const string source = "local i = 0 while i < 10 do i = i + 1 if i == 3 then break end end local j = i * 2 return j";

        var emittedTree = ParseLuau(Emit(source));
        var exitReturn = Assert.Single(emittedTree
            .DescendantNodes()
            .OfType<ReturnStatementSyntax>());

        // Both ways out of the loop carry their value out in a copy of their own, so
        // the return reads it without a guard and without being skipped.
        Assert.Equal(2, Count<BreakStatementSyntax>(emittedTree));
        Assert.Empty(exitReturn.Ancestors().OfType<IfStatementSyntax>());
    }

    // `repeat for i = 1, 2 do end until c` runs the whole `for` again on every
    // pass. The `for`'s exit block is reached from the loop's body then, so the
    // `for` is not the statement the region ends with: the loop around it is.
    [Fact]
    public void Emit_ForRepeatedByALoop_ShouldKeepTheLoopAroundIt()
    {
        const string source = "local i = 0 local t = {} repeat for j = 1, t[1] do end i = i + 1 until i >= 3 return i";

        var emittedTree = ParseLuau(Emit(source));
        var loop = Assert.Single(emittedTree.DescendantNodes().OfType<WhileStatementSyntax>());
        var numericFor = Assert.Single(
            emittedTree.DescendantNodes().OfType<NumericForStatementSyntax>());
        var exitReturn = Assert.Single(emittedTree
            .DescendantNodes()
            .OfType<ReturnStatementSyntax>());

        Assert.Contains(numericFor, loop.Body.DescendantNodes());
        Assert.Contains(loop, exitReturn.Ancestors());
        Assert.Equal(1, Count<NumericForStatementSyntax>(emittedTree));
        Assert.Empty(emittedTree.DescendantNodes().OfType<GotoStatementSyntax>());
    }

    // A numeric for declares its own variable, so a counter the code still reads after
    // the loop - here the inner index, used by the return that `break` runs - has to
    // live in a local of its own. The header advances a name of its own and the body
    // copies it into that local before anything can leave the body.
    [Fact]
    public void Emit_NumericFor_ShouldKeepACounterThatIsReadAfterTheLoop()
    {
        const string source =
            "local function f(t, w) for i = 1, #t do for j = 1, #t[i] do "
            + "if t[i][j] == w then return i * 10 + j end end end return -1 end "
            + "return f({ { 1, 2 }, { 3, 4 }, { 5, 6 } }, 6)";

        var emittedTree = ParseLuau(Emit(source));
        var innerLoop = emittedTree
            .DescendantNodes()
            .OfType<NumericForStatementSyntax>()
            .OrderByDescending(loop => loop.Ancestors().Count(ancestor => ancestor is NumericForStatementSyntax))
            .First();

        string loopVariable = innerLoop.Identifier.ToString();
        string counter = innerLoop.InitialValue.ToString();

        // The header does not read the variable it is about to declare.
        Assert.NotEqual(loopVariable, counter);

        // The body starts by handing the counter the value the loop reached.
        var sync = Assert.IsType<AssignmentStatementSyntax>(innerLoop.Body.Statements.First());

        Assert.Equal(counter, sync.Variables[0].ToString());
        Assert.Equal(loopVariable, sync.EqualsValues.Values[0].ToString());

        // The value the loop broke with is what the return reads, through the counter
        // rather than through the variable the loop declared for itself.
        var exitReturn = Assert.Single(
            emittedTree.DescendantNodes().OfType<ReturnStatementSyntax>(),
            statement => statement
                .DescendantNodes()
                .OfType<IdentifierNameSyntax>()
                .Any(identifier => identifier.ToString() == counter));

        Assert.DoesNotContain(
            exitReturn.DescendantNodes().OfType<IdentifierNameSyntax>(),
            identifier => identifier.ToString() == loopVariable);
    }

    // Regression: an `if` whose arms have no join of their own used to structure each arm down to the
    // end of the enclosing region, so an arm that flows on walked the rest of the region and every
    // block after the enclosing branch was emitted once per nested arm. An arm stops at the exit of
    // the region it sits in: that exit belongs to the enclosing structure.
    [Fact]
    public void Emit_NestedIfWithATerminatingArm_ShouldNotRepeatTheCodeAfterTheBranch()
    {
        const string source =
            "local t = { 1, 2 } if #t > 0 then if #t > 1 then print('a') else error('b') return end end "
            + "for i = 1, #t do print(i) end return nil";

        var emittedTree = ParseLuau(Emit(source));

        // The loop is written once, after both branches, and no branch owns it.
        var loop = Assert.Single(
            emittedTree.DescendantNodes().OfType<NumericForStatementSyntax>());

        Assert.Equal(2, Count<IfStatementSyntax>(emittedTree));
        Assert.All(

            emittedTree.DescendantNodes().OfType<IfStatementSyntax>(),

            branch => Assert.DoesNotContain<SyntaxNode>(loop, branch.DescendantNodes()));

        // The arm that returns stays where it is: the two returns are the arm's and the chunk's.
        Assert.Equal(2, Count<ReturnStatementSyntax>(emittedTree));
    }

    // The preheader of this loop sits inside both arms of the `if`, so the value the counter starts
    // from is copied in each arm. The header has no start value of its own to declare then, and it
    // reads the counter of the enclosing scope instead - which has to be declared out there, or only
    // the arm the declaration landed in would write the local while the other writes a global.
    [Fact]
    public void Emit_NumericFor_WhosePreheaderFoldedIntoTheBranches_ShouldDeclareTheCounterOutside()
    {
        const string source =
            "local items = { 1, 2, 3 } if #items > 0 then print('items') end "
            + "for i = 1, #items do print(i) end return nil";

        var emittedTree = ParseLuau(Emit(source));
        var loop = Assert.Single(
            emittedTree.DescendantNodes().OfType<NumericForStatementSyntax>());
        string counter = loop.InitialValue.ToString();

        // The header starts from a counter it does not declare.
        Assert.NotEqual(loop.Identifier.ToString(), counter);

        // A block that encloses the loop declares it, before the loop runs.
        Assert.Contains(
            loop.Ancestors().OfType<StatementListSyntax>(),
            list => list.Statements
                .TakeWhile(statement => statement.SpanStart < loop.SpanStart)
                .OfType<LocalVariableDeclarationStatementSyntax>()
                .SelectMany(declaration => declaration.Names)
                .Any(name => name.Name == counter));
    }

    // A `for ... in` declares its own variables as well, so a value the code reads after
    // the loop - the index a `break` path uses - cannot be one of them: it lives in a
    // variable of its own and the body copies the loop's value into it.
    [Fact]
    public void Emit_GenericFor_ShouldKeepTheVariablesThatAreReadAfterTheLoop()
    {
        const string source =
            "local t = { { 1, 2 }, { 3, 4 } } local r = 0 "
            + "for i, row in ipairs(t) do for j, v in ipairs(row) do "
            + "if v == 3 then r = r + i * 10 + j break end end end return r";

        var emittedTree = ParseLuau(Emit(source));
        var innerLoop = emittedTree
            .DescendantNodes()
            .OfType<GenericForStatementSyntax>()
            .OrderByDescending(loop => loop.Ancestors().Count(ancestor => ancestor is GenericForStatementSyntax))
            .First();

        var loopVariables = innerLoop.Identifiers.Select(identifier => identifier.ToString()).ToList();

        // Nothing outside the loop knows the names the header declares for itself.
        foreach (string loopVariable in loopVariables)
        {
            Assert.DoesNotContain(
                emittedTree.DescendantNodes().OfType<IdentifierNameSyntax>(),
                identifier => identifier.ToString() == loopVariable
                    && !identifier.Ancestors().Contains(innerLoop));
        }

        // The values the body broke with reach the code after the loop through copies.
        var exitAssignment = Assert.Single(
            emittedTree.DescendantNodes().OfType<AssignmentStatementSyntax>(),
            statement => statement.ToString().Contains("10", StringComparison.Ordinal));

        Assert.All(
            exitAssignment.DescendantNodes().OfType<IdentifierNameSyntax>(),
            identifier => Assert.DoesNotContain(identifier.ToString(), loopVariables));
    }

    // A constructor makes a new table every time it runs. Printing it at a read in
    // another block would rebuild it there, and a loop body runs more often than the
    // block that built the table.
    [Fact]
    public void Emit_Constructor_ShouldNotBeRebuiltInsideALoop()
    {
        const string source =
            "local t = { 3, 4, 5 } local s = 0 local x repeat x = table.remove(t) "
            + "if x then s = s + x end until x == nil return s";

        var emittedTree = ParseLuau(Emit(source));
        var loop = Assert.Single(emittedTree.DescendantNodes().OfType<WhileStatementSyntax>());

        Assert.Single(emittedTree.DescendantNodes().OfType<TableConstructorExpressionSyntax>());
        Assert.DoesNotContain(loop.Body.DescendantNodes(), node => node is TableConstructorExpressionSyntax);
    }

    // An arm leaving an inner loop may branch again before returning to an enclosing
    // loop header. Without carrying `loopToLeave` through the nested `if`, structuring
    // that branch re-enters `StructureLoop` for the outer header and overflows the stack.
    [Fact]
    public void Emit_NestedLoopExitArmBranchToOuterHeader_ShouldNotRecurse()
    {
        var closure = new Closure(argumentCount: 3, variadicArgumentPresent: false, parent: null);
        var entry = closure.AssociatedBlock;
        var scope = entry.VariableEmitter;

        var outerHeader = new BasicBlock(closure, scope);
        var innerHeader = new BasicBlock(closure, scope);
        var innerBody = new BasicBlock(closure, scope);
        var exitBranch = new BasicBlock(closure, scope);
        var afterInner = new BasicBlock(closure, scope);
        var outerExit = new BasicBlock(closure, scope);

        var c1 = new Variable("c1");
        var c2 = new Variable("c2");
        var c3 = new Variable("c3");
        entry.InstructionEmitter.LoadBoolean(true, c1);
        entry.InstructionEmitter.LoadBoolean(true, c2);
        entry.InstructionEmitter.LoadBoolean(true, c3);

        entry.InstructionEmitter.Jump(outerHeader);
        entry.AddSuccessor(outerHeader);

        outerHeader.InstructionEmitter.JumpIf(c1, innerHeader, outerExit);
        outerHeader.AddSuccessor(innerHeader);
        outerHeader.AddSuccessor(outerExit);

        innerHeader.InstructionEmitter.JumpIf(c2, exitBranch, innerBody);
        innerHeader.AddSuccessor(exitBranch);
        innerHeader.AddSuccessor(innerBody);

        innerBody.InstructionEmitter.JumpIf(c2, innerHeader, afterInner);
        innerBody.AddSuccessor(innerHeader);
        innerBody.AddSuccessor(afterInner);

        exitBranch.InstructionEmitter.JumpIf(c3, outerHeader, afterInner);
        exitBranch.AddSuccessor(outerHeader);
        exitBranch.AddSuccessor(afterInner);

        afterInner.InstructionEmitter.Jump(outerExit);
        afterInner.AddSuccessor(outerExit);

        outerExit.InstructionEmitter.Return([], usesVariadic: false);

        string emitted = new LuauEmitter().Emit(closure);

        Assert.NotEmpty(emitted);
        Assert.DoesNotContain("error", emitted, StringComparison.Ordinal);
    }

    // An irreducible two-entry branch cycle has no natural loop header, so structuring
    // must throw InvalidOperationException rather than overflowing the stack.
    [Fact]
    public void Emit_IrreducibleBranchCycle_ShouldThrowInvalidOperationInsteadOfStackOverflow()
    {
        var closure = new Closure(argumentCount: 0, variadicArgumentPresent: false, parent: null);
        var entry = closure.AssociatedBlock;
        var scope = entry.VariableEmitter;

        var a = new BasicBlock(closure, scope);
        var b = new BasicBlock(closure, scope);
        var exit = new BasicBlock(closure, scope);

        var c1 = new Variable("c1");
        var c2 = new Variable("c2");
        var c3 = new Variable("c3");
        entry.InstructionEmitter.LoadBoolean(true, c1);
        entry.InstructionEmitter.LoadBoolean(true, c2);
        entry.InstructionEmitter.LoadBoolean(true, c3);

        entry.InstructionEmitter.JumpIf(c1, a, b);
        entry.AddSuccessor(a);
        entry.AddSuccessor(b);

        a.InstructionEmitter.JumpIf(c2, b, exit);
        a.AddSuccessor(b);
        a.AddSuccessor(exit);

        b.InstructionEmitter.JumpIf(c3, a, exit);
        b.AddSuccessor(a);
        b.AddSuccessor(exit);

        exit.InstructionEmitter.Return([], usesVariadic: false);

        var ex = Assert.Throws<InvalidOperationException>(() => new LuauEmitter().Emit(closure));
        Assert.Contains("irreducible", ex.Message, StringComparison.OrdinalIgnoreCase);
    }
}