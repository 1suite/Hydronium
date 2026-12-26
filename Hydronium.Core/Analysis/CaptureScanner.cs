using Loretta.CodeAnalysis;
using Loretta.CodeAnalysis.Lua.Syntax;

namespace Hydronium.Core.Analysis;

/// <summary>
/// Scans Luau syntax to find which locals a function body captures or lets escape.
/// </summary>
public static class CaptureScanner
{
    /// <summary>
    /// Collects the free (captured) and escaping-assigned names of a function body, given its parameter names.
    /// </summary>
    /// <param name="parameterNames">Names of the function's parameters, treated as bound locals.</param>
    /// <param name="body">The function body to scan.</param>
    /// <param name="capturedLocalNames">Output: names of enclosing locals the body reads (captured).</param>
    /// <param name="escapingNames">Output: names assigned without a local declaration that escape to outer scopes.</param>
    public static void Scan(
        IEnumerable<string> parameterNames,
        StatementListSyntax body,
        out HashSet<string> capturedLocalNames,
        out HashSet<string> escapingNames)
    {
        var scope = new ScopeStack();

        foreach (var p in parameterNames)
        {
            scope.Bind(p);
        }

        capturedLocalNames = [];
        escapingNames = [];
        CollectFreeVariables(body, scope, capturedLocalNames, escapingNames);
    }

    private sealed class ScopeStack
    {
        private readonly Stack<HashSet<string>> _frames = new();

        public ScopeStack()
        {
            _frames.Push([]);
        }

        public void Push()
        {
            _frames.Push([]);
        }

        public void Pop()
        {
            _frames.Pop();
        }

        public void Bind(string name)
        {
            _frames.Peek().Add(name);
        }

        public bool IsBound(string name)
        {
            return _frames.Any(f => f.Contains(name));
        }
    }

    /// <summary>
    /// Collects names assigned without a local declaration in <paramref name="node"/> (globals or captured locals).
    /// </summary>
    /// <param name="node">The statement list to scan.</param>
    /// <param name="assignedNames">Output set filled with names assigned without a declaration.</param>
    public static void CollectAssignedLocalNames(StatementListSyntax node, HashSet<string> assignedNames)
    {
        CollectAssignedLocalNames(node, assignedNames, new ScopeStack());
    }

    private static void CollectAssignedLocalNames(
        StatementListSyntax node,
        HashSet<string> assignedNames,
        ScopeStack scope)
    {
        foreach (var statement in node.Statements)
        {
            switch (statement)
            {
                case LocalVariableDeclarationStatementSyntax localDecl:
                    foreach (var n in localDecl.Names)
                    {
                        scope.Bind(n.IdentifierName.Name);
                    }

                    break;

                case AssignmentStatementSyntax assignment:
                    foreach (var target in assignment.Variables)
                    {
                        if (target is IdentifierNameSyntax id && !scope.IsBound(id.Name))
                        {
                            assignedNames.Add(id.Name);
                        }
                    }

                    break;

                case CompoundAssignmentStatementSyntax compound:
                    if (compound.Variable is IdentifierNameSyntax cid && !scope.IsBound(cid.Name))
                    {
                        assignedNames.Add(cid.Name);
                    }

                    break;

                case IfStatementSyntax ifStmt:
                    scope.Push();
                    CollectAssignedLocalNames(ifStmt.Body, assignedNames, scope);
                    scope.Pop();

                    foreach (var elseIf in ifStmt.ElseIfClauses)
                    {
                        scope.Push();
                        CollectAssignedLocalNames(elseIf.Body, assignedNames, scope);
                        scope.Pop();
                    }

                    if (ifStmt.ElseClause is { } elseClause)
                    {
                        scope.Push();
                        CollectAssignedLocalNames(elseClause.ElseBody, assignedNames, scope);
                        scope.Pop();
                    }

                    break;

                case WhileStatementSyntax w:
                    scope.Push();
                    CollectAssignedLocalNames(w.Body, assignedNames, scope);
                    scope.Pop();
                    break;

                case RepeatUntilStatementSyntax r:
                    scope.Push();
                    CollectAssignedLocalNames(r.Body, assignedNames, scope);
                    scope.Pop();
                    break;

                case DoStatementSyntax d:
                    scope.Push();
                    CollectAssignedLocalNames(d.Body, assignedNames, scope);
                    scope.Pop();
                    break;

                case NumericForStatementSyntax nf:
                    scope.Push();
                    scope.Bind(nf.Identifier.Name);
                    CollectAssignedLocalNames(nf.Body, assignedNames, scope);
                    scope.Pop();
                    break;

                case GenericForStatementSyntax gf:
                    scope.Push();

                    foreach (var id in gf.Identifiers)
                    {
                        scope.Bind(id.Name);
                    }

                    CollectAssignedLocalNames(gf.Body, assignedNames, scope);
                    scope.Pop();
                    break;
            }
        }
    }


    private static void CollectFreeVariables(
        SyntaxNode node,
        ScopeStack scope,
        HashSet<string> capturedLocalNames,
        HashSet<string> escapingNames)
    {
        switch (node)
        {
            case IdentifierNameSyntax identifierName:
                {
                    if (!scope.IsBound(identifierName.Name))
                    {
                        escapingNames.Add(identifierName.Name);
                    }

                    return;
                }

            case AnonymousFunctionExpressionSyntax anonymousFunctionExpression:
                {
                    ScanNestedVariables(
                        anonymousFunctionExpression.Parameters,
                        anonymousFunctionExpression.Body,
                        hasImplicitSelf: false,
                        out _,
                        out var nestedEscaping);
                    MergeNestedVariables(scope, capturedLocalNames, escapingNames, nestedEscaping);
                    return;
                }

            case LocalFunctionDeclarationStatementSyntax localFuncDeclarationStatement:
                {
                    scope.Bind(localFuncDeclarationStatement.Name.Name);
                    ScanNestedVariables(
                        localFuncDeclarationStatement.Parameters,
                        localFuncDeclarationStatement.Body,
                        hasImplicitSelf: false,
                        out _,
                        out var nestedEscaping);
                    MergeNestedVariables(scope, capturedLocalNames, escapingNames, nestedEscaping);
                    return;
                }

            case FunctionDeclarationStatementSyntax functionDeclarationStatement:
                {
                    CollectFreeVariablesFromFunctionName(functionDeclarationStatement.Name, scope, escapingNames);
                    ScanNestedVariables(
                        functionDeclarationStatement.Parameters,
                        functionDeclarationStatement.Body,
                        hasImplicitSelf: functionDeclarationStatement.Name is MethodFunctionNameSyntax,
                        out _,
                        out var nestedEscaping);
                    MergeNestedVariables(scope, capturedLocalNames, escapingNames, nestedEscaping);
                    return;
                }

            case LocalVariableDeclarationStatementSyntax localDeclarationStatement:
                {
                    if (localDeclarationStatement.EqualsValues is not null)
                    {
                        foreach (var value in localDeclarationStatement.EqualsValues.Values)
                        {
                            CollectFreeVariables(value, scope, capturedLocalNames, escapingNames);
                        }
                    }

                    foreach (var n in localDeclarationStatement.Names)
                    {
                        scope.Bind(n.IdentifierName.Name);
                    }

                    return;
                }

            case NumericForStatementSyntax numericForStatement:
                {
                    var numFor = numericForStatement;
                    CollectFreeVariables(numFor.InitialValue, scope, capturedLocalNames, escapingNames);
                    CollectFreeVariables(numFor.FinalValue, scope, capturedLocalNames, escapingNames);

                    if (numFor.StepValue is not null)
                    {
                        CollectFreeVariables(numFor.StepValue, scope, capturedLocalNames, escapingNames);
                    }

                    scope.Push();
                    scope.Bind(numFor.Identifier.Name);
                    CollectFreeVariables(numFor.Body, scope, capturedLocalNames, escapingNames);
                    scope.Pop();
                    return;
                }

            case GenericForStatementSyntax genericForStatement:
                {
                    foreach (var e in genericForStatement.Expressions)
                    {
                        CollectFreeVariables(e, scope, capturedLocalNames, escapingNames);
                    }

                    scope.Push();

                    foreach (var n in genericForStatement.Identifiers)
                    {
                        scope.Bind(n.Name);
                    }

                    CollectFreeVariables(genericForStatement.Body, scope, capturedLocalNames, escapingNames);
                    scope.Pop();
                    return;
                }

            case IfStatementSyntax ifStatement:
                {
                    CollectFreeVariables(ifStatement.Condition, scope, capturedLocalNames, escapingNames);
                    scope.Push();
                    CollectFreeVariables(ifStatement.Body, scope, capturedLocalNames, escapingNames);
                    scope.Pop();

                    foreach (var elseIf in ifStatement.ElseIfClauses)
                    {
                        CollectFreeVariables(elseIf.Condition, scope, capturedLocalNames, escapingNames);
                        scope.Push();
                        CollectFreeVariables(elseIf.Body, scope, capturedLocalNames, escapingNames);
                        scope.Pop();
                    }

                    if (ifStatement.ElseClause is not null)
                    {
                        scope.Push();
                        CollectFreeVariables(
                            ifStatement.ElseClause.ElseBody,
                            scope,
                            capturedLocalNames,
                            escapingNames);
                        scope.Pop();
                    }

                    return;
                }

            case WhileStatementSyntax whileStatement:
                {
                    var whileStmt = whileStatement;
                    CollectFreeVariables(whileStmt.Condition, scope, capturedLocalNames, escapingNames);
                    scope.Push();
                    CollectFreeVariables(whileStmt.Body, scope, capturedLocalNames, escapingNames);
                    scope.Pop();
                    return;
                }

            case RepeatUntilStatementSyntax repeatUntilStatement:
                {
                    scope.Push();
                    CollectFreeVariables(repeatUntilStatement.Body, scope, capturedLocalNames, escapingNames);
                    CollectFreeVariables(repeatUntilStatement.Condition, scope, capturedLocalNames, escapingNames);
                    scope.Pop();
                    return;
                }

            case DoStatementSyntax doStatement:
                {
                    scope.Push();
                    CollectFreeVariables(doStatement.Body, scope, capturedLocalNames, escapingNames);
                    scope.Pop();
                    return;
                }

            case StatementListSyntax statementList:
                {
                    foreach (var statement in statementList.Statements)
                    {
                        CollectFreeVariables(statement, scope, capturedLocalNames, escapingNames);
                    }

                    return;
                }

            default:
                {
                    foreach (var child in node.ChildNodes())
                    {
                        CollectFreeVariables(child, scope, capturedLocalNames, escapingNames);
                    }

                    return;
                }
        }
    }

    private static void ScanNestedVariables(
        ParameterListSyntax parameters,
        StatementListSyntax body,
        bool hasImplicitSelf,
        out HashSet<string> capturedLocalNames,
        out HashSet<string> escapingNames)
    {
        var names = parameters.Parameters.OfType<NamedParameterSyntax>().Select(p => p.Name);
        Scan(hasImplicitSelf ? ["self", .. names] : names, body, out capturedLocalNames, out escapingNames);
    }

    private static void MergeNestedVariables(
        ScopeStack outerScope,
        HashSet<string> outerCapturedLocalNames,
        HashSet<string> outerEscapingNames,
        HashSet<string> nestedEscapingNames)
    {
        foreach (var name in nestedEscapingNames)
        {
            if (outerScope.IsBound(name))
            {
                outerCapturedLocalNames.Add(name);
            }
            else
            {
                outerEscapingNames.Add(name);
            }
        }
    }

    private static void CollectFreeVariablesFromFunctionName(
        FunctionNameSyntax name,
        ScopeStack scope,
        HashSet<string> escapingNames)
    {
        switch (name)
        {
            case SimpleFunctionNameSyntax simpleFunctionName:
                if (!scope.IsBound(simpleFunctionName.Name.Text))
                {
                    escapingNames.Add(simpleFunctionName.Name.Text);
                }

                return;

            case MemberFunctionNameSyntax memberFunctionName:
                CollectFreeVariablesFromFunctionName(memberFunctionName.BaseName, scope, escapingNames);
                return;

            case MethodFunctionNameSyntax methodFunctionName:
                CollectFreeVariablesFromFunctionName(methodFunctionName.BaseName, scope, escapingNames);
                return;
        }
    }
}