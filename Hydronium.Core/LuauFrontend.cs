using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;

using Hydronium.Core.Analysis;
using Hydronium.Core.Instructions;

using Loretta.CodeAnalysis;
using Loretta.CodeAnalysis.Lua;
using Loretta.CodeAnalysis.Lua.Syntax;

namespace Hydronium.Core;

/// <summary>
/// Lowers a parsed Luau compilation unit into <see cref="LuauIR"/>.
/// </summary>
public class LuauFrontend
{
    /// <summary>
    /// Parse options for Luau source that additionally accept LuaJIT-style integer
    /// suffixes (for example <c>5i</c>), which the emitter produces for
    /// <see cref="Instructions.LoadIntegerInstruction"/>. The plain Luau preset rejects
    /// those suffixes; plain number literals still parse as doubles.
    /// </summary>
    public static LuaParseOptions ParseOptions { get; } = new(
        LuaSyntaxOptions.Luau.With(acceptLuaJITNumberSuffixes: true));

    internal class ContextFrame
    {
        internal readonly Closure Closure;
        internal readonly BasicBlock Block;
        internal readonly VariableEmitter Scope;

        internal ContextFrame(Closure closure, BasicBlock block, VariableEmitter scope)
        {
            Closure = closure;
            Block = block;
            Scope = scope;
        }
    }

    internal class LoopFrame
    {
        internal readonly BasicBlock ContinueTarget;
        internal readonly BasicBlock BreakTarget;
        internal readonly List<(BasicBlock block, VariableEmitter scope)> BreakExitBlocks = [];
        internal readonly List<(BasicBlock block, VariableEmitter scope)> ContinueExitBlocks = [];

        internal LoopFrame(BasicBlock continueTarget, BasicBlock breakTarget)
        {
            ContinueTarget = continueTarget;
            BreakTarget = breakTarget;
        }
    }

    private readonly struct NodeScope : IDisposable
    {
        private readonly SyntaxNodeCursor _cursor;
        private readonly LuaSyntaxNode? _previousNode;

        internal NodeScope(SyntaxNodeCursor cursor, LuaSyntaxNode node)
        {
            _cursor = cursor;
            _previousNode = cursor.Node;
            cursor.Node = node;
        }

        public void Dispose()
        {
            _cursor.Node = _previousNode;
        }
    }

    private Closure _currentClosure;
    private BasicBlock _currentBlock;
    private VariableEmitter _currentScope;
    private readonly Stack<LoopFrame> _loopStack;
    private readonly Stack<ContextFrame> _contextStack;
    private Stack<HashSet<string>> _branchOverwrittenLocalNames;

    // Records the node being lowered so that the closures, blocks and instructions created meanwhile
    // know what they were lowered from. See IMappedToNode.
    private readonly SyntaxNodeCursor _nodeCursor = new();

    private LuauFrontend(CompilationUnitSyntax root)
    {
        _nodeCursor.Node = root;

        _currentClosure = new Closure(0, true, null, _nodeCursor) { Node = root };
        _currentBlock = _currentClosure.AssociatedBlock;
        _currentScope = _currentBlock.VariableEmitter;

        _contextStack = [];
        _loopStack = [];
        _branchOverwrittenLocalNames = [];
    }

    /// <summary>
    /// Marks <paramref name="node"/> as the node being lowered until the returned scope is disposed,
    /// which restores the node of the enclosing construct.
    /// </summary>
    /// <param name="node">The node to record on the elements created meanwhile.</param>
    /// <returns>The scope restoring the previous node.</returns>
    private NodeScope At(LuaSyntaxNode node)
    {
        return new(_nodeCursor, node);
    }

    /// <summary>
    /// Lowers <paramref name="root"/> into a complete IR.
    /// </summary>
    /// <param name="root">The parsed compilation unit.</param>
    /// <returns>The lowered IR.</returns>
    public static LuauIR Lower(CompilationUnitSyntax root)
    {
        var factory = new LuauFrontend(root);

        CaptureScanner.Scan(
            [],
            root.Statements,
            out var capturedLocalNames,
            out var _
        );

        factory._currentClosure.CapturedLocalNames = capturedLocalNames;


        foreach (var statement in root.Statements.Statements)
        {
            factory.LowerStatement(statement);
        }

        if (factory._currentBlock.Terminator is null)
        {
            factory._currentBlock.InstructionEmitter.Return([], false);
        }

        // Nothing is being lowered anymore: elements created from here on, by optimization
        // passes for instance, have no source node.
        factory._nodeCursor.Node = null;

        return new LuauIR(factory._currentClosure.AssociatedBlock, factory._currentClosure, root);
    }

    private BasicBlock NewBlock()
    {
        return new(_currentClosure, _currentScope);
    }

    private BasicBlock NewChildBlock()
    {
        var variableEmitter = new VariableEmitter(_currentClosure, _currentScope);
        var block = new BasicBlock(_currentClosure, variableEmitter);

        return block;
    }

    private BasicBlock CreateAndLinkChildBlock()
    {
        var block = NewChildBlock();
        _currentBlock.AddSuccessor(block);
        return block;
    }

    private void MergeBlock(
        BasicBlock mergeBlock,
        List<(BasicBlock block, VariableEmitter scope)> branchExitBlocks)
    {
        if (_currentBlock.Terminator is null)
        {
            _currentBlock.AddSuccessor(mergeBlock);
            _currentBlock.InstructionEmitter.Jump(mergeBlock);
            branchExitBlocks.Add((_currentBlock, _currentScope));
        }
    }

    private void LowerStatementList(StatementListSyntax statements)
    {
        foreach (var statement in statements.Statements)
        {
            // Block is terminated, remaining statements are unreachable
            if (_currentBlock.Terminator is not null)
            {
                break;
            }

            LowerStatement(statement);
        }
    }

    private void LowerStatement(StatementSyntax statement)
    {
        using var _ = At(statement);

        switch (statement)
        {
            case LocalVariableDeclarationStatementSyntax localVarDecl:
                LowerLocalVariableDeclarationStatement(localVarDecl);
                break;

            case IfStatementSyntax ifStatement:
                LowerIfStatement(ifStatement);
                break;

            case WhileStatementSyntax whileStatement:
                LowerWhileStatement(whileStatement);
                break;

            case AssignmentStatementSyntax assignmentStatement:
                LowerAssignmentStatement(assignmentStatement);
                break;

            case ExpressionStatementSyntax expressionStatement:
                LowerExpression(expressionStatement.Expression, []); // No destinations, because standalone expression
                break;

            case CompoundAssignmentStatementSyntax compoundAssignmentStatement:
                LowerCompoundAssignmentStatement(compoundAssignmentStatement);
                break;

            case ReturnStatementSyntax returnStatement:
                LowerReturnStatement(returnStatement);
                break;

            case DoStatementSyntax doStatement:
                LowerDoStatement(doStatement);
                break;

            case BreakStatementSyntax:
                LowerBreakStatement();
                break;

            case ContinueStatementSyntax:
                LowerContinueStatement();
                break;

            case RepeatUntilStatementSyntax repeatUntilStatement:
                LowerRepeatUntilStatement(repeatUntilStatement);
                break;

            case LocalFunctionDeclarationStatementSyntax localFunctionDeclarationStatement:
                LowerLocalFunctionDeclarationStatement(localFunctionDeclarationStatement);
                break;

            case FunctionDeclarationStatementSyntax functionDeclarationStatement:
                LowerFunctionDeclarationStatement(functionDeclarationStatement);
                break;

            case GenericForStatementSyntax genericForStatement:
                LowerGenericForStatement(genericForStatement);
                break;

            case NumericForStatementSyntax numericForStatement:
                LowerNumericForStatement(numericForStatement);
                break;

            // Type declarations are erased by the VM; they carry no runtime behaviour.
            case TypeDeclarationStatementSyntax:
                break;

            default:
                throw new NotImplementedException($"Statement type {statement.GetType().Name} not supported.");
        }
    }

    private void LowerNumericForStatement(NumericForStatementSyntax numericFor)
    {
        var overwrittenLocalNames = new HashSet<string>();
        _branchOverwrittenLocalNames.Push(overwrittenLocalNames);

        var init = LowerExpressionToTemporary(numericFor.InitialValue);
        var limit = LowerExpressionToTemporary(numericFor.FinalValue);
        var step = numericFor.StepValue is not null
            ? LowerExpressionToTemporary(numericFor.StepValue)
            : CreateTemporary("NumericForStep");

        // Default step is 1
        if (numericFor.StepValue is null)
        {
            _currentBlock.InstructionEmitter.LoadNumber(1, step);
        }

        var headerBlock = NewBlock();
        var bodyBlock = NewChildBlock();
        var latchBlock = NewBlock();
        var exitBlock = NewBlock();

        _loopStack.Push(new LoopFrame(latchBlock, exitBlock));

        var headerPreLoopBlock = _currentBlock;
        _currentBlock.AddSuccessor(headerBlock);
        _currentBlock.InstructionEmitter.Jump(headerBlock);

        // Header
        PushFrame(_currentClosure, headerBlock.VariableEmitter);
        _currentBlock = headerBlock;

        var counter = CreateTemporary(numericFor.Identifier.Name);

        headerBlock.AddSuccessor(bodyBlock);
        headerBlock.AddSuccessor(exitBlock);
        headerBlock.InstructionEmitter.NumericForLoop(counter, limit, step, bodyBlock, exitBlock);
        PopFrame();

        var candidateNames = new HashSet<string>();
        CaptureScanner.CollectAssignedLocalNames(numericFor.Body, candidateNames);

        var placeholders = new Dictionary<string, PhiInstruction>();

        foreach (var name in candidateNames)
        {
            // The control variable is handled below
            if (name == numericFor.Identifier.Name)
            {
                continue;
            }

            if (_currentScope.UseCell(name) is not null || !_currentScope.IsLocalVariable(name))
            {
                continue;
            }

            var preLoopVar = _currentScope.Use(name, out _, out _);
            var mergedVariable = headerBlock.CreateVariable(name);
            var phiInstruction = headerBlock.InstructionEmitter.EmitFirst().Phi(
                [new PhiCandidate(preLoopVar, headerPreLoopBlock)],
                mergedVariable
            );
            placeholders[name] = phiInstruction;
        }

        // Body
        PushFrame(_currentClosure, bodyBlock.VariableEmitter);
        _currentBlock = bodyBlock;

        /// The counter must be readable in the current scope
        DeclareLoopVariable(numericFor.Identifier.Name, counter, bodyBlock);

        LowerStatementList(numericFor.Body);

        if (_currentBlock.Terminator is null)
        {
            _currentBlock.AddSuccessor(latchBlock);
            _currentBlock.InstructionEmitter.Jump(latchBlock);
        }

        var bodyExit = (_currentBlock, _currentScope);
        PopFrame();

        var loopFrame = _loopStack.Pop();

        // Snapshot the incoming values before creating any latch variable: creating a
        // variable rebinds the name in the block's emitter, which the body and
        // continue scopes can still resolve through (they share the enclosing scope).
        var latchCandidates = new Dictionary<string, List<PhiCandidate>>();

        foreach (var name in placeholders.Keys)
        {
            var candidates = new List<PhiCandidate>();

            if (bodyExit._currentBlock.Successors.Contains(latchBlock))
            {
                var bodyVar = bodyExit._currentScope.Use(name, out _, out _);
                candidates.Add(new PhiCandidate(bodyVar, bodyExit._currentBlock));
            }

            // Continue edges bypass the body exit and reach the latch directly.
            foreach (var (continueBlock, continueScope) in loopFrame.ContinueExitBlocks)
            {
                var continueVar = continueScope.Use(name, out _, out _);
                candidates.Add(new PhiCandidate(continueVar, continueBlock));
            }

            latchCandidates[name] = candidates;
        }

        foreach (var (name, phiInstruction) in placeholders)
        {
            var latchMergedVariable = latchBlock.CreateVariable(name);
            var latchPhi = latchBlock.InstructionEmitter.Phi([], latchMergedVariable);

            foreach (var candidate in latchCandidates[name])
            {
                AddPhiCandidate(latchPhi, candidate.Value, candidate.Predecessor);
            }

            // 4. Finally, wire the merged latch variable back to the header's Phi
            phiInstruction.AddCandidate(latchMergedVariable, latchBlock);
            latchMergedVariable.AddReadLocation(phiInstruction);
        }

        foreach (var (name, phiInstruction) in placeholders)
        {
            _currentScope.Rebind(name, phiInstruction.Destination);
        }

        var incremented = CreateTemporary("NumericForIncrement");
        latchBlock.AddSuccessor(headerBlock);
        latchBlock.InstructionEmitter.Binary(counter, step, Operator.Plus, incremented);
        latchBlock.InstructionEmitter.Jump(headerBlock);

        headerBlock.InstructionEmitter.EmitFirst().Phi(
            [
                new PhiCandidate(init, headerPreLoopBlock),
                new PhiCandidate(incremented, latchBlock),
            ],
            counter
        );

        EmitLoopPhiNodes(headerBlock, headerPreLoopBlock, overwrittenLocalNames, bodyExit, exitBlock,
            loopFrame.BreakExitBlocks, loopFrame.ContinueExitBlocks, headerPlaceholders: placeholders);

        _branchOverwrittenLocalNames.Pop();
        _currentBlock = exitBlock;
    }

    private void LowerGenericForStatement(GenericForStatementSyntax genericFor)
    {
        var overwrittenLocalNames = new HashSet<string>();
        _branchOverwrittenLocalNames.Push(overwrittenLocalNames);

        var identifierList = genericFor.Identifiers.ToList();
        var expressionList = genericFor.Expressions.ToList();

        var iterFunc = CreateTemporary("GenericForIterator");
        var iterState = CreateTemporary("GenericForState");
        var iterControl = CreateTemporary("GenericForControl");

        if (expressionList.Count == 1 && expressionList[0] is FunctionCallExpressionSyntax callExpr)
        {
            LowerFunctionCallExpression(callExpr, [iterFunc, iterState, iterControl], false);
        }
        else if (expressionList.Count == 1 && expressionList[0] is MethodCallExpressionSyntax methodCallExpr)
        {
            LowerMethodCallExpression(methodCallExpr, [iterFunc, iterState, iterControl], false);
        }
        else
        {
            if (expressionList.Count > 0)
            {
                LowerExpression(expressionList[0], [iterFunc]);
            }
            else
            {
                _currentBlock.InstructionEmitter.LoadNil(iterFunc);
            }

            if (expressionList.Count > 1)
            {
                LowerExpression(expressionList[1], [iterState]);
            }
            else
            {
                _currentBlock.InstructionEmitter.LoadNil(iterState);
            }

            if (expressionList.Count > 2)
            {
                LowerExpression(expressionList[2], [iterControl]);
            }
            else
            {
                _currentBlock.InstructionEmitter.LoadNil(iterControl);
            }
        }

        var headerBlock = NewBlock();
        var bodyBlock = NewChildBlock();
        var exitBlock = NewBlock();

        _loopStack.Push(new LoopFrame(headerBlock, exitBlock));

        var preLoopBlock = _currentBlock;
        _currentBlock.AddSuccessor(headerBlock);
        _currentBlock.InstructionEmitter.Jump(headerBlock);

        var candidateNames = new HashSet<string>();
        CaptureScanner.CollectAssignedLocalNames(genericFor.Body, candidateNames);

        var placeholders = new Dictionary<string, PhiInstruction>();
        var loopVarNames = new HashSet<string>(identifierList.Select(id => id.Name));

        foreach (var name in candidateNames)
        {
            // The loop control variables are handled below
            if (loopVarNames.Contains(name))
            {
                continue;
            }

            if (_currentScope.UseCell(name) is not null || !_currentScope.IsLocalVariable(name))
            {
                continue;
            }

            var preLoopVar = _currentScope.Use(name, out _, out _);
            var mergedVariable = headerBlock.CreateVariable(name);
            var phiInstruction = headerBlock.InstructionEmitter.EmitFirst().Phi(
                [new PhiCandidate(preLoopVar, preLoopBlock)],
                mergedVariable
            );
            placeholders[name] = phiInstruction;
        }

        // Body
        PushFrame(_currentClosure, bodyBlock.VariableEmitter);
        _currentBlock = bodyBlock;

        var bodyLoopVars = new List<Variable?>(identifierList.Count);
        var bodyLoopCells = new List<Cell?>(identifierList.Count);

        foreach (var identifier in identifierList)
        {
            if (_currentClosure.CapturedLocalNames.Contains(identifier.Name))
            {
                // The body is lowered next and builds its closures as it goes, so the cell that
                // stands for a captured control variable has to be in the body's scope before
                // that. Created afterwards, the name is unbound while they are lowered and they
                // read a global of that name instead of capturing it.
                bodyLoopCells.Add(bodyBlock.CreateCell(identifier.Name));
                bodyLoopVars.Add(null);
            }
            else
            {
                bodyLoopCells.Add(null);
                bodyLoopVars.Add(bodyBlock.VariableEmitter.DeclareLocal(identifier.Name));
            }
        }

        LowerStatementList(genericFor.Body);

        if (_currentBlock.Terminator is null)
        {
            _currentBlock.AddSuccessor(headerBlock);
            _currentBlock.InstructionEmitter.Jump(headerBlock);
        }

        var bodyExit = (_currentBlock, _currentScope);
        PopFrame();

        var loopFrame = _loopStack.Pop();

        foreach (var (name, phiInstruction) in placeholders)
        {
            if (bodyExit._currentBlock.Successors.Contains(headerBlock))
            {
                var backBlock = bodyExit._currentBlock == headerBlock
                    ? preLoopBlock
                    : bodyExit._currentBlock;
                var bodyVar = bodyExit._currentScope.Use(name, out _, out _);
                AddPhiCandidate(phiInstruction, bodyVar, backBlock);
            }

            foreach (var (continueBlock, continueScope) in loopFrame.ContinueExitBlocks)
            {
                var continueVar = continueScope.Use(name, out _, out _);
                AddPhiCandidate(phiInstruction, continueVar, continueBlock);
            }
        }

        EmitLoopPhiNodes(headerBlock, preLoopBlock, overwrittenLocalNames, bodyExit, exitBlock,
            loopFrame.BreakExitBlocks, loopFrame.ContinueExitBlocks, headerPlaceholders: placeholders);

        // Then lower the header, so it reads phi destinations.
        PushFrame(_currentClosure, headerBlock.VariableEmitter);
        _currentBlock = headerBlock;

        var loopVars = identifierList.Select(n => CreateTemporary(n.Name)).ToList();

        headerBlock.AddSuccessor(bodyBlock);
        headerBlock.AddSuccessor(exitBlock);
        headerBlock.InstructionEmitter.GenericForLoop(
            iterFunc,
            iterState,
            iterControl,
            loopVars,
            bodyBlock,
            exitBlock);

        for (var i = 0; i < identifierList.Count; i++)
        {
            var bodyVar = bodyLoopVars[i];
            var name = identifierList[i].Name;
            var loopVar = loopVars[i];

            if (_currentClosure.CapturedLocalNames.Contains(name))
            {
                // Non-null exactly when the name is captured, which is the branch we are in.
                bodyBlock.InstructionEmitter.EmitAt(i).SetCell(bodyLoopCells[i]!, loopVar);
                continue;
            }

            bodyBlock.InstructionEmitter.EmitAt(i).SetLocal(loopVar, bodyVar!);
        }

        PopFrame();
        _branchOverwrittenLocalNames.Pop();
        _currentBlock = exitBlock;
    }

    private void LowerFunctionDeclarationStatement(FunctionDeclarationStatementSyntax decl)
    {
        var destination = CreateTemporary(decl);
        var closure = LowerFunctionBody(
            decl.Parameters,
            decl.Body,
            hasImplicitSelf: decl.Name is MethodFunctionNameSyntax);

        _currentBlock.InstructionEmitter.LoadClosure(closure, destination);

        EmitFunctionDeclarationTarget(decl.Name, destination);
    }

    private void EmitFunctionDeclarationTarget(FunctionNameSyntax name, Variable source)
    {
        if (name is SimpleFunctionNameSyntax simpleName)
        {
            var identifierName = simpleName.Name.ValueText;

            if (GetCell(identifierName) is Cell cell)
            {
                _currentBlock.InstructionEmitter.SetCell(cell, source);
                return;
            }

            if (_currentScope.IsLocalVariable(identifierName))
            {
                if (_branchOverwrittenLocalNames.Count > 0 && !_currentScope.IsDefinedInCurrentScope(identifierName))
                {
                    foreach (var overwrittenNames in _branchOverwrittenLocalNames)
                    {
                        overwrittenNames.Add(identifierName);
                    }
                }

                var variable = _currentBlock.CreateVariable(identifierName);
                _currentBlock.InstructionEmitter.SetLocal(source, variable);
            }
            else
            {
                _currentBlock.InstructionEmitter.SetGlobal(source, identifierName);
            }

            return;
        }
        else if (name is MemberFunctionNameSyntax memberName)
        {
            var table = LowerFunctionNameToTable(memberName.BaseName);
            var key = CreateTemporary(memberName);
            _currentBlock.InstructionEmitter.LoadString(memberName.Name.ValueText, key);
            _currentBlock.InstructionEmitter.SetTable(table, key, source);
            return;
        }
        else if (name is MethodFunctionNameSyntax methodName)
        {
            var table = LowerFunctionNameToTable(methodName.BaseName);
            var key = CreateTemporary(methodName);
            _currentBlock.InstructionEmitter.LoadString(methodName.Name.ValueText, key);
            _currentBlock.InstructionEmitter.SetTable(table, key, source);
            return;
        }

        throw new UnreachableException();
    }

    private Variable LowerFunctionNameToTable(FunctionNameSyntax name)
    {
        if (name is SimpleFunctionNameSyntax simpleName)
        {
            var destination = CreateTemporary(simpleName);
            LowerIdentifierNameExpression(
                (IdentifierNameSyntax)(ExpressionSyntax)SyntaxFactory.IdentifierName(simpleName.Name),
                destination
            );
            return destination;
        }
        else if (name is MemberFunctionNameSyntax memberName)
        {
            var table = LowerFunctionNameToTable(memberName.BaseName);
            var key = CreateTemporary(memberName);
            _currentBlock.InstructionEmitter.LoadString(memberName.Name.ValueText, key);

            var destination = CreateTemporary(memberName);
            _currentBlock.InstructionEmitter.GetTable(table, key, destination);
            return destination;
        }

        throw new UnreachableException();
    }

    private void LowerVarArgExpression(List<Variable> destinations)
    {
        _currentBlock.InstructionEmitter.LoadVariadic(destinations);
    }

    private void LowerLocalFunctionDeclarationStatement(LocalFunctionDeclarationStatementSyntax decl)
    {
        var name = decl.Name.Name;
        var isCell = _currentClosure.CapturedLocalNames.Contains(name);

        Cell? cell = null;
        Variable? variable = null;

        if (isCell)
        {
            cell = _currentBlock.CreateCell(name);

            var temporary = CreateTemporary("LocalFunctionSelfReference");

            _currentBlock.InstructionEmitter.LoadNil(temporary);
            _currentBlock.InstructionEmitter.SetCell(cell, temporary); // allows self-reference inside the body
        }
        else
        {
            variable = _currentBlock.VariableEmitter.DeclareLocal(name);
        }

        var closure = LowerFunctionBody(decl.Parameters, decl.Body);
        var temp = CreateTemporary(decl);
        _currentBlock.InstructionEmitter.LoadClosure(closure, temp);

        if (isCell)
        {
            _currentBlock.InstructionEmitter.SetCell(cell!, temp);
        }
        else
        {
            _currentBlock.InstructionEmitter.SetLocal(temp, variable!);
        }
    }

    private void LowerFunctionParameters(List<NamedParameterSyntax> parameters, bool hasImplicitSelf)
    {
        var offset = 0;

        if (hasImplicitSelf)
        {
            // `function t:m(...)` is sugar for `function t.m(self, ...)`.
            var self = CreateTemporary("MethodSelf");
            _currentBlock.InstructionEmitter.LoadArgument(0, self);
            DeclareLocal("self", self);
            offset = 1;
        }

        for (var i = 0; i < parameters.Count; i++)
        {
            using var _ = At(parameters[i]);

            var name = parameters[i].Name;
            var temporary = CreateTemporary("FunctionParameter");
            _currentBlock.InstructionEmitter.LoadArgument(i + offset, temporary);
            DeclareLocal(name, temporary);
        }
    }

    private Closure LowerFunctionBody(
        ParameterListSyntax parameterList,
        StatementListSyntax body,
        bool hasImplicitSelf = false)
    {
        var parameters = parameterList.Parameters.ToList();
        var isVariadicArgumentPresent = parameters.LastOrDefault() is VarArgParameterSyntax;
        var namedParameters = parameters.OfType<NamedParameterSyntax>().ToList();

        var closure = new Closure(
            namedParameters.Count + (hasImplicitSelf ? 1 : 0),
            isVariadicArgumentPresent,
            _currentScope,
            _nodeCursor)
        {
            // The node being lowered is the one that declared this closure.
            Node = _nodeCursor.Node,
        };
        _currentClosure.NestedClosures.Add(closure);

        var parameterNames = namedParameters.Select(p => p.Name);

        CaptureScanner.Scan(
            hasImplicitSelf ? ["self", .. parameterNames] : parameterNames,
            body,
            out var capturedLocalNames,
            out var _
        );
        closure.CapturedLocalNames = capturedLocalNames;

        var previousClosure = _currentClosure;
        var previousBlock = _currentBlock;
        var previousScope = _currentScope;
        var previousBranchOverwrittenLocalNames = _branchOverwrittenLocalNames;

        _currentClosure = closure;
        _currentBlock = closure.AssociatedBlock;
        _currentScope = closure.AssociatedBlock.VariableEmitter;

        // A branch of an enclosing closure is not a branch of this one: an assignment
        // lowered here must not add a name to the enclosing branches' merges.
        _branchOverwrittenLocalNames = [];

        LowerFunctionParameters(namedParameters, hasImplicitSelf);
        LowerStatementList(body);

        if (_currentBlock.Terminator is null)
        {
            _currentBlock.InstructionEmitter.Return([], false);
        }

        _currentClosure = previousClosure;
        _currentBlock = previousBlock;
        _currentScope = previousScope;
        _branchOverwrittenLocalNames = previousBranchOverwrittenLocalNames;

        return closure;
    }

    private void LowerAnonymousFunctionExpression(
        AnonymousFunctionExpressionSyntax anonymousFunction,
        Variable destination)
    {
        var closure = LowerFunctionBody(
            anonymousFunction.Parameters,
            anonymousFunction.Body
        );

        _currentBlock.InstructionEmitter.LoadClosure(closure, destination);
    }

    private void LowerRepeatUntilStatement(RepeatUntilStatementSyntax repeatUntilStatement)
    {
        var overwrittenLocalNames = new HashSet<string>();
        _branchOverwrittenLocalNames.Push(overwrittenLocalNames);

        var bodyBlock = NewChildBlock();

        // The until condition sees the locals declared directly in the body,
        // so its scope is a child of the body scope rather than the outer one.
        var conditionBlock = new BasicBlock(
            _currentClosure,
            new VariableEmitter(_currentClosure, bodyBlock.VariableEmitter));
        var exitBlock = NewBlock();

        // `continue` in a repeat-until evaluates the until condition before the
        // next iteration, so it targets the condition block, not the header.
        _loopStack.Push(new LoopFrame(conditionBlock, exitBlock));

        var preLoopBlock = _currentBlock;
        _currentBlock.AddSuccessor(bodyBlock);
        _currentBlock.InstructionEmitter.Jump(bodyBlock);

        var candidateNames = new HashSet<string>();
        CaptureScanner.CollectAssignedLocalNames(repeatUntilStatement.Body, candidateNames);

        var preLoopVars = new Dictionary<string, Variable>();

        foreach (var name in candidateNames)
        {
            if (_currentScope.UseCell(name) is not null || !_currentScope.IsLocalVariable(name))
            {
                continue;
            }

            preLoopVars[name] = _currentScope.Use(name, out _, out _);
        }

        PushFrame(_currentClosure, bodyBlock.VariableEmitter);
        _currentBlock = bodyBlock;

        var placeholders = new Dictionary<string, PhiInstruction>();

        foreach (var (name, preLoopVar) in preLoopVars)
        {
            var mergedVariable = bodyBlock.CreateVariable(name);

            var phiInstruction = bodyBlock.InstructionEmitter.EmitFirst().Phi(
                [new PhiCandidate(preLoopVar, preLoopBlock)],
                mergedVariable
            );

            placeholders[name] = phiInstruction;
        }

        LowerStatementList(repeatUntilStatement.Body);

        var bodyExit = (_currentBlock, _currentScope);
        PopFrame();

        var loopFrame = _loopStack.Pop();

        if (bodyExit._currentBlock.Terminator is null)
        {
            bodyExit._currentBlock.AddSuccessor(conditionBlock);
            bodyExit._currentBlock.InstructionEmitter.Jump(conditionBlock);
        }

        // The condition merges the values from the natural body exit and from
        // every continue, then either exits or starts the next iteration.
        PushFrame(_currentClosure, conditionBlock.VariableEmitter);
        _currentBlock = conditionBlock;

        var conditionPhis = new Dictionary<string, PhiInstruction>();
        var conditionVars = new Dictionary<string, Variable>();

        foreach (var name in placeholders.Keys)
        {
            var mergedVariable = conditionBlock.CreateVariable(name);
            conditionVars[name] = mergedVariable;
            conditionPhis[name] = conditionBlock.InstructionEmitter.Phi([], mergedVariable);
        }

        var condition = LowerExpressionToTemporary(repeatUntilStatement.Condition);

        // The condition may lower to a short-circuit diamond, so the jump goes out
        // of wherever the condition ended, not necessarily the condition block.
        var conditionExitBlock = _currentBlock;
        conditionExitBlock.AddSuccessor(exitBlock);
        conditionExitBlock.AddSuccessor(bodyBlock);
        conditionExitBlock.InstructionEmitter.JumpIf(condition, exitBlock, bodyBlock);

        PopFrame();

        foreach (var (name, phiInstruction) in placeholders)
        {
            if (bodyExit._currentBlock.Successors.Contains(conditionBlock))
            {
                var bodyVar = bodyExit._currentScope.Use(name, out _, out _);
                AddPhiCandidate(conditionPhis[name], bodyVar, bodyExit._currentBlock);
            }

            foreach (var (continueBlock, continueScope) in loopFrame.ContinueExitBlocks)
            {
                var continueVar = continueScope.Use(name, out _, out _);
                AddPhiCandidate(conditionPhis[name], continueVar, continueBlock);
            }

            // The loop back-edge and the normal exit both leave from wherever the
            // condition ended, which a short-circuit diamond may move off the
            // condition block.
            phiInstruction.AddCandidate(conditionVars[name], conditionExitBlock);

            var exitCandidates = new List<PhiCandidate>
            {
                new(conditionVars[name], conditionExitBlock)
            };

            foreach (var (breakBlock, breakScope) in loopFrame.BreakExitBlocks)
            {
                var candidate = breakScope.Use(name, out _, out _);
                exitCandidates.Add(new PhiCandidate(candidate, breakBlock));
            }

            var exitMergedVariable = exitBlock.CreateVariable(name);
            exitBlock.InstructionEmitter.EmitFirst().Phi(exitCandidates, exitMergedVariable);
        }

        EmitLoopPhiNodes(bodyBlock, preLoopBlock, overwrittenLocalNames, bodyExit, exitBlock,
            loopFrame.BreakExitBlocks, loopFrame.ContinueExitBlocks,
            fullyProcessedNames: new HashSet<string>(placeholders.Keys));

        _branchOverwrittenLocalNames.Pop();
        _currentBlock = exitBlock;
    }

    private static void AddPhiCandidate(PhiInstruction phi, Variable value, BasicBlock predecessor)
    {
        if (phi.Candidates.Any(candidate => candidate.Predecessor == predecessor))
        {
            return;
        }

        phi.AddCandidate(value, predecessor);
    }

    private void LowerBreakStatement()
    {
        if (!_loopStack.TryPeek(out var loopFrame))
        {
            throw new InvalidOperationException("Break statement not within a loop.");
        }

        loopFrame.BreakExitBlocks.Add((_currentBlock, _currentScope.Snapshot()));
        _currentBlock.AddSuccessor(loopFrame.BreakTarget);
        _currentBlock.InstructionEmitter.Jump(loopFrame.BreakTarget);

    }

    private void LowerContinueStatement()
    {
        if (!_loopStack.TryPeek(out var loopFrame))
        {
            throw new InvalidOperationException("continue outside of loop.");
        }

        loopFrame.ContinueExitBlocks.Add((_currentBlock, _currentScope.Snapshot()));
        _currentBlock.AddSuccessor(loopFrame.ContinueTarget);
        _currentBlock.InstructionEmitter.Jump(loopFrame.ContinueTarget);
    }

    private void LowerDoStatement(DoStatementSyntax doStatement)
    {
        var overwrittenLocalNames = new HashSet<string>();
        var branchExitBlocks = new List<(BasicBlock block, VariableEmitter scope)>();
        _branchOverwrittenLocalNames.Push(overwrittenLocalNames);

        var entryBlock = _currentBlock;
        var bodyBlock = NewChildBlock();
        var mergeBlock = NewBlock();

        entryBlock.AddSuccessor(bodyBlock);
        entryBlock.InstructionEmitter.Jump(bodyBlock);

        PushFrame(_currentClosure, bodyBlock.VariableEmitter);
        _currentBlock = bodyBlock;

        LowerStatementList(doStatement.Body);

        MergeBlock(mergeBlock, branchExitBlocks);

        PopFrame();

        _currentBlock = mergeBlock;

        foreach (var localName in overwrittenLocalNames.Distinct())
        {
            // Some variables die at the end of their scope, thus we can just skip them.
            if (_currentScope.UseCell(localName) is not null || !_currentScope.IsLocalVariable(localName))
            {
                continue;
            }

            if (branchExitBlocks.Count == 0)
            {
                continue;
            }

            var (_, bodyExitScope) = branchExitBlocks[0];

            var bodyFinalVariable = bodyExitScope.Use(localName, out _, out _);
            var outerCurrentVariable = _currentScope.Use(localName, out _, out _);

            if (bodyFinalVariable == outerCurrentVariable)
            {
                continue; // No need to merge, variable is the same across all branches and current scope.
            }

            var mergedVariable = _currentBlock.CreateVariable(localName);
            _currentBlock.InstructionEmitter.SetLocal(bodyFinalVariable, mergedVariable);
        }

        _branchOverwrittenLocalNames.Pop();
    }

    private void LowerReturnStatement(ReturnStatementSyntax returnStatement)
    {
        var expressions = returnStatement.Expressions;

        if (expressions.Count == 0)
        {
            _currentBlock.InstructionEmitter.Return([], false);
            return;
        }

        var returnValues = new List<Variable>();
        var lastExpression = expressions.Last();

        foreach (var expression in expressions)
        {
            if (expression == lastExpression && expression is VarArgExpressionSyntax)
            {
                _currentBlock.InstructionEmitter.Return(returnValues, true);
                return;
            }

            if (expression == lastExpression && expression is FunctionCallExpressionSyntax functionCallExpression)
            {
                LowerFunctionCallExpression(functionCallExpression, [], true);
                _currentBlock.InstructionEmitter.Return(returnValues, true);
                return;
            }

            if (expression == lastExpression && expression is MethodCallExpressionSyntax methodCallExpression)
            {
                LowerMethodCallExpression(methodCallExpression, [], true);
                _currentBlock.InstructionEmitter.Return(returnValues, true);
                return;
            }

            returnValues.Add(LowerExpressionToTemporary(expression));
        }

        _currentBlock.InstructionEmitter.Return(returnValues, false);
    }

    private void LowerLocalVariableDeclarationStatement(LocalVariableDeclarationStatementSyntax localVariableDeclaration)
    {
        var names = localVariableDeclaration.Names;
        var values = localVariableDeclaration.EqualsValues?.Values.ToList();
        var maxValueIndex = values?.Count - 1 ?? -1;

        var filledRemainingVariables = false;

        for (var i = 0; i < names.Count; i++)
        {
            var name = names[i].IdentifierName.Name;
            var valueExpression = i <= maxValueIndex
                ? values![i]
                : null; // `maxValueIndex` would be -1 if `values` was null

            // "Function call on the tail" edge case
            if (
                i == maxValueIndex && valueExpression is not null
                && valueExpression is FunctionCallExpressionSyntax functionCall
            )
            {
                filledRemainingVariables = true;

                var remainingNames = names.Skip(i).ToList(); // Fills in the rest of the variables
                var temporaries = remainingNames
                    .Select(n => CreateTemporary(n))
                    .ToList();

                LowerFunctionCallExpression(
                    functionCall,
                    temporaries,
                    false
                );

                for (var j = 0; j < remainingNames.Count; j++)
                {
                    DeclareLocal(remainingNames[j].Name, temporaries[j]);
                }

                break; // All variables are filled, early exit.
            }
            else if (
                i == maxValueIndex && valueExpression is not null
                && valueExpression is MethodCallExpressionSyntax methodCall
            )
            {
                filledRemainingVariables = true;

                var remainingNames = names.Skip(i).ToList(); // Fills in the rest of the variables
                var temporaries = remainingNames
                    .Select(n => CreateTemporary(n))
                    .ToList();

                LowerMethodCallExpression(
                    methodCall,
                    temporaries,
                    false
                );

                for (var j = 0; j < remainingNames.Count; j++)
                {
                    DeclareLocal(remainingNames[j].Name, temporaries[j]);
                }

                break; // All variables are filled, early exit.
            }
            else if (i == maxValueIndex && valueExpression is not null
                && valueExpression is VarArgExpressionSyntax)
            {
                filledRemainingVariables = true;

                var remainingNames = names.Skip(i).ToList(); // Fills in the rest of the variables
                var temporaries = remainingNames
                    .Select(n => CreateTemporary(n))
                    .ToList();

                _currentBlock.InstructionEmitter.LoadVariadic(temporaries);

                for (var j = 0; j < remainingNames.Count; j++)
                {
                    DeclareLocal(remainingNames[j].Name, temporaries[j]);
                }

                break; // All variables are filled, early exit.
            }
            // Value available case
            else if (i <= maxValueIndex)
            {
                var temporary = CreateTemporary("ExpressionSyntax");

                // We use a temporary, since in cases where we do `local test = test`, assuming test is a global,
                // It'll register `test` on the rhs as global instead of a local...
                LowerExpression(
                    valueExpression!,
                    [temporary]
                );
                DeclareLocal(name, temporary);
            }
            // Empty declaration case
            else
            {
                var temporary = CreateTemporary("NilLiteralExpression");
                _currentBlock.InstructionEmitter.LoadNil(temporary);
                DeclareLocal(name, temporary);
            }
        }

        if (filledRemainingVariables || maxValueIndex + 1 == names.Count || values is null)
        {
            return;
        }

        // We don't care about literals because they don't affect runtime
        // You could call this micro optimization, but really we're just stripping the maximum of constants possible
        for (var i = names.Count; i < values.Count; i++)
        {
            var valueExpression = values![i];

            if (valueExpression is LiteralExpressionSyntax)
            {
                continue;
            }

            LowerExpressionToTemporary(valueExpression);
        }
    }

    private void LowerIfStatement(IfStatementSyntax ifStatement)
    {
        var overwrittenLocalNames = new HashSet<string>();
        var branchExitBlocks = new List<(BasicBlock block, VariableEmitter scope)>();
        _branchOverwrittenLocalNames.Push(overwrittenLocalNames);

        var mergeBlock = NewBlock();
        var elseIfBlocks = ifStatement.ElseIfClauses.Select(_ => NewBlock()).ToList(); // Pre-create blocks for else-if conditions to simplify logic
        var elseBlock = ifStatement.ElseClause is not null ? NewChildBlock() : mergeBlock;

        var ifCondition = LowerExpressionToTemporary(ifStatement.Condition);

        var falsyBlock = elseIfBlocks.Count > 0 ? elseIfBlocks[0] : elseBlock;
        var truthyBlock = CreateAndLinkChildBlock();

        _currentBlock.AddSuccessor(falsyBlock);
        _currentBlock.InstructionEmitter.JumpIf(ifCondition, truthyBlock, falsyBlock);

        var conditionCheckBlock = _currentBlock;

        PushFrame(_currentClosure, truthyBlock.VariableEmitter);

        _currentBlock = truthyBlock;

        LowerStatementList(ifStatement.Body);

        MergeBlock(mergeBlock, branchExitBlocks);

        PopFrame();

        var elseIfClauses = ifStatement.ElseIfClauses.ToList();
        BasicBlock? lastConditionBlock = null;
        VariableEmitter? lastConditionScope = null;

        for (var i = 0; i < elseIfClauses.Count; i++)
        {
            var elseIf = elseIfClauses[i];
            var conditionBlock = elseIfBlocks[i];
            var nextFalsyBlock = i + 1 < elseIfBlocks.Count ? elseIfBlocks[i + 1] : elseBlock;

            PushFrame(_currentClosure, conditionBlock.VariableEmitter);
            _currentBlock = conditionBlock;

            var elseIfCondition = LowerExpressionToTemporary(elseIf.Condition);
            var elseIfThenBlock = CreateAndLinkChildBlock();

            _currentBlock.AddSuccessor(nextFalsyBlock);
            _currentBlock.InstructionEmitter.JumpIf(elseIfCondition, elseIfThenBlock, nextFalsyBlock);

            lastConditionBlock = _currentBlock;
            lastConditionScope = _currentBlock.VariableEmitter;
            PopFrame();

            PushFrame(_currentClosure, elseIfThenBlock.VariableEmitter);
            _currentBlock = elseIfThenBlock;
            LowerStatementList(elseIf.Body);

            MergeBlock(mergeBlock, branchExitBlocks);

            PopFrame();
        }

        if (ifStatement.ElseClause is ElseClauseSyntax elseClause)
        {
            PushFrame(_currentClosure, elseBlock.VariableEmitter);
            _currentBlock = elseBlock;
            LowerStatementList(elseClause.ElseBody);

            MergeBlock(mergeBlock, branchExitBlocks);

            PopFrame();
        }
        else
        {
            var fallthrough = lastConditionBlock ?? conditionCheckBlock;
            var falsyScope = lastConditionScope ?? conditionCheckBlock.VariableEmitter;

            // The falsy path of the last branch falls through directly.
            branchExitBlocks.Add((fallthrough, falsyScope));
        }

        _currentBlock = mergeBlock;

        EmitBranchPhiNodes(branchExitBlocks, overwrittenLocalNames);
        _branchOverwrittenLocalNames.Pop();
    }

    private void LowerWhileStatement(WhileStatementSyntax whileStatement)
    {
        var overwrittenLocalNames = new HashSet<string>();
        _branchOverwrittenLocalNames.Push(overwrittenLocalNames);

        var headerBlock = NewBlock();
        var bodyBlock = NewChildBlock();
        var exitBlock = NewBlock();

        _loopStack.Push(new LoopFrame(headerBlock, exitBlock));

        var preLoopBlock = _currentBlock;
        _currentBlock.AddSuccessor(headerBlock);
        _currentBlock.InstructionEmitter.Jump(headerBlock);

        var candidateNames = new HashSet<string>();
        CaptureScanner.CollectAssignedLocalNames(whileStatement.Body, candidateNames);

        var placeholders = new Dictionary<string, PhiInstruction>();

        foreach (var name in candidateNames)
        {
            if (_currentScope.UseCell(name) is not null || !_currentScope.IsLocalVariable(name))
            {
                continue;
            }

            var preLoopVar = _currentScope.Use(name, out _, out _);

            var mergedVariable = headerBlock.CreateVariable(name);
            var phiInstruction = headerBlock.InstructionEmitter.EmitFirst().Phi(
                [new PhiCandidate(preLoopVar, preLoopBlock)],
                mergedVariable
            );

            placeholders[name] = phiInstruction;
        }

        // Body
        PushFrame(_currentClosure, bodyBlock.VariableEmitter);
        _currentBlock = bodyBlock;
        LowerStatementList(whileStatement.Body);

        if (_currentBlock.Terminator is null)
        {
            _currentBlock.AddSuccessor(headerBlock);
            _currentBlock.InstructionEmitter.Jump(headerBlock);
        }

        var bodyExit = (_currentBlock, _currentScope);
        PopFrame();

        var loopFrame = _loopStack.Pop();
        var breakExitBlocks = loopFrame.BreakExitBlocks;
        var continueExitBlocks = loopFrame.ContinueExitBlocks;

        // Back patch each placeholder with real value
        foreach (var (name, phiInstruction) in placeholders)
        {
            if (bodyExit._currentBlock.Successors.Contains(headerBlock))
            {
                var bodyVar = bodyExit._currentScope.Use(name, out _, out _);
                AddPhiCandidate(phiInstruction, bodyVar, bodyExit._currentBlock);
            }

            foreach (var (continueBlock, continueScope) in continueExitBlocks)
            {
                var continueVar = continueScope.Use(name, out _, out _);
                AddPhiCandidate(phiInstruction, continueVar, continueBlock);
            }
        }

        PushFrame(_currentClosure, headerBlock.VariableEmitter);
        _currentBlock = headerBlock;

        var condition = LowerExpressionToTemporary(whileStatement.Condition);

        // The condition may lower to a short-circuit diamond, so the jump goes out
        // of wherever the condition ended, not necessarily the header block.
        var conditionExitBlock = _currentBlock;
        conditionExitBlock.AddSuccessor(bodyBlock);
        conditionExitBlock.AddSuccessor(exitBlock);
        conditionExitBlock.InstructionEmitter.JumpIf(condition, bodyBlock, exitBlock);
        PopFrame();

        EmitLoopPhiNodes(headerBlock, preLoopBlock, overwrittenLocalNames, bodyExit, exitBlock,
            breakExitBlocks, continueExitBlocks, headerPlaceholders: placeholders,
            conditionExitBlock: conditionExitBlock);

        _branchOverwrittenLocalNames.Pop();
        _currentBlock = exitBlock;
    }

    private void EmitBranchPhiNodes(
        List<(BasicBlock block, VariableEmitter scope)> branchExits,
        IEnumerable<string> overwrittenLocalNames
    )
    {
        foreach (var localName in overwrittenLocalNames.Distinct())
        {
            // Some variables die at the end of their scope, thus we can just skip them.
            if (_currentScope.UseCell(localName) is not null || !_currentScope.IsLocalVariable(localName))
            {
                continue;
            }

            // Nothing to merge without an incoming edge.
            if (branchExits.Count == 0)
            {
                continue;
            }

            // A single way into the merge needs no phi: the name simply keeps the
            // value that branch left it in, which is what the enclosing construct
            // reads when it looks the name up again.
            if (branchExits.Count == 1)
            {
                var (_, scope) = branchExits[0];
                _currentBlock.VariableEmitter.Rebind(localName, scope.UseInOuterScope(localName, _currentScope));
                continue;
            }

            var candidates = new List<PhiCandidate>(branchExits.Count);

            foreach (var (exitBlock, scope) in branchExits)
            {
                var candidate = scope.UseInOuterScope(localName, _currentScope);
                candidates.Add(new PhiCandidate(candidate, exitBlock));
            }

            var mergedVariable = _currentBlock.CreateVariable(localName);
            _currentBlock.InstructionEmitter.Phi(candidates, mergedVariable);
        }
    }

    private void EmitLoopPhiNodes(
        BasicBlock headerBlock,
        BasicBlock preLoopBlock,
        IEnumerable<string> overwrittenNames,
        (BasicBlock block, VariableEmitter scope) bodyExit,
        BasicBlock exitBlock,
        List<(BasicBlock block, VariableEmitter scope)> breakExitBlocks,
        List<(BasicBlock block, VariableEmitter scope)> continueExitBlocks,
        IReadOnlySet<string>? fullyProcessedNames = null,
        IReadOnlyDictionary<string, PhiInstruction>? headerPlaceholders = null,
        BasicBlock? conditionExitBlock = null
    )
    {
        foreach (var name in overwrittenNames.Distinct())
        {
            // Names whose header AND exit phis were both built by the caller (repeat-until).
            if (fullyProcessedNames is not null && fullyProcessedNames.Contains(name))
            {
                continue;
            }

            if (_currentScope.UseCell(name) is not null || !_currentScope.IsLocalVariable(name))
            {
                continue;
            }

            Variable loopMergedVariable;

            if (headerPlaceholders is not null
                && headerPlaceholders.TryGetValue(name, out var placeholder))
            {
                // The header phi already exists and its back-edge/continue candidates
                // were wired by the caller. Only the exit side is still missing, so
                // reuse the header phi's destination as the value on the normal
                // (header -> exit) edge.
                loopMergedVariable = placeholder.Destination;
            }
            else
            {
                var preLoopVar = _currentScope.Use(name, out _, out _);
                var bodyVar = bodyExit.scope.UseInOuterScope(name, _currentScope);

                var candidates = new List<PhiCandidate> { new(preLoopVar, preLoopBlock) };

                if (bodyExit.block.Successors.Contains(headerBlock))
                {
                    candidates.Add(new PhiCandidate(bodyVar, bodyExit.block));
                }

                foreach (var (continueBlock, continueScope) in continueExitBlocks)
                {
                    var continueVar = continueScope.UseInOuterScope(name, _currentScope);
                    candidates.Add(new PhiCandidate(continueVar, continueBlock));
                }

                loopMergedVariable = preLoopVar;

                if (candidates.Count > 1)
                {
                    var mergedVariable = headerBlock.CreateVariable(name);
                    headerBlock.InstructionEmitter.EmitFirst().Phi(candidates, mergedVariable);
                    loopMergedVariable = mergedVariable;
                }
            }

            if (breakExitBlocks.Count > 0)
            {
                // The normal exit edge leaves from wherever the condition jump was
                // emitted, which a short-circuit diamond may move off the header.
                var exitCandidates = new List<PhiCandidate>
            {
                new(loopMergedVariable, conditionExitBlock ?? headerBlock)
            };

                foreach (var (breakBlock, breakScope) in breakExitBlocks)
                {
                    var candidate = breakScope.UseInOuterScope(name, _currentScope);
                    exitCandidates.Add(new PhiCandidate(candidate, breakBlock));
                }

                // Rebinds `name` in the enclosing scope, so code after the loop
                // (including an outer loop's `if found then break end`) reads the
                // exit phi instead of the header phi.
                var exitMergedVariable = exitBlock.CreateVariable(name);
                exitBlock.InstructionEmitter
                    .EmitFirst()
                    .Phi(exitCandidates, exitMergedVariable);
            }
        }
    }

    private void LowerAssignmentStatement(AssignmentStatementSyntax assignmentStatement)
    {
        var variables = assignmentStatement.Variables;
        var values = assignmentStatement.EqualsValues?.Values.ToList();
        var maxValueIndex = values?.Count - 1 ?? -1;
        var sources = new Variable[variables.Count];

        var filledRemainingVariables = false;

        for (var i = 0; i < variables.Count; i++)
        {
            var valueExpression = i <= maxValueIndex
                ? values![i]
                : null; // `maxValueIndex` would be -1 if `values` was null

            // "Function call on the tail" edge case
            if (
                i == maxValueIndex && valueExpression is not null
                && valueExpression is FunctionCallExpressionSyntax functionCall
            )
            {
                filledRemainingVariables = true;
                var remainingVariables = variables.Skip(i);
                int remainingVariablesCount = remainingVariables.Count();
                var temporariesList = CreateVariablesFromTargets(
                    remainingVariables
                );

                Debug.Assert(temporariesList.Count == remainingVariablesCount);
                LowerFunctionCallExpression(
                    functionCall,
                    temporariesList,
                    false
                );

                for (var j = 0; j < remainingVariablesCount; j++)
                {
                    sources[i + j] = temporariesList[j];
                }

                break; // All variables are filled, early exit.
            }
            else if (
                i == maxValueIndex && valueExpression is not null
                && valueExpression is MethodCallExpressionSyntax methodCall
            )
            {
                filledRemainingVariables = true;
                var remainingVariables = variables.Skip(i);
                int remainingVariablesCount = remainingVariables.Count();
                var temporariesList = CreateVariablesFromTargets(
                    remainingVariables
                );

                Debug.Assert(temporariesList.Count == remainingVariablesCount);
                LowerMethodCallExpression(
                    methodCall,
                    temporariesList,
                    false
                );

                for (var j = 0; j < remainingVariablesCount; j++)
                {
                    sources[i + j] = temporariesList[j];
                }

                break; // All variables are filled, early exit.
            }
            else if (i == maxValueIndex && valueExpression is not null
                && valueExpression is VarArgExpressionSyntax)
            {
                filledRemainingVariables = true;
                var remainingVariables = variables.Skip(i);
                int remainingVariablesCount = remainingVariables.Count();
                var temporariesList = CreateVariablesFromTargets(
                    remainingVariables
                );

                Debug.Assert(temporariesList.Count == remainingVariablesCount);

                _currentBlock.InstructionEmitter.LoadVariadic(
                    temporariesList
                );

                for (var j = 0; j < remainingVariablesCount; j++)
                {
                    sources[i + j] = temporariesList[j];
                }

                break; // All variables are filled, early exit.
            }
            // Value available case
            else if (i <= maxValueIndex)
            {
                sources[i] = LowerExpressionToTemporary(valueExpression!);
            }
            // Empty declaration case
            else
            {
                var source = CreateTemporary("NilLiteralExpression");
                _currentBlock.InstructionEmitter.LoadNil(source);
                sources[i] = source;
            }
        }

        // Evaluate all RHS values before any LHS write.
        for (var i = 0; i < variables.Count; i++)
        {
            EmitVariableAssignment((VariableExpressionSyntax)variables[i], sources[i]);
        }

        if (filledRemainingVariables || maxValueIndex + 1 == variables.Count)
        {
            return;
        }

        Debug.Assert(values is not null, "The values list cannot be null.");

        for (var i = variables.Count; i < values.Count; i++)
        {
            var valueExpression = values![i];

            if (valueExpression is LiteralExpressionSyntax)
            {
                continue;
            }

            LowerExpressionToTemporary(valueExpression);
        }
    }

    private void LowerCompoundAssignmentStatement(CompoundAssignmentStatementSyntax compoundAssignmentStatement)
    {
        var operatorType = GetOperatorTypeFromCompoundToken(compoundAssignmentStatement.AssignmentOperatorToken);
        var variableExpression = (VariableExpressionSyntax)compoundAssignmentStatement.Variable;

        if (variableExpression is ElementAccessExpressionSyntax elementAccessExpression)
        {
            LowerCompoundAssignmentOnElementAccess(
                elementAccessExpression,
                compoundAssignmentStatement.Expression,
                operatorType);
            return;
        }

        if (variableExpression is MemberAccessExpressionSyntax memberAccessExpression)
        {
            LowerCompoundAssignmentOnMemberAccess(
                memberAccessExpression,
                compoundAssignmentStatement.Expression,
                operatorType);
            return;
        }

        var left = CreateTemporary(compoundAssignmentStatement.Variable);
        LowerExpression(variableExpression, [left]);

        var right = LowerExpressionToTemporary(compoundAssignmentStatement.Expression);

        var result = CreateTemporary(compoundAssignmentStatement);


        _currentBlock.InstructionEmitter.Binary(left, right, operatorType, result);

        EmitVariableAssignment(variableExpression, result);
    }

    private void LowerCompoundAssignmentOnElementAccess(
        ElementAccessExpressionSyntax elementAccessExpression,
        ExpressionSyntax rightExpression,
        Operator operatorType)
    {
        var table = LowerExpressionToTemporary(elementAccessExpression.Expression);
        var key = LowerExpressionToTemporary(elementAccessExpression.KeyExpression);

        var left = CreateTemporary(elementAccessExpression);
        _currentBlock.InstructionEmitter.GetTable(table, key, left);

        var right = LowerExpressionToTemporary(rightExpression);
        var result = CreateTemporary(elementAccessExpression);
        _currentBlock.InstructionEmitter.Binary(left, right, operatorType, result);

        _currentBlock.InstructionEmitter.SetTable(table, key, result);
    }

    private void LowerCompoundAssignmentOnMemberAccess(
        MemberAccessExpressionSyntax memberAccessExpression,
        ExpressionSyntax rightExpression,
        Operator operatorType)
    {
        var table = LowerExpressionToTemporary(memberAccessExpression.Expression);
        var key = CreateTemporary(memberAccessExpression);
        _currentBlock.InstructionEmitter.LoadString((string)memberAccessExpression.MemberName.Value!, key);

        var left = CreateTemporary(memberAccessExpression);
        _currentBlock.InstructionEmitter.GetTable(table, key, left);

        var right = LowerExpressionToTemporary(rightExpression);
        var result = CreateTemporary(memberAccessExpression);
        _currentBlock.InstructionEmitter.Binary(left, right, operatorType, result);

        _currentBlock.InstructionEmitter.SetTable(table, key, result);
    }

    // Function that helps us avoid writing duplicate code
    private void EmitVariableAssignment(VariableExpressionSyntax variableExpression, Variable source)
    {
        using var _ = At(variableExpression);

        switch (variableExpression)
        {
            case IdentifierNameSyntax identifierName:
                {
                    var name = identifierName.Name;

                    if (GetCell(name) is Cell cell)
                    {
                        _currentBlock.InstructionEmitter.SetCell(cell, source);
                        return;
                    }

                    if (_currentScope.IsLocalVariable(name))
                    {
                        if (_branchOverwrittenLocalNames.Count > 0 && !_currentScope.IsDefinedInCurrentScope(name))
                        {
                            foreach (var overwrittenNames in _branchOverwrittenLocalNames)
                            {
                                overwrittenNames.Add(name);
                            }
                        }

                        var newLocalVariable = _currentBlock.CreateVariable(name);
                        _currentBlock.InstructionEmitter.SetLocal(source, newLocalVariable);
                        return;
                    }

                    _currentBlock.InstructionEmitter.SetGlobal(source, name);
                    return;
                }

            case ElementAccessExpressionSyntax elementAccessExpression:
                LowerElementAccessExpression(elementAccessExpression, source, true);
                return;

            case MemberAccessExpressionSyntax memberAccessExpression:
                LowerMemberAccessExpression(memberAccessExpression, source, true);
                return;
        }

        throw new UnreachableException();
    }

    private void LowerExpression(ExpressionSyntax expression, List<Variable> destinations)
    {
        using var _ = At(expression);

        switch (expression)
        {
            case LiteralExpressionSyntax literal:
                Debug.Assert(destinations.Count == 1);
                LowerLiteralExpression(literal, destinations[0]);
                return;

            case InterpolatedStringExpressionSyntax interpolated:
                Debug.Assert(destinations.Count == 1);
                LowerInterpolatedStringExpression(interpolated, destinations[0]);
                return;

            case VariableExpressionSyntax variable:
                Debug.Assert(destinations.Count == 1);

                switch (variable)
                {
                    case ElementAccessExpressionSyntax elementAccessExpression:
                        LowerElementAccessExpression(elementAccessExpression, destinations[0], false);
                        return;

                    case IdentifierNameSyntax identifierName:
                        LowerIdentifierNameExpression(identifierName, destinations[0]);
                        return;

                    case MemberAccessExpressionSyntax memberAccessExpression:
                        LowerMemberAccessExpression(memberAccessExpression, destinations[0], false);
                        return;
                }

                throw new UnreachableException();

            case FunctionCallExpressionSyntax functionCall:
                LowerFunctionCallExpression(functionCall, destinations, false);
                return;

            case MethodCallExpressionSyntax methodCall:
                LowerMethodCallExpression(methodCall, destinations, false);
                return;

            case UnaryExpressionSyntax unaryExpression:
                Debug.Assert(destinations.Count == 1);
                LowerUnaryExpression(unaryExpression, destinations[0]);
                return;

            case BinaryExpressionSyntax binaryExpression:
                Debug.Assert(destinations.Count == 1);
                LowerBinaryExpression(binaryExpression, destinations[0]);
                return;

            case TableConstructorExpressionSyntax tableConstructorExpression:
                Debug.Assert(destinations.Count == 1);
                LowerTableConstructorExpression(tableConstructorExpression, destinations[0]);
                return;

            case ParenthesizedExpressionSyntax parenthesizedExpression:
                Debug.Assert(destinations.Count == 1);
                var expr = UnwrapExpression(parenthesizedExpression);
                LowerExpression(expr, [destinations[0]]);
                return;

            case IfExpressionSyntax ifExpression:
                Debug.Assert(destinations.Count == 1);
                LowerIfExpression(ifExpression, destinations[0]);
                return;

            case AnonymousFunctionExpressionSyntax anonymousFunctionExpression:
                Debug.Assert(destinations.Count == 1);
                LowerAnonymousFunctionExpression(anonymousFunctionExpression, destinations[0]);
                return;

            case VarArgExpressionSyntax:
                LowerVarArgExpression(destinations);
                return;

            // A type cast only constrains the type checker; the value is untouched.
            case TypeCastExpressionSyntax typeCastExpression:
                LowerExpression(typeCastExpression.Expression, destinations);
                return;

            default:
                throw new NotImplementedException($"Expression type {expression.GetType().Name} not supported.");
        }
    }

    private void LowerIfExpression(IfExpressionSyntax ifExpression, Variable destination)
    {
        var branchCandidates = new List<PhiCandidate>(2 + ifExpression.ElseIfClauses.Count);
        var mergeBlock = NewBlock();

        var elseIfBlocks = ifExpression.ElseIfClauses.Select(_ => NewBlock()).ToList(); // Pre-create blocks for else-if conditions to simplify logic
        var elseBlock = NewChildBlock();

        var ifCondition = LowerExpressionToTemporary(ifExpression.Condition);
        var falsyBlock = elseIfBlocks.Count > 0 ? elseIfBlocks[0] : elseBlock;
        var truthyBlock = CreateAndLinkChildBlock();

        _currentBlock.AddSuccessor(falsyBlock);
        _currentBlock.InstructionEmitter.JumpIf(ifCondition, truthyBlock, falsyBlock);

        PushFrame(_currentClosure, truthyBlock.VariableEmitter);
        _currentBlock = truthyBlock;

        var truthyValue = LowerExpressionToTemporary(ifExpression.TrueValue);
        branchCandidates.Add(new PhiCandidate(truthyValue, _currentBlock));

        _currentBlock.AddSuccessor(mergeBlock);
        _currentBlock.InstructionEmitter.Jump(mergeBlock);
        PopFrame();

        var elseIfClauses = ifExpression.ElseIfClauses.ToList();

        for (var i = 0; i < elseIfClauses.Count; i++)
        {
            var elseIf = elseIfClauses[i];
            var condBlock = elseIfBlocks[i];
            var nextFalsy = i + 1 < elseIfBlocks.Count ? elseIfBlocks[i + 1] : elseBlock;

            PushFrame(_currentClosure, condBlock.VariableEmitter);
            _currentBlock = condBlock;

            var elseIfCondition = LowerExpressionToTemporary(elseIf.Condition);
            var elseIfThenBlock = CreateAndLinkChildBlock();

            _currentBlock.AddSuccessor(nextFalsy);
            _currentBlock.InstructionEmitter.JumpIf(elseIfCondition, elseIfThenBlock, nextFalsy);
            PopFrame();

            PushFrame(_currentClosure, elseIfThenBlock.VariableEmitter);
            _currentBlock = elseIfThenBlock;

            var elseIfValue = LowerExpressionToTemporary(elseIf.Value);
            branchCandidates.Add(new PhiCandidate(elseIfValue, _currentBlock));

            _currentBlock.AddSuccessor(mergeBlock);
            _currentBlock.InstructionEmitter.Jump(mergeBlock);
            PopFrame();
        }

        PushFrame(_currentClosure, elseBlock.VariableEmitter);
        _currentBlock = elseBlock;

        var falsyValue = LowerExpressionToTemporary(ifExpression.FalseValue);
        branchCandidates.Add(new PhiCandidate(falsyValue, _currentBlock));

        _currentBlock.AddSuccessor(mergeBlock);
        _currentBlock.InstructionEmitter.Jump(mergeBlock);
        PopFrame();

        _currentBlock = mergeBlock;
        _currentBlock.InstructionEmitter.Phi(branchCandidates, destination);
    }

    // isSetting is for assignments
    private void LowerMemberAccessExpression(
        MemberAccessExpressionSyntax memberAccessExpression,
        Variable destinationOrValue,
        bool isSetting)
    {
        var table = LowerExpressionToTemporary(memberAccessExpression.Expression);
        var key = CreateTemporary(memberAccessExpression);

        _currentBlock.InstructionEmitter.LoadString((string)memberAccessExpression.MemberName.Value!, key);

        if (isSetting)
        {
            _currentBlock.InstructionEmitter.SetTable(table, key, destinationOrValue);
        }
        else
        {
            _currentBlock.InstructionEmitter.GetTable(table, key, destinationOrValue);
        }
    }

    // isSetting is for assignments
    private void LowerElementAccessExpression(
        ElementAccessExpressionSyntax elementAccessExpression,
        Variable destinationOrValue,
        bool isSetting)
    {
        var table = LowerExpressionToTemporary(elementAccessExpression.Expression);
        var key = LowerExpressionToTemporary(elementAccessExpression.KeyExpression);


        if (isSetting)
        {
            _currentBlock.InstructionEmitter.SetTable(table, key, destinationOrValue);
        }
        else
        {
            _currentBlock.InstructionEmitter.GetTable(table, key, destinationOrValue);
        }
    }

    private void LowerTableConstructorExpression(
        TableConstructorExpressionSyntax tableConstructorExpression,
        Variable destination)
    {
        int size = tableConstructorExpression.Fields.Count(f => f is UnkeyedTableFieldSyntax);
        _currentBlock.InstructionEmitter.NewTable(destination, size);

        int i = 1; // Lists are 1-based

        foreach (var field in tableConstructorExpression.Fields)
        {
            using var _ = At(field);

            switch (field)
            {
                case ExpressionKeyedTableFieldSyntax expressionKeyed:
                    {
                        var key = LowerExpressionToTemporary(expressionKeyed.Key);
                        var value = LowerExpressionToTemporary(expressionKeyed.Value);
                        _currentBlock.InstructionEmitter.SetTable(destination, key, value);
                    }

                    break;

                case IdentifierKeyedTableFieldSyntax identifierKeyed:
                    {
                        var key = CreateTemporary(identifierKeyed);
                        _currentBlock.InstructionEmitter.LoadString(identifierKeyed.Identifier.Text, key);

                        var value = LowerExpressionToTemporary(identifierKeyed.Value);
                        _currentBlock.InstructionEmitter.SetTable(destination, key, value);
                    }

                    break;

                case UnkeyedTableFieldSyntax unkeyed:
                    {
                        // { 1 } is implicitly { [1] = 1 }
                        var key = CreateTemporary(unkeyed);
                        _currentBlock.InstructionEmitter.LoadNumber(i, key);

                        Variable value;

                        if ((unkeyed.Value is not FunctionCallExpressionSyntax
                            && unkeyed.Value is not MethodCallExpressionSyntax
                            && unkeyed.Value is not VarArgExpressionSyntax)
                            || i != size)
                        {
                            value = LowerExpressionToTemporary(unkeyed.Value);
                            _currentBlock.InstructionEmitter.SetTable(destination, key, value);
                            i++;
                            break;
                        }

                        // Variadic arguments expand in the last list position.
                        if (unkeyed.Value is VarArgExpressionSyntax)
                        {
                            _currentBlock.InstructionEmitter.AppendListVariadic(destination);
                            break;
                        }

                        // "Function call on the tail" edge case for table constructors
                        if (unkeyed.Value is FunctionCallExpressionSyntax functionCallExpression)
                        {
                            LowerFunctionCallExpression(functionCallExpression, [], true);
                        }
                        else if (unkeyed.Value is MethodCallExpressionSyntax methodCallExpression)
                        {
                            LowerMethodCallExpression(methodCallExpression, [], true);
                        }
                        else
                        {
                            throw new UnreachableException();
                        }

                        _currentBlock.InstructionEmitter.AppendListVariadic(destination);
                        break;
                    }
            }
        }
    }

    private void LowerUnaryExpression(UnaryExpressionSyntax unaryExpression, Variable destination)
    {
        var operand = LowerExpressionToTemporary(unaryExpression.Operand);
        var operatorType = GetOperatorTypeFromToken(unaryExpression.OperatorToken);

        _currentBlock.InstructionEmitter.Unary(operand, operatorType, destination);
    }

    private void LowerBinaryExpression(BinaryExpressionSyntax binaryExpression, Variable destination)
    {
        var operatorType = GetOperatorTypeFromToken(binaryExpression.OperatorToken);

        // Luau evaluates `and`/`or` lazily: the RHS runs only when the LHS
        // truthiness requires it, and the result is the selected operand, so nil
        // and false stay distinct. Lowering both operands up front would run the
        // RHS unconditionally, so these branch on the LHS and join with a phi.
        if (operatorType is Operator.And or Operator.Or)
        {
            LowerShortCircuitBinaryExpression(binaryExpression, destination, operatorType);
            return;
        }

        var left = LowerExpressionToTemporary(binaryExpression.Left);
        var right = LowerExpressionToTemporary(binaryExpression.Right);

        _currentBlock.InstructionEmitter.Binary(left, right, operatorType, destination);
    }

    private void LowerShortCircuitBinaryExpression(
        BinaryExpressionSyntax binaryExpression,
        Variable destination,
        Operator operatorType)
    {
        var left = LowerExpressionToTemporary(binaryExpression.Left);
        var leftExitBlock = _currentBlock;

        var rhsBlock = NewChildBlock();
        var mergeBlock = NewBlock();

        // `and`: a truthy LHS evaluates the RHS, a falsy LHS carries the LHS to the
        // join. `or` swaps the arms. The phi is identical either way; only the jump
        // targets swap, and each arm's exit block is captured after lowering it so
        // nested short-circuits join through their own merge block.
        var truthyTarget = operatorType == Operator.And ? rhsBlock : mergeBlock;
        var falsyTarget = operatorType == Operator.And ? mergeBlock : rhsBlock;

        leftExitBlock.AddSuccessor(rhsBlock);
        leftExitBlock.AddSuccessor(mergeBlock);
        leftExitBlock.InstructionEmitter.JumpIf(left, truthyTarget, falsyTarget);

        PushFrame(_currentClosure, rhsBlock.VariableEmitter);
        _currentBlock = rhsBlock;

        var right = LowerExpressionToTemporary(binaryExpression.Right);
        var rightExitBlock = _currentBlock;

        rightExitBlock.AddSuccessor(mergeBlock);
        rightExitBlock.InstructionEmitter.Jump(mergeBlock);
        PopFrame();

        _currentBlock = mergeBlock;
        _currentBlock.InstructionEmitter.Phi(
            [new PhiCandidate(left, leftExitBlock), new PhiCandidate(right, rightExitBlock)],
            destination);
    }

    private void LowerIdentifierNameExpression(
        IdentifierNameSyntax identifierNameExpression,
        Variable destination)
    {
        var name = identifierNameExpression.Name;

        if (GetCell(name) is Cell cell)
        {
            _currentBlock.InstructionEmitter.LoadCell(cell, destination);
            return;
        }

        if (_currentScope.IsLocalVariable(name))
        {
            var variable = _currentScope.Use(name, out _, out _);
            _currentBlock.InstructionEmitter.SetLocal(variable, destination);
            return;
        }

        _currentBlock.InstructionEmitter.GetGlobal(name, destination);
    }

    private void LowerInterpolatedStringExpression(
        InterpolatedStringExpressionSyntax interpolatedExpression,
        Variable destination)
    {
        int argumentCount = interpolatedExpression.Contents.Where(p => p is InterpolationSyntax).Count();

        // Simple interpolated string case
        if (argumentCount == 0)
        {
            if (interpolatedExpression.Contents.Count == 0)
            {
                _currentBlock.InstructionEmitter.LoadString("", destination);
                return;
            }

            var loneStringPart = ((InterpolatedStringTextSyntax)interpolatedExpression.Contents.First()); // It will always be InterpolatedStringTextSyntax.
            var stringConstant = (string)loneStringPart.TextToken.Value!;

            _currentBlock.InstructionEmitter.LoadString(stringConstant, destination);
            return;
        }

        var arguments = new List<Variable>(argumentCount); // To prevent list re-allocations
        var templateBuilder = new StringBuilder();

        foreach (var part in interpolatedExpression.Contents)
        {
            switch (part)
            {
                case InterpolatedStringTextSyntax textPart:
                    templateBuilder.Append(((string)textPart.TextToken.Value!).Replace("%", "%%")); // Escape for string format
                    break;

                case InterpolationSyntax expressionPart:
                    templateBuilder.Append("%*");
                    arguments.Add(LowerExpressionToTemporary(expressionPart.Expression));
                    break;
            }
        }

        var templateVariable = CreateTemporary(interpolatedExpression);
        _currentBlock.InstructionEmitter.LoadString(templateBuilder.ToString(), templateVariable);

        _currentBlock.InstructionEmitter.NameCall(
            templateVariable,
            "format",
            arguments,
            [destination],
            false,
            false
        );
    }

    private void LowerFunctionCallExpression(
        FunctionCallExpressionSyntax functionCallExpression,
        List<Variable> destinations,
        bool setsVariadic)
    {
        // We will lower to a fastcall during an optimization pass
        var callee = LowerExpressionToTemporary(functionCallExpression.Expression);
        var (arguments, usesVariadic) = LowerFunctionCallArgument(functionCallExpression.Argument);
        _currentBlock.InstructionEmitter.Call(
            callee,
            arguments,
            destinations,
            usesVariadic,
            setsVariadic
        );
    }

    private void LowerMethodCallExpression(
        MethodCallExpressionSyntax methodCallExpression,
        List<Variable> destinations,
        bool setsVariadic)
    {
        var callee = LowerExpressionToTemporary(methodCallExpression.Expression);
        var (arguments, usesVariadic) = LowerFunctionCallArgument(methodCallExpression.Argument);
        _currentBlock.InstructionEmitter.NameCall(
            callee,
            (string)methodCallExpression.Identifier.Value!,
            arguments,
            destinations,
            usesVariadic,
            setsVariadic
        );
    }

    // Returns the list of arguments, and whether the argument list uses variadic arguments (varargs or a function call on the tail)
    private (List<Variable>, bool) LowerFunctionCallArgument(FunctionArgumentSyntax functionArgument)
    {
        switch (functionArgument)
        {
            case ExpressionListFunctionArgumentSyntax expressionList:
                var arguments = new List<Variable>(expressionList.Expressions.Count);
                var usesVariadic = false;
                var lastExpression = expressionList.Expressions.LastOrDefault();

                foreach (var expr in expressionList.Expressions)
                {
                    if (expr == lastExpression && expr is VarArgExpressionSyntax)
                    {
                        usesVariadic = true;
                        break;
                    }

                    // We handle the case where the last argument is a function call in the
                    // "function call on the tail" edge case
                    // In that case, we must mark the call as using variadic arguments
                    if ((expr is not FunctionCallExpressionSyntax
                        && expr is not MethodCallExpressionSyntax)
                        || expr != lastExpression)
                    {
                        arguments.Add(LowerExpressionToTemporary(expr));
                        continue;
                    }

                    // var arg is the last argument of the function
                    if (expr is VarArgExpressionSyntax)
                    {
                        usesVariadic = true;
                    }

                    if (expr is FunctionCallExpressionSyntax functionCallExpression)
                    {
                        LowerFunctionCallExpression(functionCallExpression, [], true);
                        usesVariadic = true;
                    }
                    else if (expr is MethodCallExpressionSyntax methodCallExpression)
                    {
                        LowerMethodCallExpression(methodCallExpression, [], true);
                        usesVariadic = true;
                    }
                }

                return (arguments, usesVariadic);

            case StringFunctionArgumentSyntax stringArgument:
                return ([LowerExpressionToTemporary(stringArgument.Expression)], false);

            case TableConstructorFunctionArgumentSyntax tableCtorArgument:
                return ([LowerExpressionToTemporary(tableCtorArgument.TableConstructor)], false);
        }

        throw new UnreachableException();
    }

    private void LowerLiteralExpression(LiteralExpressionSyntax literalExpression, Variable destination)
    {
        switch (literalExpression.Kind())
        {
            case SyntaxKind.StringLiteralExpression:
                _currentBlock.InstructionEmitter.LoadString((string)literalExpression.Token.Value!, destination);
                break;

            case SyntaxKind.NumericalLiteralExpression:
                // Integer-suffixed literals (`5i`) come back from Loretta as Complex
                // (value in the imaginary part); `5LL`/`5ull` come back as long/ulong.
                switch (literalExpression.Token.Value)
                {
                    case long integerValue:
                        _currentBlock.InstructionEmitter.LoadInteger(integerValue, destination);
                        break;

                    case ulong unsignedValue:
                        _currentBlock.InstructionEmitter.LoadInteger((long)unsignedValue, destination);
                        break;

                    case System.Numerics.Complex complexValue when complexValue.Real == 0:
                        _currentBlock.InstructionEmitter.LoadInteger((long)complexValue.Imaginary, destination);
                        break;

                    default:
                        _currentBlock.InstructionEmitter.LoadNumber(
                            (double)literalExpression.Token.Value!,
                            destination);
                        break;
                }

                break;

            case SyntaxKind.NilLiteralExpression:
                _currentBlock.InstructionEmitter.LoadNil(destination);
                break;

            case SyntaxKind.TrueLiteralExpression or SyntaxKind.FalseLiteralExpression:
                _currentBlock.InstructionEmitter.LoadBoolean((bool)literalExpression.Token.Value!, destination);
                break;

            default:
                // TODO: Switch to UnreachableException when we implement them all.
                throw new NotImplementedException($"Literal type {literalExpression.GetType().Name} not supported.");
        }
    }

    private static Operator GetOperatorTypeFromToken(SyntaxToken token)
    {
        return token.Kind() switch
        {
            SyntaxKind.PlusToken => Operator.Plus,
            SyntaxKind.MinusToken => Operator.Minus,
            SyntaxKind.StarToken => Operator.Multiply,
            SyntaxKind.SlashToken => Operator.Divide,
            SyntaxKind.SlashSlashToken => Operator.FloorDivide,
            SyntaxKind.HatToken => Operator.Pow,
            SyntaxKind.PercentToken => Operator.Mod,
            SyntaxKind.OrKeyword => Operator.Or,
            SyntaxKind.DotDotToken => Operator.Concat,
            SyntaxKind.EqualsEqualsToken => Operator.EqualEqual,
            SyntaxKind.TildeEqualsToken => Operator.NotEqual,
            SyntaxKind.GreaterThanToken => Operator.GreaterThan,
            SyntaxKind.GreaterThanEqualsToken => Operator.GreaterThanOrEqual,
            SyntaxKind.LessThanToken => Operator.LessThan,
            SyntaxKind.LessThanEqualsToken => Operator.LessThanOrEqual,
            SyntaxKind.HashToken => Operator.Length,
            SyntaxKind.NotKeyword => Operator.Not,
            SyntaxKind.AndKeyword => Operator.And,

            _ => throw new NotImplementedException($"Operator token {token.GetType().Name} is not supported.")
        };
    }

    private Cell? GetCell(string name)
    {
        if (_currentScope.UseCell(name) is not Cell cell)
        {
            return null;
        }

        if (cell.DeclaringClosure != _currentClosure)
        {
            _currentClosure.Upvalues.Add(cell);
        }

        return cell;
    }

    private static Operator GetOperatorTypeFromCompoundToken(SyntaxToken token)
    {
        return token.Kind() switch
        {
            SyntaxKind.PlusEqualsToken => Operator.Plus,
            SyntaxKind.MinusEqualsToken => Operator.Minus,
            SyntaxKind.StarEqualsToken => Operator.Multiply,
            SyntaxKind.SlashEqualsToken => Operator.Divide,
            SyntaxKind.SlashSlashEqualsToken => Operator.FloorDivide,
            SyntaxKind.PercentEqualsToken => Operator.Mod,
            SyntaxKind.HatEqualsToken => Operator.Pow,
            SyntaxKind.DotDotEqualsToken => Operator.Concat,

            _ => throw new NotImplementedException($"Compound operator token {token.Kind()} is not supported.")
        };
    }

    private void PushFrame(Closure closure, VariableEmitter scope)
    {
        _contextStack.Push(new ContextFrame(_currentClosure, _currentBlock, _currentScope));
        _currentClosure = closure;

        _currentScope = scope;
    }

    private void PopFrame()
    {
        var previousContext = _contextStack.Pop();
        _currentClosure = previousContext.Closure;
        _currentBlock = previousContext.Block;
        _currentScope = previousContext.Scope;
    }

    private List<Variable> CreateVariablesFromNames(IEnumerable<LocalDeclarationNameSyntax> identifierNames)
    {
        var variables = new List<Variable>(identifierNames.Count());
        variables.AddRange(identifierNames.Select(identifierName =>
            _currentBlock.VariableEmitter.DeclareLocal(identifierName.Name)
        ));
        return variables;
    }

    private void DeclareLocal(string name, Variable value)
    {
        if (_currentClosure.CapturedLocalNames.Contains(name))
        {
            var cell = _currentBlock.CreateCell(name);

            _currentBlock.InstructionEmitter.SetCell(cell, value);

            return;
        }

        _currentBlock.InstructionEmitter.SetLocal(value, _currentBlock.VariableEmitter.DeclareLocal(name));
    }

    private void DeclareLoopVariable(string name, Variable value, BasicBlock declaringBlock)
    {
        if (_currentClosure.CapturedLocalNames.Contains(name))
        {
            var cell = declaringBlock.CreateCell(name);

            declaringBlock.InstructionEmitter.SetCell(cell, value);
            return;
        }

        declaringBlock.InstructionEmitter.SetLocal(value, declaringBlock.VariableEmitter.DeclareLocal(name));
    }

    // Designed for assignments
    private List<Variable> CreateVariablesFromTargets(IEnumerable<ExpressionSyntax> targets)
    {
        var variables = new List<Variable>();

        foreach (var target in targets)
        {
            variables.Add(CreateTemporary(target));
        }

        return variables;
    }

    private Variable LowerExpressionToTemporary(ExpressionSyntax expression)
    {
        var variable = CreateTemporary(expression);
        LowerExpression(expression, [variable]);

        return variable;
    }

    private static ExpressionSyntax UnwrapExpression(ExpressionSyntax expression)
    {
        return expression is ParenthesizedExpressionSyntax paren
            ? UnwrapExpression(paren.Expression)
            : expression;
    }

    // We must always finalize a variable, or the DFG may break!
    private Variable CreateTemporary(LuaSyntaxNode expression)
    {
        var name = expression?.GetType().Name;

        return new Variable($"temp_{name}_{RandomGuid()}");
    }

    private Variable CreateTemporary(string type)
    {
        return new Variable($"temp_{type}_{RandomGuid()}");
    }

    private static string RandomGuid()
    {
        return Guid.NewGuid().ToString("B");
    }
}