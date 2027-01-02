using Hydronium.Core;

namespace Hydronium.Emitters.Luau;

// A piece of a folded expression. Values and cells are rendered by the writer,
// so a folded expression can reference variables (and captured locals) whose
// names the writer assigns, and folds compose when a value is folded into an
// expression that is folded again.
/// <summary>
/// A piece of a folded Luau expression.
/// </summary>
public abstract record LuauExpressionPart;

/// <summary>
/// Raw text in a folded expression.
/// </summary>
public sealed record LuauText(string Value) : LuauExpressionPart;

// A value printed where an operator of `MinimumPrecedence` (or a prefix position
// when `RequirePrefix`) stands, which decides whether it needs parentheses.
/// <summary>
/// A variable printed where an operator of a given precedence stands; decides parenthesization.
/// </summary>
public sealed record LuauValue(
    Variable Variable,
    int MinimumPrecedence,
    bool RequirePrefix) : LuauExpressionPart;

// A captured local, printed by its name: the writer owns the name and the
// declaration that puts it in scope of the closures reading it.
/// <summary>
/// A captured local, printed by the name the writer assigns it.
/// </summary>
public sealed record LuauCell(Cell Cell) : LuauExpressionPart;

// A parameter of the closure being written, printed by the name the writer gives
// it: `a0` normally, a short pooled name when minifying.
/// <summary>
/// A parameter, printed by the name the writer gives it.
/// </summary>
public sealed record LuauParameter(int Index) : LuauExpressionPart;

// A table constructor whose table is only read once, printed where that read
// is instead of in a local of its own.
/// <summary>
/// A table constructor printed inline at its single read.
/// </summary>
public sealed record LuauLiteral(IReadOnlyList<LuauTableEntry> Entries) : LuauExpressionPart;

// A call whose single result is read once, printed where that read is instead
// of in a local of its own: `return f(x)` rather than `local v = f(x)` + `return v`.
public sealed record LuauFoldedCall(LuauCall Call) : LuauExpressionPart;

// An expression the emitter folded into the instruction that consumes it.
// `Precedence` is the Luau operator precedence of its text, and `IsPrefix` says
// whether the text is a valid call callee or subscript base.
/// <summary>
/// An expression the emitter folded into the instruction that consumes it.
/// </summary>
public sealed record LuauExpression(IReadOnlyList<LuauExpressionPart> Parts, int Precedence, bool IsPrefix)
{
    // nil, booleans, numbers, strings and table constructors: atoms, but not
    // prefix expressions, so `"abc":upper()` needs the parentheses added.
    /// <summary>
    /// Builds an atom expression (a literal; not usable as a call callee without parentheses).
    /// </summary>
    /// <param name="text">The literal text.</param>
    /// <returns>The expression.</returns>
    public static LuauExpression Atom(string text)
    {
        return new([new LuauText(text)], LuauWriter.AtomPrecedence, IsPrefix: false);
    }

    // A name, a call or an index expression: usable anywhere.
    /// <summary>
    /// Builds a reference expression (a name, call or index; usable anywhere).
    /// </summary>
    /// <param name="text">The reference text.</param>
    /// <returns>The expression.</returns>
    public static LuauExpression Reference(string text)
    {
        return new([new LuauText(text)], LuauWriter.AtomPrecedence, IsPrefix: true);
    }

    // A table constructor, which is an atom but not a prefix expression.
    /// <summary>
    /// Builds a table-constructor expression.
    /// </summary>
    /// <param name="entries">The entries of the constructor.</param>
    /// <returns>The expression.</returns>
    public static LuauExpression Literal(IReadOnlyList<LuauTableEntry> entries)
    {
        return new([new LuauLiteral(entries)], LuauWriter.AtomPrecedence, IsPrefix: false);
    }

    // A read of a captured local, which is a name and therefore a prefix expression.
    /// <summary>
    /// Builds an expression reading a captured local.
    /// </summary>
    /// <param name="cell">The cell to read.</param>
    /// <returns>The expression.</returns>
    public static LuauExpression Cell(Cell cell)
    {
        return new([new LuauCell(cell)], LuauWriter.AtomPrecedence, IsPrefix: true);
    }

    // A read of a parameter, which is a name and therefore a prefix expression.
    /// <summary>
    /// Builds an expression reading a parameter of the closure being written.
    /// </summary>
    /// <param name="index">The parameter's index.</param>
    /// <returns>The expression.</returns>
    public static LuauExpression Parameter(int index)
    {
        return new([new LuauParameter(index)], LuauWriter.AtomPrecedence, IsPrefix: true);
    }

    /// <summary>
    /// Collects every variable this expression reads.
    /// </summary>
    /// <returns>The operand variables.</returns>
    public IEnumerable<Variable> GetOperands()
    {
        return Parts.SelectMany(GetOperands);
    }

    private static IEnumerable<Variable> GetOperands(LuauExpressionPart part)
    {
        switch (part)
        {
            case LuauValue value:
                return [value.Variable];

            case LuauLiteral literal:
                var operands = new List<Variable>();

                foreach (var entry in literal.Entries)
                {
                    if (entry.Key is { } key)
                    {
                        operands.Add(key);
                    }

                    operands.Add(entry.Value);
                }

                return operands;

            case LuauFoldedCall foldedCall:
                var callOperands = new List<Variable>();
                CollectCallOperands(foldedCall.Call, callOperands);
                return callOperands;
            default:
                return [];
        }
    }

    private static void CollectCallOperands(LuauCall call, List<Variable> operands)
    {
        if (call.Callee is { } callee)
        {
            operands.Add(callee);
        }

        operands.AddRange(call.Arguments);
        if (call.VariadicArgument is { } variadicArg)
        {
            CollectCallOperands(variadicArg, operands);
        }
    }
}

// A call the emitter moved into the header of a generic for, which turns
// `local i, s, c = ipairs(t)` + `for k, v in i, s, c` into the idiomatic
// `for k, v in ipairs(t)`.
/// <summary>
/// A call, possibly moved into a generic-for header.
/// </summary>
public sealed record LuauCall(
    string? BuiltIn,
    string? Method,
    Variable? Callee,
    IReadOnlyList<Variable> Arguments,
    LuauCall? VariadicArgument = null);

// One entry of a table literal. A null key appends the value at the next array
// index, which is the `{ 1, 2, 3 }` form, and `Name` is the field name of a string
// key that can be printed as one: `{ a = 1 }` instead of `{ ["a"] = 1 }`.
/// <summary>
/// One entry of a table literal: a null key appends at the next array index; Name is the field name of a string key.
/// </summary>
public readonly record struct LuauTableEntry(Variable? Key, Variable Value, string? Name = null);