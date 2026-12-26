using System.Globalization;
using System.Reflection.Metadata;
using System.Text;

using Hydronium.Core;
using Hydronium.Core.Instructions;

namespace Hydronium.Emitters;

/// <summary>
/// Text writer with indentation and literal helpers; base class of all target writers.
/// </summary>
public abstract class IWriter
{
    private const string IndentUnit = "    ";
    private readonly StringBuilder _sb = new();
    private int _indent;
    private bool _lineStart = true;

    /// <summary>
    /// Whether to write for size: no indentation, `,`/`=` instead of `, `/` = `, and the
    /// whole output on a single line, keeping only the separators the tokens need.
    /// </summary>
    public bool Minify { get; set; }

    // Separators, narrowed down when writing for size.
    /// <summary>
    /// The separator between list items: `, ` or `,`.
    /// </summary>
    protected string Comma => Minify ? "," : ", ";

    /// <summary>
    /// The spaces around an operator: ` ` or nothing.
    /// </summary>
    protected string Space => Minify ? string.Empty : " ";

    /// <summary>
    /// The text around an assignment's `=`: ` = ` or `=`.
    /// </summary>
    protected string EqualsSign => Minify ? "=" : " = ";

    /// <summary>
    /// Whether two adjacent characters have to stay apart, because joining them would
    /// merge the tokens: two word characters (`local a` + `a = 1`), a number followed by
    /// a dot, or two dashes, which would start a comment.
    /// </summary>
    /// <param name="left">The last character of the left text.</param>
    /// <param name="right">The first character of the right text.</param>
    /// <returns>Whether a separator is required between them.</returns>
    public static bool NeedsSeparator(char left, char right)
    {
        if (IsWordChar(left) && IsWordChar(right))
        {
            return true;
        }

        if (left == '-' && right == '-')
        {
            return true;
        }

        // `1..2` reads as a number and a field access, not as a concatenation.
        return (left == '.' && (right == '.' || char.IsAsciiDigit(right)))
            || (char.IsAsciiDigit(left) && right == '.');
    }

    private static bool IsWordChar(char c)
    {
        return char.IsAsciiLetterOrDigit(c) || c == '_';
    }

    // Joins two texts with an operator, keeping a space only where dropping it would
    // merge the tokens (`a - -b` is not `a--b`).
    /// <summary>
    /// Joins `left`, an operator and `right`, with no space around the operator when minifying.
    /// </summary>
    /// <param name="left">The left operand.</param>
    /// <param name="operatorText">The operator's text.</param>
    /// <param name="right">The right operand.</param>
    /// <returns>The operator expression.</returns>
    protected string Operate(string left, string operatorText, string right)
    {
        return Minify ? Join(Join(left, operatorText), right) : $"{left} {operatorText} {right}";
    }

    /// <summary>
    /// Joins two texts with no separator unless the tokens would merge.
    /// </summary>
    /// <param name="left">The left text.</param>
    /// <param name="right">The right text.</param>
    /// <returns>The joined text.</returns>
    protected static string Join(string left, string right)
    {
        return left.Length > 0 && right.Length > 0 && NeedsSeparator(left[^1], right[0])
            ? $"{left} {right}"
            : left + right;
    }

    // Literal helpers
    /// <summary>
    /// Formats an integer literal, parenthesizing negative values.
    /// </summary>
    /// <param name="value">The value to format.</param>
    /// <returns>The literal text.</returns>
    public static string Integer(long value)
    {
        return value < 0
            ? $"({value.ToString(System.Globalization.CultureInfo.InvariantCulture)}i)"
            : value.ToString(System.Globalization.CultureInfo.InvariantCulture) + "i";
    }

    /// <summary>
    /// Formats a double literal, writing special values as (0/0), (1/0), (-1/0).
    /// </summary>
    /// <param name="value">The value to format.</param>
    /// <returns>The literal text.</returns>
    public static string Double(double value)
    {
        if (double.IsNaN(value))
        {
            return "(0/0)";
        }

        if (double.IsPositiveInfinity(value))
        {
            return "(1/0)";
        }

        if (double.IsNegativeInfinity(value))
        {
            return "(-1/0)";
        }

        var text = value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

        return value < 0 ? $"({text})" : text;
    }

    /// <summary>
    /// Formats a boolean literal.
    /// </summary>
    /// <param name="value">The value to format.</param>
    /// <returns>The text "true" or "false".</returns>
    public static string Bool(bool value)
    {
        return value ? "true" : "false";
    }

    /// <summary>
    /// Wraps a string in double quotes after escaping it.
    /// </summary>
    /// <param name="value">The raw string.</param>
    /// <returns>The quoted literal.</returns>
    public static string Quote(string value)
    {
        return string.Concat("\"", Escape(value), "\"");
    }

    /// <summary>
    /// Escapes a string for use inside a quoted literal.
    /// </summary>
    /// <param name="value">The raw string.</param>
    /// <returns>The escaped text.</returns>
    public static string Escape(string value)
    {
        int i = 0;

        while (i < value.Length && !NeedsEscape(value[i]))
        {
            i++;
        }

        if (i == value.Length)
        {
            return value;
        }

        var sb = new StringBuilder(value.Length + 8);
        sb.Append(value, 0, i);

        for (; i < value.Length; i++)
        {
            char c = value[i];

            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;

                case '"': sb.Append("\\\""); break;

                case '\n': sb.Append("\\n"); break;

                case '\r': sb.Append("\\r"); break;

                case '\t': sb.Append("\\t"); break;

                default:
                    if (NeedsEscape(c))
                    {
                        sb.Append("\\x").Append(((int)c).ToString("x2", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }

                    break;
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Runs an action when the scope is disposed.
    /// </summary>
    public sealed class OnDispose(Action action) : IDisposable
    {
        /// <summary>
        /// Runs the action.
        /// </summary>
        public void Dispose()
        {
            action();
        }
    }

    /// <summary>
    /// Writes raw text.
    /// </summary>
    /// <param name="s">The text to write.</param>
    /// <returns>This writer, for chaining.</returns>
    public IWriter Write(string s)
    {
        BeginLine();
        _sb.Append(s);
        return this;
    }

    /// <summary>
    /// Writes a single character.
    /// </summary>
    /// <param name="c">The character to write.</param>
    /// <returns>This writer, for chaining.</returns>
    public IWriter Write(char c)
    {
        BeginLine();
        _sb.Append(c);
        return this;
    }

    /// <summary>
    /// Writes an integer literal.
    /// </summary>
    /// <param name="n">The value to write.</param>
    /// <returns>This writer, for chaining.</returns>
    public IWriter Write(long n)
    {
        BeginLine();
        _sb.Append(Integer(n));
        return this;
    }

    /// <summary>
    /// Writes a double literal.
    /// </summary>
    /// <param name="d">The value to write.</param>
    /// <returns>This writer, for chaining.</returns>
    public IWriter Write(double d)
    {
        BeginLine();
        _sb.Append(Double(d));
        return this;
    }

    /// <summary>
    /// Ends the current line.
    /// </summary>
    /// <returns>This writer, for chaining.</returns>
    public IWriter WriteLine()
    {
        _sb.AppendLine();
        _lineStart = true;
        return this;
    }

    /// <summary>
    /// Writes text followed by a newline.
    /// </summary>
    /// <param name="s">The text to write.</param>
    /// <returns>This writer, for chaining.</returns>
    public IWriter WriteLine(string s)
    {
        return Write(s).WriteLine();
    }

    /// <summary>
    /// Writes items separated by a separator.
    /// </summary>
    /// <param name="items">The items to write.</param>
    /// <param name="write">Callback that writes one item.</param>
    /// <param name="separator">The text written between items.</param>
    /// <returns>This writer, for chaining.</returns>
    public IWriter WriteList<T>(IEnumerable<T> items, Action<T> write, string separator = ", ")
    {
        bool first = true;

        foreach (var item in items)
        {
            if (!first)
            {
                Write(separator);
            }

            write(item);
            first = false;
        }

        return this;
    }

    /// <summary>
    /// Increases indentation until the returned scope is disposed.
    /// </summary>
    /// <returns>A scope that restores the previous indentation on dispose.</returns>
    public IDisposable Indent()
    {
        _indent++;
        return new Scope(this);
    }

    /// <summary>
    /// Resets the buffer and the indentation.
    /// </summary>
    public virtual void Clear()
    {
        _sb.Clear();
        _indent = 0;
        _lineStart = true;
    }

    /// <inheritdoc/>
    public override string ToString()
    {
        return Minify ? Compact() : _sb.ToString();
    }

    // Joins the written lines into one, dropping indentation and the line ends and
    // putting a separator back only where two tokens would otherwise merge. Nothing
    // else is needed: Luau separates statements with whitespace alone.
    private string Compact()
    {
        StringBuilder? compact = null;
        string? previous = null;

        foreach (var raw in _sb.ToString().Split('\n'))
        {
            var line = raw.Trim();

            if (line.Length == 0)
            {
                continue;
            }

            if (previous is null)
            {
                compact = new StringBuilder(line);
                previous = line;
                continue;
            }

            compact!.Append(NeedsSeparator(previous[^1], line[0]) ? " " : string.Empty).Append(line);
            previous = line;
        }

        return compact?.ToString() ?? string.Empty;
    }

    // Drops the last written line when it is exactly `text`, which lets a writer
    // skip a trailing statement a scope close already implies (a `continue` that
    // ends a loop body, for instance).
    protected bool TryDropLastLine(string text)
    {
        int end = _sb.Length;

        while (end > 0 && _sb[end - 1] is '\n' or '\r')
        {
            end--;
        }

        int start = end;

        while (start > 0 && _sb[start - 1] != '\n')
        {
            start--;
        }

        int content = start;

        while (content < end && _sb[content] is ' ' or '\t')
        {
            content++;
        }

        if (content >= end || string.CompareOrdinal(_sb.ToString(content, end - content), text) != 0)
        {
            return false;
        }

        _sb.Length = start;
        _lineStart = true;

        return true;
    }

    // Position just past the last written character, so a writer can come back to
    // it: a structure whose arms print nothing has to vanish from the text again.
    protected int Length => _sb.Length;

    // A statement separator is only legal between statements of the same block.
    protected char PreviousLineEnd => _sb.Length > Environment.NewLine.Length
        ? _sb[_sb.Length - Environment.NewLine.Length - 1]
        : '\0';

    protected void TruncateTo(int length)
    {
        _sb.Length = length;
        _lineStart = true;
    }

    // Whether anything but a comment was written since `start`, which is how an
    // arm that printed nothing is told apart from one that printed statements.
    protected bool WroteStatementAfter(int start)
    {
        for (int i = start; i < _sb.Length; i++)
        {
            char c = _sb[i];

            if (c is ' ' or '\t' or '\r' or '\n')
            {
                continue;
            }

            if (c == '-' && i + 1 < _sb.Length && _sb[i + 1] == '-')
            {
                while (i < _sb.Length && _sb[i] != '\n')
                {
                    i++;
                }

                continue;
            }

            return true;
        }

        return false;
    }

    // Structure

    /// <summary>
    /// Writes a closure as a function definition.
    /// </summary>
    /// <param name="closure">The closure to write.</param>
    /// <param name="blocks">The blocks to emit, in order.</param>
    /// <param name="destination">The variable the closure value is assigned to, if any.</param>
    /// <returns>A scope that closes the function on dispose.</returns>
    public abstract IDisposable WriteClosure(
        Closure closure,
        IReadOnlyList<BasicBlock> blocks,
        Variable? destination);

    /// <summary>
    /// Writes one basic block.
    /// </summary>
    /// <param name="block">The block to write.</param>
    /// <returns>A scope that closes the block on dispose.</returns>
    public abstract IDisposable WriteBlock(BasicBlock block);

    // Instructions

    /// <summary>
    /// Writes destination = nil.
    /// </summary>
    /// <param name="destination">The variable receiving nil.</param>
    public abstract void WriteLoadNil(Variable destination);

    /// <summary>
    /// Writes destination = a string constant.
    /// </summary>
    /// <param name="value">The string constant.</param>
    /// <param name="destination">The variable receiving it.</param>
    public abstract void WriteLoadString(string value, Variable destination);

    /// <summary>
    /// Writes destination = a number constant.
    /// </summary>
    /// <param name="value">The number constant.</param>
    /// <param name="destination">The variable receiving it.</param>
    public abstract void WriteLoadNumber(double value, Variable destination);

    /// <summary>
    /// Writes destination = an integer constant.
    /// </summary>
    /// <param name="value">The integer constant.</param>
    /// <param name="destination">The variable receiving it.</param>
    public abstract void WriteLoadInteger(long value, Variable destination);

    /// <summary>
    /// Writes destination = a boolean constant.
    /// </summary>
    /// <param name="value">The boolean constant.</param>
    /// <param name="destination">The variable receiving it.</param>
    public abstract void WriteLoadBoolean(bool value, Variable destination);


    /// <summary>
    /// Writes destination = a global.
    /// </summary>
    /// <param name="global">The global's name.</param>
    /// <param name="destination">The variable receiving its value.</param>
    public abstract void WriteGetGlobal(string global, Variable destination);

    /// <summary>
    /// Writes a global = a value.
    /// </summary>
    /// <param name="source">The value to write.</param>
    /// <param name="global">The global's name.</param>
    public abstract void WriteSetGlobal(Variable source, string global);

    /// <summary>
    /// Writes destination = table[key].
    /// </summary>
    /// <param name="table">The table being indexed.</param>
    /// <param name="key">The key.</param>
    /// <param name="destination">The variable receiving the value.</param>
    public abstract void WriteGetTable(Variable table, Variable key, Variable destination);

    /// <summary>
    /// Writes table[key] = value.
    /// </summary>
    /// <param name="table">The table being indexed.</param>
    /// <param name="key">The key.</param>
    /// <param name="value">The value stored.</param>
    public abstract void WriteSetTable(Variable table, Variable key, Variable value);

    /// <summary>
    /// Writes destination = source.
    /// </summary>
    /// <param name="source">The value to copy.</param>
    /// <param name="destination">The local to set.</param>
    public abstract void WriteSetLocal(Variable source, Variable destination);

    /// <summary>
    /// Writes destination = a new table.
    /// </summary>
    /// <param name="destination">The variable receiving the table.</param>
    /// <param name="size">Array-size hint.</param>
    public abstract void WriteNewTable(Variable destination, int size);

    /// <summary>
    /// Appends values onto a table.
    /// </summary>
    /// <param name="table">The table to append to.</param>
    /// <param name="sources">The values to append.</param>
    public abstract void WriteAppendList(Variable table, IEnumerable<Variable> sources);

    /// <summary>
    /// Appends the trailing variadic arguments onto a table.
    /// </summary>
    /// <param name="table">The table to append to.</param>
    public abstract void WriteAppendListVariadic(Variable table);

    /// <summary>
    /// Writes destination = a captured cell's value.
    /// </summary>
    /// <param name="cell">The captured cell to read.</param>
    /// <param name="destination">The variable receiving the value.</param>
    public abstract void WriteLoadCell(Cell cell, Variable destination);

    /// <summary>
    /// Writes a captured cell = a value.
    /// </summary>
    /// <param name="cell">The captured cell to write.</param>
    /// <param name="source">The value to store.</param>
    public abstract void WriteSetCell(Cell cell, Variable source);

    /// <summary>
    /// Writes destination = operator target.
    /// </summary>
    /// <param name="target">The operand.</param>
    /// <param name="operator">The operator to apply.</param>
    /// <param name="destination">The variable receiving the result.</param>
    public abstract void WriteUnary(Variable target, Operator @operator, Variable destination);

    /// <summary>
    /// Writes destination = left operator right.
    /// </summary>
    /// <param name="left">The left operand.</param>
    /// <param name="right">The right operand.</param>
    /// <param name="operator">The operator to apply.</param>
    /// <param name="destination">The variable receiving the result.</param>
    public abstract void WriteBinary(Variable left, Variable right, Operator @operator, Variable destination);

    /// <summary>
    /// Writes a call of a function value.
    /// </summary>
    /// <param name="callee">The function value to call.</param>
    /// <param name="arguments">The call arguments.</param>
    /// <param name="destinations">The variables receiving the results.</param>
    /// <param name="usesVariadic">Whether the variadic arguments are passed along.</param>
    /// <param name="setsVariadic">Whether the results fill the variadic slots.</param>
    public abstract void WriteCall(
        Variable callee,
        IEnumerable<Variable> arguments,
        IEnumerable<Variable> destinations,
        bool usesVariadic,
        bool setsVariadic);

    /// <summary>
    /// Writes a direct call to a built-in function.
    /// </summary>
    /// <param name="builtIn">The built-in to call.</param>
    /// <param name="arguments">The call arguments.</param>
    /// <param name="destinations">The variables receiving the results.</param>
    /// <param name="usesVariadic">Whether the variadic arguments are passed along.</param>
    /// <param name="setsVariadic">Whether the results fill the variadic slots.</param>
    public abstract void WriteFastCall(
        BuiltIn builtIn,
        IEnumerable<Variable> arguments,
        IEnumerable<Variable> destinations,
        bool usesVariadic,
        bool setsVariadic);

    /// <summary>
    /// Writes a method call callee:method(arguments).
    /// </summary>
    /// <param name="callee">The object the method is called on.</param>
    /// <param name="method">The method name.</param>
    /// <param name="arguments">The call arguments (excluding the object).</param>
    /// <param name="destinations">The variables receiving the results.</param>
    /// <param name="usesVariadic">Whether the variadic arguments are passed along.</param>
    /// <param name="setsVariadic">Whether the results fill the variadic slots.</param>
    public abstract void WriteNameCall(
        Variable callee,
        string method,
        IEnumerable<Variable> arguments,
        IEnumerable<Variable> destinations,
        bool usesVariadic,
        bool setsVariadic);

    /// <summary>
    /// Writes destination = an argument by index.
    /// </summary>
    /// <param name="index">The argument index.</param>
    /// <param name="destination">The variable receiving it.</param>
    public abstract void WriteLoadArgument(int index, Variable destination);

    /// <summary>
    /// Writes the variadic arguments into variables.
    /// </summary>
    /// <param name="destinations">The variables receiving them.</param>
    public abstract void WriteLoadVariadic(IEnumerable<Variable> destinations);

    /// <summary>
    /// Writes a phi merge.
    /// </summary>
    /// <param name="candidates">The incoming (predecessor, value) candidates.</param>
    /// <param name="destination">The variable receiving the merged value.</param>
    public abstract void WritePhi(List<PhiCandidate> candidates, Variable destination);

    /// <summary>
    /// Writes a return statement.
    /// </summary>
    /// <param name="arguments">The values to return.</param>
    /// <param name="usesVariadic">Whether the last argument spreads the variadic values.</param>
    public abstract void WriteReturn(IEnumerable<Variable> arguments, bool usesVariadic);

    /// <summary>
    /// Writes an unconditional jump.
    /// </summary>
    /// <param name="target">The target block.</param>
    public abstract void WriteJump(BasicBlock target);

    /// <summary>
    /// Writes a conditional jump.
    /// </summary>
    /// <param name="condition">The condition variable.</param>
    /// <param name="truthyTarget">The target when truthy.</param>
    /// <param name="falsyTarget">The target when falsy.</param>
    public abstract void WriteJumpIf(Variable condition, BasicBlock truthyTarget, BasicBlock falsyTarget);

    /// <summary>
    /// Writes a generic-for loop.
    /// </summary>
    /// <param name="iterator">The iterator function.</param>
    /// <param name="state">The state variable.</param>
    /// <param name="control">The control variable.</param>
    /// <param name="loopVariables">The variables bound per iteration.</param>
    /// <param name="body">The loop body block.</param>
    /// <param name="exit">The exit block.</param>
    public abstract void WriteGenericForLoop(
        Variable iterator,
        Variable state,
        Variable control,
        IEnumerable<Variable> loopVariables,
        BasicBlock body,
        BasicBlock exit);

    /// <summary>
    /// Writes a numeric-for loop.
    /// </summary>
    /// <param name="counter">The loop counter variable.</param>
    /// <param name="limit">The upper limit variable.</param>
    /// <param name="step">The step variable.</param>
    /// <param name="body">The loop body block.</param>
    /// <param name="exit">The exit block.</param>
    public abstract void WriteNumericForLoop(
        Variable counter,
        Variable limit,
        Variable step,
        BasicBlock body,
        BasicBlock exit);


    /// <summary>
    /// Writes an unhandled instruction as a comment.
    /// </summary>
    /// <param name="instruction">The instruction that has no writer.</param>
    /// <returns>This writer, for chaining.</returns>
    public IWriter WriteUnknown(Instruction instruction)
    {
        return WriteLine($"--; Unhandled instruction '{instruction.GetType().Name}'");
    }

    // Internals

    // Everything that is not printable ASCII is escaped, so a literal carries the exact bytes it
    // holds however the source is encoded on its way to disk: a raw character in 0x7f..0xff would be
    // written as two UTF-8 bytes instead of one. Characters above 0xff are text, and re-encoding them
    // reproduces their bytes, so they stay as they are.
    private static bool NeedsEscape(char c)
    {
        return c is '\\' or '"' or < ' ' || c is >= '\u007f' and <= '\u00ff';
    }

    private void BeginLine()
    {
        if (!_lineStart)
        {
            return;
        }

        for (int i = 0; i < _indent && !Minify; i++)
        {
            _sb.Append(IndentUnit);
        }

        _lineStart = false;
    }

    private sealed class Scope(IWriter w) : IDisposable
    {
        public void Dispose()
        {
            w._indent--;
        }
    }

}