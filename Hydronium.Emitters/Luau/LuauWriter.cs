using System.Globalization;
using System.Text;

using Hydronium.Core;
using Hydronium.Core.Instructions;

namespace Hydronium.Emitters.Luau;

// Lowers a single closure (already SSA-destructed and structured by
// LuauEmitter) to Luau source. Jumps are implicit: the structured traversal
// decides where arms end, so WriteJump only has to materialize the transfers
// that are not already represented by a BreakNode/ContinueNode.
/// <summary>
/// Lowers a single structured, SSA-destructed closure to Luau source.
/// </summary>
public sealed class LuauWriter : IWriter
{
    private enum ScopeKind
    {
        If,
        Loop,
        Do,
    }

    private sealed class LoopContext(BasicBlock? continueTarget, BasicBlock? breakTarget)
    {
        public BasicBlock? ContinueTarget = continueTarget;
        public BasicBlock? BreakTarget = breakTarget;
    }

    // What an `if` needs to clean up after itself: where its header starts, where
    // its current arm starts, and whether the arm before it printed anything.
    private sealed class IfContext(int headerStart, string condition, string negated)
    {
        public int HeaderStart = headerStart;
        public string Condition = condition;
        public string Negated = negated;

        // Position the current arm's statements start at. A guard starts its arm at
        // the text written so far, so this is never a position outside the buffer.
        public int BodyStart;

        // Position the `else` line starts at, or -1 while the if still has one arm.
        public int ElseStart = -1;

        // Position just past that line, where the else arm's own statements start.
        public int ElseBodyStart = -1;

        // A condition that prints as a plain reference is free to drop: an inlined
        // expression could be a call, which a dropped `if` must not lose.
        public bool Droppable = true;
        public bool Negatable = true;

        // Whether the if gained `elseif` arms. Once it has, BodyStart no longer marks
        // the first arm, so the whole-if drop in DropEmptyArms must not fire: it would
        // truncate the earlier arms along with the empty last one.
        public bool HasElseIf;
    }

    private sealed class Frame(Closure closure)
    {
        public Closure Closure = closure;
        public readonly Dictionary<BasicBlock, int> BlockIds = [];
        public readonly HashSet<string> Declared = [];

        // Locals of this closure that are active right now, and the most that were
        // active at once. Luau pops a local when its scope ends, so only the active
        // count is subject to the per-closure cap; parameters count as locals.
        public int ActiveLocals;
        public int MaxActiveLocals;

        // Values the emitter folded into their single use, and plain copies it
        // folded into the value they duplicate, mapped to the text that replaces
        // them. Both are resolved before a variable is named.
        public readonly Dictionary<Variable, LuauExpression> InlineExpressions = [];
        public readonly Dictionary<Variable, Variable> Aliases = [];
        public readonly Dictionary<Variable, Variable> Slots = [];

        public string? PendingVariadic;

        // Minified mode: the parameters' names and the short name of every value of
        // this closure. A name goes back to `FreeNames` when the scope that declared
        // it ends, so the next local of a sibling scope reuses it.
        public readonly List<string> ArgumentNames = [];
        public readonly Dictionary<Variable, string> ShortNames = [];
        public readonly Dictionary<Variable, string> PreservedNames = [];
        public readonly HashSet<string> IssuedPreservedNames = [];
        public readonly SortedSet<int> FreeNames = [];
        public readonly Dictionary<string, int> NameIndices = [];
        public readonly HashSet<string> Captures = [];
        public int NextNameIndex;
    }

    // Where the current block started, so a statement starting with `(` can tell
    // whether it has a statement to be read as a continuation of.
    private sealed class BlockState(long start)
    {
        public long Start = start;
    }

    private readonly Stack<Frame> _frames = new();
    private Frame? _standalone;
    private readonly Stack<ScopeKind> _scopes = new();

    // Locals declared inside each open scope, so they can be popped when it ends and
    // their names handed back for the next sibling scope.
    private readonly Stack<(Frame Frame, List<string> Names)> _scopeLocals = new();
    private readonly Stack<BlockState> _blocks = new();
    private readonly Stack<LoopContext> _loops = new();
    private readonly Stack<IfContext> _ifs = new();
    private readonly Stack<IDisposable> _indents = new();

    private readonly Dictionary<Variable, int> _variableIds = [];
    private int _nextUnifiedId;
    private readonly Dictionary<Cell, string> _cellNames = [];
    private readonly HashSet<string> _issuedCellNames = [];
    private readonly HashSet<string> _reserved = [];

    /// <summary>
    /// Whether to preserve usable source/semantic <see cref="Variable.Name"/> values
    /// instead of emitting <c>v0</c>, <c>v1</c>, ...
    /// </summary>
    public bool PreserveVariableNames { get; set; }

    /// <summary>
    /// Whether to emit <c>local function name(...)</c> for freshly declared local closures.
    /// </summary>
    public bool PreferLocalFunctions { get; set; }

    /// <summary>
    /// Whether to allocate synthetic cell names from the unified <c>vN</c> pool instead
    /// of emitting <c>c0</c>, <c>c0_</c>, <c>c0__</c>.
    /// </summary>
    public bool UnifyCellNames { get; set; }

    /// <summary>
    /// Whether to group pre-declared cells on one line and emit <c>local name = expr</c>
    /// at a cell's first dominating store when safe.
    /// </summary>
    public bool InlineCellDeclarations { get; set; }

    /// <summary>
    /// Whether to omit redundant parentheses around negative numeric literals in
    /// unambiguous positions.
    /// </summary>
    public bool CleanNegativeLiterals { get; set; }

    /// <summary>
    /// Whether to collapse double negation (<c>if not (not expr) then</c>) when
    /// flipping an empty <c>if</c> arm.
    /// </summary>
    public bool SimplifyNegatedConditions { get; set; }

    internal static string FormatCleanDouble(double value)
    {
        return value < 0 && !double.IsNaN(value) && !double.IsInfinity(value)
            ? value.ToString("R", CultureInfo.InvariantCulture)
            : IWriter.Double(value);
    }

    internal static string FormatCleanInteger(long value) =>
        value < 0
            ? value.ToString(CultureInfo.InvariantCulture)
            : IWriter.Integer(value);

    private Frame CurrentFrame => _frames.Peek();

    /// <inheritdoc/>
    public override void Clear()
    {
        base.Clear();
        _frames.Clear();
        _standalone = null;
        _scopes.Clear();
        _scopeLocals.Clear();
        _blocks.Clear();

        _loops.Clear();
        _ifs.Clear();
        _indents.Clear();
        _variableIds.Clear();
        _nextUnifiedId = 0;
        _cellNames.Clear();
        _issuedCellNames.Clear();
        _reserved.Clear();
    }

    // `--; Bn` markers name the block a statement came from, and a block's own
    // annotations say what a consumer injected there. Both help when reading a
    // dump and are noise in decompiled output, so one flag drops them together.
    /// <summary>
    /// Whether to emit `--; Bn` block markers and annotations as comments.
    /// </summary>
    public bool BlockComments { get; set; } = true;

    /// <summary>
    /// Marks names as unavailable for generated variables.
    /// </summary>
    /// <param name="names">The names to reserve.</param>
    public void ReserveNames(IEnumerable<string> names)
    {
        foreach (var name in names)
        {
            _reserved.Add(name);
        }
    }

    // Values the emitter folded into their use. Must be called right after
    // WriteClosure, so the folds belong to the frame of the closure being written.
    /// <summary>
    /// Installs the values the emitter folded into their single use. Call right after WriteClosure.
    /// </summary>
    /// <param name="expressions">Folded values mapped to the text that replaces them.</param>
    /// <param name="aliases">Copies folded into the value they duplicate.</param>
    public void SetInlineExpressions(
        IReadOnlyDictionary<Variable, LuauExpression> expressions,
        IReadOnlyDictionary<Variable, Variable> aliases)
    {
        foreach (var (variable, expression) in expressions)
        {
            CurrentFrame.InlineExpressions[variable] = expression;
        }

        foreach (var (variable, source) in aliases)
        {
            CurrentFrame.Aliases[variable] = source;
        }
    }

    // The local each value of the closure is stored in. The emitter hands over one
    // name per slot, which several values share as long as they are never alive at
    // the same time.
    /// <summary>
    /// Installs the local each value of the closure is stored in.
    /// </summary>
    /// <param name="slots">Value to owning local; values dead at the same time may share one.</param>
    public void SetSlots(IReadOnlyDictionary<Variable, Variable> slots)
    {
        var frame = CurrentFrame.Slots;

        foreach (var (variable, owner) in slots)
        {
            frame[variable] = owner;
        }
    }

    /// <summary>
    /// Looks up a block's id in the current closure.
    /// </summary>
    /// <param name="block">The block to look up.</param>
    /// <returns>The block's id, or -1 when unknown.</returns>
    public int GetBlockId(BasicBlock block)
    {
        return _frames.Count > 0 && CurrentFrame.BlockIds.TryGetValue(block, out int id) ? id : -1;
    }

    private string Name(string prefix, int id)
    {
        var name = $"{prefix}{id.ToString(CultureInfo.InvariantCulture)}";

        while (_reserved.Contains(name))
        {
            name += "_";
        }

        return name;
    }

    private string GetCellName(Cell cell)
    {
        if (_cellNames.TryGetValue(cell, out var name))
        {
            return name;
        }

        name = Minify ? AllocateName(CurrentFrame) : CellName(cell);

        if (Minify)
        {
            CurrentFrame.Captures.Add(name);
        }

        _cellNames[cell] = name;
        _issuedCellNames.Add(name);

        return name;
    }

    // A captured local prints under its source name when the lowering kept a
    // usable one, so a closure shows `total` instead of a numbered box. The
    // writer owns the `vN` and `aN` names and no two cells may share a name, so
    // both are avoided.
    private string CellName(Cell cell)
    {
        if (UnifyCellNames && !Minify)
        {
            if (LuauFieldNames.IsFieldName(cell.Name)
                && !IsWriterName(cell.Name)
                && !IsSyntheticCellName(cell.Name))
            {
                string preserved = cell.Name;
                while (_reserved.Contains(preserved) || _issuedCellNames.Contains(preserved))
                {
                    preserved += "_";
                }

                return preserved;
            }

            return AllocateUnifiedName();
        }

        // A cell is captured by name, so it keeps the same one for the whole program;
        // its own name is only usable when it reads as a field name and cannot clash
        // with the names the writer hands out.
        string name = LuauFieldNames.IsFieldName(cell.Name) && !IsWriterName(cell.Name)
            ? cell.Name
            : Name("c", _issuedCellNames.Count);

        while (_reserved.Contains(name) || _issuedCellNames.Contains(name))
        {
            name += "_";
        }

        return name;
    }

    private string AllocateUnifiedName()
    {
        while (true)
        {
            string candidate = Name("v", _nextUnifiedId++);
            if (!_reserved.Contains(candidate) && !_issuedCellNames.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    private static bool IsSyntheticCellName(string name) =>
        name.Length > 1 && name[0] == 'c' && name[1..].All(char.IsAsciiDigit);

    private static bool IsWriterName(string name)
    {
        return name.Length > 1 && name[0] is 'v' or 'a' && name[1..].All(char.IsAsciiDigit);
    }

    private Variable ResolveAlias(Variable variable)
    {
        var aliases = CurrentFrame.Aliases;

        // Aliases point at a value defined before the copy, so the chain is
        // finite; the bound only guards against a malformed plan.
        for (int i = 0; i < 1024 && aliases.TryGetValue(variable, out var source); i++)
        {
            if (ReferenceEquals(source, variable))
            {
                break;
            }

            variable = source;
        }

        return variable;
    }

    /// <summary>
    /// Precedence of atoms (literals, names, calls): higher than any operator.
    /// </summary>
    public const int AtomPrecedence = 100;

    /// <summary>
    /// Precedence of unary operators in Luau.
    /// </summary>
    public const int UnaryPrecedence = 7;

    /// <summary>
    /// The most locals a single closure may have active at once, parameters included.
    /// Luau pops a local when its scope ends and refuses to load a closure beyond
    /// this cap, so the writer throws instead of emitting code that cannot run.
    /// </summary>
    public const int MaxLocalsPerClosure = 200;

    internal const int VariadicAppendLocals = 2;

    // Text of a value in a position that accepts any expression.
    private string GetVariableName(Variable variable)
    {
        return RenderValue(variable, 0, requirePrefix: false);
    }

    // Text of a value as an operand of an operator of `minimumPrecedence`, which
    // is parenthesized when the folded expression binds looser.
    private string GetOperandName(Variable variable, int minimumPrecedence)
    {
        return RenderValue(variable, minimumPrecedence, requirePrefix: false);
    }

    // Text of a value as a call callee, method receiver or subscript base, which
    // has to be a prefix expression.
    private string GetPrefixName(Variable variable)
    {
        return RenderValue(variable, 0, requirePrefix: true);
    }

    private string RenderValue(Variable variable, int minimumPrecedence, bool requirePrefix)
    {
        if (_frames.Count == 0)
        {
            return string.Empty;
        }

        variable = ResolveAlias(variable);

        if (!CurrentFrame.InlineExpressions.TryGetValue(variable, out var expression))
        {
            return NameVariable(variable);
        }

        string text = RenderExpression(expression);

        bool requiresParentheses = expression.Precedence < minimumPrecedence
            || (requirePrefix && !expression.IsPrefix);

        return requiresParentheses ? $"({text})" : text;
    }

    private string NameVariable(Variable variable)
    {
        if (_frames.Count > 0 && CurrentFrame.Slots.TryGetValue(variable, out var owner))
        {
            variable = owner;
        }

        var frame = _frames.Count > 0 ? CurrentFrame : _standalone;

        if (Minify && frame is not null)
        {
            if (!frame.ShortNames.TryGetValue(variable, out var shortName))
            {
                shortName = AllocateName(frame);
                frame.ShortNames[variable] = shortName;
            }

            return shortName;
        }

        if (PreserveVariableNames && !Minify && frame is not null && _frames.Count > 0)
        {
            if (frame.PreservedNames.TryGetValue(variable, out var preserved))
            {
                return preserved;
            }

            if (IsPreservableName(variable.Name))
            {
                var candidate = variable.Name;
                var suffix = 2;
                while (_reserved.Contains(candidate) || _issuedCellNames.Contains(candidate) || frame.IssuedPreservedNames.Contains(candidate))
                {
                    candidate = $"{variable.Name}_{suffix++.ToString(CultureInfo.InvariantCulture)}";
                }

                frame.PreservedNames[variable] = candidate;
                frame.IssuedPreservedNames.Add(candidate);
                return candidate;
            }
        }

        if (!_variableIds.TryGetValue(variable, out int id))
        {
            if (UnifyCellNames && !Minify)
            {
                while (true)
                {
                    id = _nextUnifiedId++;
                    string candidate = Name("v", id);
                    if (!_issuedCellNames.Contains(candidate))
                    {
                        break;
                    }
                }
            }
            else
            {
                id = _variableIds.Count;
            }

            _variableIds[variable] = id;
        }

        return Name("v", id);
    }

    private static bool IsPreservableName(string? name) =>
        !string.IsNullOrEmpty(name)
        && !name.StartsWith("temp_", StringComparison.Ordinal)
        && !name.StartsWith("__", StringComparison.Ordinal)
        && !IsWriterName(name)
        && LuauFieldNames.IsFieldName(name);

    // Hands out the shortest name nobody holds right now: a freed one first, then the
    // next in sequence. Skip keywords, globals and captures visible from this scope.
    private string AllocateName(Frame frame)
    {
        if (frame.FreeNames.Count > 0)
        {
            int index = frame.FreeNames.Min;
            frame.FreeNames.Remove(index);
            return ShortName(index);
        }

        while (true)
        {
            string name = ShortName(frame.NextNameIndex++);

            if (!_reserved.Contains(name) && !LuauFieldNames.IsKeyword(name)
                && !_frames.Any(parent => parent.Captures.Contains(name)))
            {
                frame.NameIndices[name] = frame.NextNameIndex - 1;
                return name;
            }
        }
    }

    // `a` to `z`, then `A` to `Z`, then `aa`, `ab`, ... : the shortest identifiers, in order.
    private static string ShortName(int index)
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ";
        var name = new StringBuilder();

        for (int value = index; ; value = (value / alphabet.Length) - 1)
        {
            name.Insert(0, alphabet[value % alphabet.Length]);

            if (value < alphabet.Length)
            {
                break;
            }
        }

        return name.ToString();
    }

    // Loretta consumes the first dot of `0xff..x` as part of the number.
    private static bool EndsInHex(string text)
    {
        int i = text.Length - 1;

        while (i >= 0 && char.IsAsciiHexDigit(text[i]))
        {
            i--;
        }

        return i > 0 && text[i] == 'x' && text[i - 1] == '0';
    }

    private string RenderExpression(LuauExpression expression)
    {
        var builder = new StringBuilder();

        foreach (var part in expression.Parts)
        {
            string text = part switch
            {
                LuauText raw => raw.Value,
                LuauValue value => RenderValue(value.Variable, value.MinimumPrecedence, value.RequirePrefix),
                LuauCell cell => GetCellName(cell.Cell),
                LuauParameter parameter => GetArgumentName(parameter.Index),
                LuauLiteral literal => RenderTableLiteral(literal.Entries),
                LuauFoldedCall foldedCall => RenderCall(foldedCall.Call),
                _ => throw new NotSupportedException($"Unhandled expression part '{part.GetType().Name}'."),
            };

            // Minified output drops the spaces around an operator, so the parts are
            // joined back together the way any two adjacent texts are.
            if (Minify && builder.Length > 0 && text.Length > 0
                && (NeedsSeparator(builder[^1], text[0]) || text == ".." && EndsInHex(builder.ToString())))
            {
                builder.Append(' ');
            }

            builder.Append(text);
        }

        return builder.ToString();
    }

    // Parameters are the first locals of their closure, so minified output names them
    // from the same pool as every other value of it.
    private string GetArgumentName(int index)
    {
        return _frames.Count > 0 && index < CurrentFrame.ArgumentNames.Count
            ? CurrentFrame.ArgumentNames[index]
            : $"a{index.ToString(CultureInfo.InvariantCulture)}";
    }

    // Structure

    /// <inheritdoc/>
    public override IDisposable WriteClosure(
        Closure closure,
        IReadOnlyList<BasicBlock> blocks,
        Variable? destination) =>
        WriteClosure(closure, blocks, destination, overrideName: null);

    /// <summary>
    /// Opens a closure frame, optionally emitting it directly under <paramref name="overrideName"/>
    /// (for example, when inlining a local function straight into a cell declaration).
    /// </summary>
    /// <param name="closure">The closure to write.</param>
    /// <param name="blocks">The structured blocks of the closure.</param>
    /// <param name="destination">The variable receiving the closure, or <see langword="null"/> for the root chunk.</param>
    /// <param name="overrideName">Optional explicit local name to emit instead of <paramref name="destination"/>.</param>
    public IDisposable WriteClosure(
        Closure closure,
        IReadOnlyList<BasicBlock> blocks,
        Variable? destination,
        string? overrideName)
    {
        var frame = new Frame(closure);

        for (int i = 0; i < blocks.Count; i++)
        {
            frame.BlockIds[blocks[i]] = i;
        }

        for (int i = 0; i < closure.ArgumentCount; i++)
        {
            frame.ArgumentNames.Add(Minify ? AllocateName(frame) : $"a{i.ToString(CultureInfo.InvariantCulture)}");
        }

        if (destination is null)
        {
            // The root closure is emitted as a chunk, without a function header.
            _frames.Push(frame);
            _blocks.Push(new BlockState(Length));

            return new OnDispose(() =>
            {
                FlushVariadic();
                _blocks.Pop();
                CheckLocalLimit(frame);
                _frames.Pop();
            });
        }

        // A standalone function still needs a name in its enclosing chunk.
        if (Minify && _frames.Count == 0)
        {
            _standalone ??= new Frame(closure);
        }

        var arguments = frame.ArgumentNames.ToList();

        if (closure.VariadicArgumentPresent)
        {
            arguments.Add("...");
        }

        string name = overrideName ?? NameVariable(destination);
        bool fresh = _frames.Count == 0 || DeclareLocal(name);

        if (PreferLocalFunctions && !Minify && fresh)
        {
            WriteLine($"local function {name}({string.Join(Comma, arguments)})");
        }
        else
        {
            WriteStatement($"{(fresh
                ? "local "
                : "")}{name}{EqualsSign}function({string.Join(Comma, arguments)})");
        }

        var indent = Indent();
        _frames.Push(frame);

        // Parameters are locals of the new closure and count toward its cap. Their names
        // stay in use until the closure ends, where the frame releases whatever it holds.
        frame.ActiveLocals = frame.MaxActiveLocals = closure.ArgumentCount;
        _blocks.Push(new BlockState(Length));

        return new OnDispose(() =>
        {
            FlushVariadic();

            // Falling off the end of a function also returns zero values.
            if (Minify && !TryDropLastLine("return"))
            {
                TryDropLastLine(";return");
            }

            _blocks.Pop();
            indent.Dispose();
            WriteLine("end");
            CheckLocalLimit(frame);
            _frames.Pop();
        });
    }

    // Luau caps a closure at 200 active locals, parameters included; past that the
    // output would not load, so fail loudly rather than write something Luau rejects.
    private static void CheckLocalLimit(Frame frame)
    {
        if (frame.MaxActiveLocals > MaxLocalsPerClosure)
        {
            throw new InvalidOperationException(
                $"A closure may have at most {MaxLocalsPerClosure.ToString(CultureInfo.InvariantCulture)} active locals, but this one reaches {frame.MaxActiveLocals.ToString(CultureInfo.InvariantCulture)}.");
        }
    }

    // Declares `name` as a new local of the current frame. The name counts as active
    // until the scope that declared it ends, which is what Luau's cap limits.
    private bool DeclareLocal(string name)
    {
        var frame = CurrentFrame;

        if (!frame.Declared.Add(name))
        {
            return false;
        }

        frame.ActiveLocals++;
        frame.MaxActiveLocals = Math.Max(frame.MaxActiveLocals, frame.ActiveLocals);

        if (_scopeLocals.Count > 0 && ReferenceEquals(_scopeLocals.Peek().Frame, frame))
        {
            _scopeLocals.Peek().Names.Add(name);
        }

        return true;
    }

    /// <inheritdoc/>
    public override IDisposable WriteBlock(BasicBlock block)
    {
        FlushVariadic();

        int id = BlockComments ? GetBlockId(block) : -1;

        if (id >= 0)
        {
            WriteLine($"--; B{id.ToString(CultureInfo.InvariantCulture)}");
        }

        if (!BlockComments)
        {
            return new OnDispose(() => { });
        }

        foreach (var comment in block.Comments)
        {
            WriteLine($"-- {comment}");
        }

        return new OnDispose(() => { });
    }

    // Declares the captured locals owned by the current closure. A Lua local is
    // captured by reference, so a closure created before the first store still
    // shares the variable it reads.
    /// <summary>
    /// Declares the captured locals owned by the current closure at the closure top.
    /// </summary>
    /// <param name="cells">The cells to consider; only those declared by the current closure are emitted.</param>
    public void PreDeclareCells(IEnumerable<Cell> cells)
    {
        var owned = cells.Where(cell => cell.DeclaringClosure == CurrentFrame.Closure);
        DeclareCells(owned);
    }

    // Emits the declaration itself. Called at the closure top for shared cells,
    // or at the start of the block that owns the cell for per-iteration captures.
    /// <summary>
    /// Emits `local` declarations for the given cells.
    /// </summary>
    /// <param name="cells">The cells to declare.</param>
    public void DeclareCells(IEnumerable<Cell> cells)
    {
        if (InlineCellDeclarations)
        {
            var names = cells.Distinct()
                .Select(GetCellName)
                .Where(name => DeclareLocal(name))
                .ToList();

            if (names.Count > 0)
            {
                WriteStatement($"local {string.Join(Comma, names)}");
            }

            return;
        }

        DeclareNames(cells.Distinct().Select(GetCellName));
    }

    /// <summary>
    /// Declares the given variables as locals at the top of the closure.
    /// </summary>
    /// <param name="variables">The variables to declare.</param>
    public void PreDeclareVariables(IEnumerable<Variable> variables)
    {
        DeclareNames(variables.Select(NameVariable));
    }

    private void DeclareNames(IEnumerable<string> candidates)
    {
        var names = candidates.Where(DeclareLocal).ToList();

        if (names.Count > 0)
        {
            WriteStatement($"local {string.Join(Comma, names)}");
        }
    }

    // Structured headers. The emitter is responsible for pairing them with
    // the matching WriteEndBlock/WriteElseHeader calls.

    /// <summary>
    /// Writes `while true do` and opens a loop scope.
    /// </summary>
    /// <param name="header">The loop's header block, used as the continue target.</param>
    public void WriteLoopHeader(BasicBlock header)
    {
        FlushVariadic();
        WriteStatement("while true do");
        OpenScope(ScopeKind.Loop, new LoopContext(header, null));
    }

    /// <summary>
    /// Writes `do` and opens a plain scope. Locals declared inside pop at the
    /// matching <see cref="WriteEndBlock"/>, which frees their registers for reuse.
    /// </summary>
    public void WriteDoBlock()
    {
        FlushVariadic();
        WriteStatement("do");
        OpenScope(ScopeKind.Do, null);
    }

    /// <inheritdoc/>
    public override void WriteJumpIf(
        Variable condition,
        BasicBlock truthyTarget,
        BasicBlock falsyTarget)
    {
        FlushVariadic();

        string negated;
        if (SimplifyNegatedConditions
            && CurrentFrame.InlineExpressions.TryGetValue(ResolveAlias(condition), out var condExpr))
        {
            if (condExpr.Parts is [LuauText { Value: "not " }, LuauValue inner])
            {
                negated = GetVariableName(inner.Variable);
            }
            else if (condExpr.Parts is [LuauValue eqLeft, LuauText { Value: " == " or "==" }, LuauValue eqRight])
            {
                int cmpPrec = GetOperatorPrecedence(Operator.EqualEqual);
                negated = Operate(GetOperandName(eqLeft.Variable, cmpPrec), "~=", GetOperandName(eqRight.Variable, cmpPrec + 1));
            }
            else if (condExpr.Parts is [LuauValue neqLeft, LuauText { Value: " ~= " or "~=" }, LuauValue neqRight])
            {
                int cmpPrec = GetOperatorPrecedence(Operator.NotEqual);
                negated = Operate(GetOperandName(neqLeft.Variable, cmpPrec), "==", GetOperandName(neqRight.Variable, cmpPrec + 1));
            }
            else
            {
                negated = Words("not", GetOperandName(condition, UnaryPrecedence));
            }
        }
        else
        {
            negated = Words("not", GetPrefixName(condition));
        }

        var context = new IfContext(Length, GetVariableName(condition), negated)
        {
            Droppable = !CurrentFrame.InlineExpressions.ContainsKey(ResolveAlias(condition)),
        };

        WriteStatement(Words("if", context.Condition, "then"));
        OpenScope(ScopeKind.If, null);

        context.BodyStart = Length;
        _ifs.Push(context);
    }

    /// <summary>
    /// Writes the `else` of the current if scope, or a negated `if` when the first arm printed nothing.
    /// </summary>
    public void WriteElseHeader()
    {
        FlushVariadic();

        if (_scopes.Count == 0 || _scopes.Peek() != ScopeKind.If || _ifs.Count == 0)
        {
            throw new InvalidOperationException("'else' was requested outside of an if scope.");
        }

        var context = _ifs.Peek();
        ReleaseScopeLocals();
        _scopeLocals.Push((CurrentFrame, []));

        // An if whose first arm prints nothing reads better negated, and then the
        // arm that does print takes its place: `if not x then` around the else body.
        if (context.Negatable && !WroteStatementAfter(context.BodyStart))
        {
            CloseIndent();
            TruncateTo(context.HeaderStart);
            WriteStatement(Words("if", context.Negated, "then"));
            _indents.Push(Indent());

            context.BodyStart = Length;
            context.Negatable = false;
            _blocks.Peek().Start = Length;
            return;
        }

        CloseIndent();
        context.ElseStart = Length;
        WriteLine("else");
        context.ElseBodyStart = Length;
        _indents.Push(Indent());
        _blocks.Peek().Start = Length;
    }

    /// <summary>
    /// Whether the arm of the current if scope has printed a statement, so the emitter
    /// can tell an elseif chain is safe to flatten from one an empty arm would negate.
    /// </summary>
    public bool CurrentIfArmHasContent => _ifs.Count > 0 && WroteStatementAfter(_ifs.Peek().BodyStart);

    // `elseif` continues the current if instead of nesting `else if`, but only
    // when the previous arm printed content: the negation does not compose.
    /// <summary>
    /// Writes `elseif &lt;condition&gt; then` as a new arm of the current if scope.
    /// </summary>
    /// <param name="condition">The condition of the new arm.</param>
    public void WriteElseIfHeader(Variable condition)
    {
        FlushVariadic();

        if (_scopes.Count == 0 || _scopes.Peek() != ScopeKind.If || _ifs.Count == 0)
        {
            throw new InvalidOperationException("'elseif' was requested outside of an if scope.");
        }

        var context = _ifs.Peek();
        ReleaseScopeLocals();
        _scopeLocals.Push((CurrentFrame, []));

        CloseIndent();
        context.Condition = GetVariableName(condition);
        context.Negated = Words("not", GetPrefixName(condition));
        WriteLine(Words("elseif", context.Condition, "then"));
        _indents.Push(Indent());

        // The elseif opens a fresh arm, tracked like WriteJumpIf tracks the first one,
        // so a trailing empty arm is still dropped by WriteEndBlock. Negation stays off:
        // it does not compose across arms.
        context.BodyStart = Length;
        context.ElseStart = -1;
        context.ElseBodyStart = -1;
        context.Negatable = false;
        context.HasElseIf = true;
        context.Droppable = !CurrentFrame.InlineExpressions.ContainsKey(ResolveAlias(condition));
        _blocks.Peek().Start = Length;
    }

    /// <summary>
    /// Closes the current scope with `end`, dropping empty if arms and trailing `continue`s.
    /// </summary>
    public void WriteEndBlock()
    {
        FlushVariadic();

        if (_scopes.Count == 0)
        {
            throw new InvalidOperationException("'end' was requested without an open scope.");
        }

        var kind = _scopes.Pop();
        _blocks.Pop();

        ReleaseScopeLocals();

        if (kind == ScopeKind.Loop)
        {
            _loops.Pop();

            // A `continue` that is the last statement of the body is implied by
            // the body ending, so the loop close drops it again.
            if (!TryDropLastLine("continue") && Minify)
            {
                TryDropLastLine(";continue");
            }
        }

        if (kind == ScopeKind.If && _ifs.TryPop(out var context) && DropEmptyArms(context))
        {
            return;
        }

        CloseIndent();
        WriteLine("end");
    }

    private void ReleaseScopeLocals()
    {
        // Locals declared inside this scope go out of scope with it, and their names
        // go back to the pool for the next scope to reuse.
        var (scopeFrame, scopeNames) = _scopeLocals.Pop();
        scopeFrame.ActiveLocals -= scopeNames.Count;

        if (Minify)
        {
            foreach (var scopeName in scopeNames)
            {
                scopeFrame.Declared.Remove(scopeName);
                scopeFrame.Captures.Remove(scopeName);
                scopeFrame.FreeNames.Add(scopeFrame.NameIndices[scopeName]);
            }
        }
    }

    // An arm that printed nothing disappears: no `else` line for it, and no `if` at
    // all once both arms are gone. Returns true when the `end` was already handled.
    private bool DropEmptyArms(IfContext context)
    {
        if (context.ElseStart >= 0)
        {
            if (WroteStatementAfter(context.ElseBodyStart))
            {
                return false;
            }

            TruncateTo(context.ElseStart);
            CloseIndent();
            WriteLine("end");
            return true;
        }

        // An if with elseif arms never drops whole: BodyStart marks the last arm, so
        // an empty last arm says nothing about the arms before it.
        if (WroteStatementAfter(context.BodyStart) || !context.Droppable || context.HasElseIf)
        {
            return false;
        }

        TruncateTo(context.HeaderStart);
        CloseIndent();
        return true;
    }

    // `if not flag then`: a loop whose body can `break` out of it runs its exit
    // chain only when it was not left that way.
    /// <summary>
    /// Writes `if not flag then`, guarding a loop's exit chain.
    /// </summary>
    /// <param name="flag">The flag set when the loop was left by `break`.</param>
    public void WriteExitGuard(Variable flag)
    {
        FlushVariadic();

        WriteStatement(Words("if not", GetVariableName(flag), "then"));
        OpenScope(ScopeKind.If, null);

        // A guard keeps its shape: the flag is not a value to negate back, and the
        // `if` is never dropped on its behalf.
        _ifs.Push(new IfContext(Length, GetVariableName(flag), GetVariableName(flag))
        {
            BodyStart = Length,
            Droppable = false,
            Negatable = false,
        });
    }

    /// <summary>
    /// Writes `break`.
    /// </summary>
    public void WriteBreak()
    {
        FlushVariadic();
        WriteStatement("break");
    }

    /// <summary>
    /// Writes `continue`.
    /// </summary>
    public void WriteContinue()
    {
        FlushVariadic();
        WriteStatement("continue");
    }

    private void OpenScope(ScopeKind kind, LoopContext? loop)
    {
        _scopes.Push(kind);
        _scopeLocals.Push((CurrentFrame, []));
        _blocks.Push(new BlockState(Length));
        _indents.Push(Indent());

        if (loop is not null)
        {
            _loops.Push(loop);
        }
    }

    private void CloseIndent()
    {
        _indents.Pop().Dispose();
    }

    private string Words(string left, string right)
    {
        return Minify ? Join(left, right) : $"{left} {right}";
    }

    private string Words(string left, string middle, string right)
    {
        return Words(Words(left, middle), right);
    }

    // Every statement goes through here. A statement whose text starts with `(` is
    // read as a continuation of the statement before it (`local a = b` followed by
    // `(f)()` is one call), so it starts with the `;` that closes that statement
    // first. At the start of a block there is nothing to close, and Luau rejects an
    // empty statement there, so no `;` is written.
    private void WriteStatement(string text)
    {
        if (text.Length > 0 && _blocks.Count > 0 && Length > _blocks.Peek().Start
            && (text[0] == '(' || (Minify && NeedsSeparator(PreviousLineEnd, text[0]))))
        {
            text = $";{text}";
        }

        WriteLine(text);
    }

    // Instructions

    /// <inheritdoc/>
    public override void WriteLoadNil(Variable destination)
    {
        WriteAssignment(destination, "nil");
    }

    /// <inheritdoc/>
    public override void WriteLoadString(string value, Variable destination)
    {
        WriteAssignment(destination, Quote(value));
    }

    internal string FormatNumber(double value)
    {
        return Minify ? LuauNumbers.Double(value) : IWriter.Double(value);
    }

    internal string FormatInteger(long value)
    {
        return Minify ? LuauNumbers.Integer(value) : IWriter.Integer(value);
    }

    /// <inheritdoc/>
    public override void WriteLoadNumber(double value, Variable destination)
    {
        WriteAssignment(destination, CleanNegativeLiterals ? FormatCleanDouble(value) : FormatNumber(value));
    }

    /// <inheritdoc/>
    public override void WriteLoadInteger(long value, Variable destination)
    {
        WriteAssignment(destination, CleanNegativeLiterals ? FormatCleanInteger(value) : FormatInteger(value));
    }

    /// <inheritdoc/>
    public override void WriteLoadBoolean(bool value, Variable destination)
    {
        WriteAssignment(destination, Bool(value));
    }

    /// <inheritdoc/>
    public override void WriteGetGlobal(string global, Variable destination)
    {
        WriteAssignment(destination, global);
    }

    /// <inheritdoc/>
    public override void WriteSetGlobal(Variable source, string global)
    {
        FlushVariadic();
        WriteStatement($"{global}{EqualsSign}{GetVariableName(source)}");
    }

    /// <inheritdoc/>
    public override void WriteGetTable(Variable table, Variable key, Variable destination)
    {
        WriteAssignment(destination, $"{GetPrefixName(table)}{Index(key)}");
    }

    /// <inheritdoc/>
    public override void WriteSetTable(Variable table, Variable key, Variable value)
    {
        FlushVariadic();
        WriteStatement($"{GetPrefixName(table)}{Index(key)}{EqualsSign}{GetVariableName(value)}");
    }

    // `t.x` when the key is already the text of a field, `t[key]` otherwise.
    private string Index(Variable key)
    {
        return FieldName(key) is { } field
            ? $".{field}"
            : $"[{GetVariableName(key)}]";
    }

    private string? FieldName(Variable key)
    {
        return LuauFieldNames.Of(ResolveAlias(key)) ?? LuauFieldNames.FromText(GetVariableName(key));
    }

    /// <inheritdoc/>
    public override void WriteSetLocal(Variable source, Variable destination)
    {
        WriteAssignment(destination, GetVariableName(source));
    }

    /// <inheritdoc/>
    public override void WriteNewTable(Variable destination, int size)
    {
        WriteAssignment(destination, "{}");
    }

    // Declares a table whose stores the emitter folded back into its
    // constructor, so `{}` plus `t[1] = 1` prints as `{ 1 }` again.
    /// <summary>
    /// Writes a table whose stores were folded back into its constructor: `{ 1, x = 2 }`.
    /// </summary>
    /// <param name="destination">The variable receiving the table.</param>
    /// <param name="entries">The entries of the constructor.</param>
    public void WriteNewTableLiteral(Variable destination, IReadOnlyList<LuauTableEntry> entries)
    {
        if (entries.Count == 0)
        {
            WriteNewTable(destination, 0);
            return;
        }

        WriteAssignment(destination, RenderTableLiteral(entries));
    }

    // `{ 1, 2, ["x"] = 3 }`: a value without a key appends at the next array index.
    private string RenderTableLiteral(IReadOnlyList<LuauTableEntry> entries)
    {
        return entries.Count == 0
            ? "{}"
            : Minify
                ? $"{{{string.Join(Comma, entries.Select(RenderTableEntry))}}}"
                : $"{{ {string.Join(Comma, entries.Select(RenderTableEntry))} }}";
    }

    private string RenderTableEntry(LuauTableEntry entry)
    {
        return entry switch
        {
            { Name: { } name } => $"{name}{EqualsSign}{GetVariableName(entry.Value)}",
            { Key: { } key } => $"{RenderKey(key)}{EqualsSign}{GetVariableName(entry.Value)}",
            _ => GetVariableName(entry.Value),
        };
    }

    // A key that reads as a field prints bare (`{ x = 1 }`), any other key keeps
    // the bracketed form (`{ ["a b"] = 1 }`).
    private string RenderKey(Variable key)
    {
        return FieldName(key) is { } field
            ? field
            : $"[{GetVariableName(key)}]";
    }

    /// <inheritdoc/>
    public override void WriteAppendList(Variable table, IEnumerable<Variable> sources)
    {
        FlushVariadic();
        string name = GetPrefixName(table);

        foreach (var source in sources)
        {
            WriteStatement($"{name}[{Operate($"#{name}", "+", "1")}]{EqualsSign}{GetVariableName(source)}");
        }
    }

    /// <inheritdoc/>
    public override void WriteAppendListVariadic(Variable table)
    {
        string name = GetPrefixName(table);
        string tail = TakeVariadic();

        // Both loop variables live only inside this statement, so only the peak changes.
        var frame = CurrentFrame;
        frame.MaxActiveLocals = Math.Max(frame.MaxActiveLocals, frame.ActiveLocals + VariadicAppendLocals);

        string index = Minify ? AllocateName(frame) : "_";
        string value = Minify ? AllocateName(frame) : "__value";

        string header = Words($"for {index}{Comma}{value} in", $"{{{Space}{tail}{Space}}}", "do");
        WriteStatement($"{header} {name}[{Operate($"#{name}", "+", "1")}]{EqualsSign}{value} end");

        if (Minify)
        {
            frame.FreeNames.Add(frame.NameIndices[value]);
            frame.FreeNames.Add(frame.NameIndices[index]);
        }
    }

    /// <inheritdoc/>
    public override void WriteLoadCell(Cell cell, Variable destination)
    {
        WriteAssignment(destination, GetCellName(cell));
    }

    /// <inheritdoc/>
    public override void WriteSetCell(Cell cell, Variable source) =>
        WriteSetCell(cell, source, declareLocal: false);

    /// <summary>
    /// Writes a store to <paramref name="cell"/>, optionally declaring it as a new local.
    /// </summary>
    /// <param name="cell">The cell to write.</param>
    /// <param name="source">The value being stored.</param>
    /// <param name="declareLocal">Whether to emit <c>local</c> before the assignment.</param>
    public void WriteSetCell(Cell cell, Variable source, bool declareLocal)
    {
        FlushVariadic();
        string name = GetCellName(cell);
        string value = GetVariableName(source);
        bool fresh = declareLocal && DeclareLocal(name);

        // Merge only an immediately preceding declaration. A self-reference on
        // the right must still see the new cell, not a local in the outer scope.
        bool initialize = fresh
            || (cell.DeclaringClosure == CurrentFrame.Closure && Length > _blocks.Peek().Start
                && !ContainsIdentifier(value, name)
                && (TryDropLastLine($"local {name}") || Minify && TryDropLastLine($";local {name}")));
        WriteStatement($"{(initialize ? "local " : "")}{name}{EqualsSign}{value}");
    }

    private static bool ContainsIdentifier(string text, string name)
    {
        for (int i = 0; i < text.Length;)
        {
            if (!LuauFieldNames.IsIdentifierStart(text[i]))
            {
                i++;
                continue;
            }

            int start = i++;

            while (i < text.Length && LuauFieldNames.IsIdentifierPart(text[i]))
            {
                i++;
            }

            if (text.AsSpan(start, i - start).SequenceEqual(name))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Gets the emitted identifier name assigned to <paramref name="cell"/>.
    /// </summary>
    /// <param name="cell">The cell to name.</param>
    /// <returns>The emitted identifier name.</returns>
    public string ResolveCellName(Cell cell) => GetCellName(cell);

    /// <inheritdoc/>
    public override void WriteUnary(Variable target, Operator @operator, Variable destination)
    {
        WriteAssignment(
            destination,
            Join(GetOperatorText(@operator), GetOperandName(target, UnaryPrecedence)));
    }

    /// <inheritdoc/>
    public override void WriteBinary(
        Variable left,
        Variable right,
        Operator @operator,
        Variable destination)
    {
        var (_, leftPrecedence, rightPrecedence) = BinaryPrecedence(@operator);
        string lhs = GetOperandName(left, leftPrecedence);

        if (Minify && @operator == Operator.Concat && EndsInHex(lhs))
        {
            lhs += " ";
        }

        WriteAssignment(
            destination,
            Operate(lhs, GetOperatorText(@operator), GetOperandName(right, rightPrecedence)));
    }

    /// <inheritdoc/>
    public override void WriteCall(
        Variable callee,
        IEnumerable<Variable> arguments,
        IEnumerable<Variable> destinations,
        bool usesVariadic,
        bool setsVariadic)
    {
        string call = $"{GetPrefixName(callee)}({BuildArgumentList(arguments, usesVariadic)})";
        WriteCallExpression(call, [.. destinations], setsVariadic);
    }

    /// <inheritdoc/>
    public override void WriteFastCall(
        BuiltIn builtIn,
        IEnumerable<Variable> arguments,
        IEnumerable<Variable> destinations,
        bool usesVariadic,
        bool setsVariadic)
    {
        string call = $"{LuauBuiltInNames.Get(builtIn)}({BuildArgumentList(arguments, usesVariadic)})";
        WriteCallExpression(call, [.. destinations], setsVariadic);
    }

    /// <inheritdoc/>
    public override void WriteNameCall(
        Variable callee,
        string method,
        IEnumerable<Variable> arguments,
        IEnumerable<Variable> destinations,
        bool usesVariadic,
        bool setsVariadic)
    {
        string call = $"{GetPrefixName(callee)}:{method}({BuildArgumentList(arguments, usesVariadic)})";
        WriteCallExpression(call, [.. destinations], setsVariadic);
    }

    // A call to a function the IR does not name as an operand, which an extension instruction
    // prints as. The callee is text because nothing in the IR defines it.
    /// <summary>
    /// Writes a call to a function the IR does not name as an operand (extension instructions).
    /// </summary>
    /// <param name="callee">The callee text.</param>
    /// <param name="arguments">The call arguments.</param>
    /// <param name="destinations">The variables receiving the results.</param>
    /// <param name="usesVariadic">Whether the variadic arguments are passed along.</param>
    /// <param name="setsVariadic">Whether the results fill the variadic slots.</param>
    public void WriteCustomCall(
        string callee,
        IEnumerable<LuauArgument> arguments,
        IEnumerable<Variable> destinations,
        bool usesVariadic = false,
        bool setsVariadic = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(callee);

        WriteCallExpression(
            $"{callee}({BuildArgumentList(arguments, usesVariadic)})",
            [.. destinations],
            setsVariadic);
    }

    /// <inheritdoc/>
    public override void WriteLoadArgument(int index, Variable destination)
    {
        WriteAssignment(destination, GetArgumentName(index));
    }

    /// <inheritdoc/>
    public override void WriteLoadVariadic(IEnumerable<Variable> destinations)
    {
        FlushVariadic();
        WriteMultiAssignment([.. destinations], "...");
    }

    /// <inheritdoc/>
    public override void WritePhi(List<PhiCandidate> candidates, Variable destination)
    {
        throw new InvalidOperationException(
            "A phi instruction survived SSA destruction; Luau emission requires destructed SSA.");
    }

    /// <inheritdoc/>
    public override void WriteReturn(IEnumerable<Variable> arguments, bool usesVariadic)
    {
        var values = arguments.Select(GetVariableName).ToList();

        if (usesVariadic)
        {
            values.Add(TakeVariadic());
        }
        else
        {
            FlushVariadic();
        }

        WriteStatement(values.Count == 0 ? "return" : Words("return", string.Join(Comma, values)));
    }

    /// <inheritdoc/>
    public override void WriteJump(BasicBlock target)
    {
        WriteJump(target, suppressContinue: false);
    }

    // `suppressContinue` is for the jump that ends a loop body: reaching the end of
    // the body already means the next iteration, so the `continue` is not written.
    /// <summary>
    /// Writes a jump as `break`/`continue` when it targets the current loop; otherwise nothing, since the structured traversal places the target next.
    /// </summary>
    /// <param name="target">The target block.</param>
    /// <param name="suppressContinue">Whether to skip writing a trailing `continue`.</param>
    public void WriteJump(BasicBlock target, bool suppressContinue)
    {
        FlushVariadic();

        if (_loops.TryPeek(out var loop))
        {
            if (loop.ContinueTarget == target)
            {
                if (!suppressContinue)
                {
                    WriteStatement("continue");
                }

                return;
            }

            if (loop.BreakTarget == target)
            {
                WriteStatement("break");
                return;
            }
        }

        // The structured traversal already places the target immediately
        // after the current block; nothing to write.
    }

    /// <inheritdoc/>
    public override void WriteGenericForLoop(
        Variable iterator,
        Variable state,
        Variable control,
        IEnumerable<Variable> loopVariables,
        BasicBlock body,
        BasicBlock exit)
    {
        WriteGenericForLoop(iterator, state, control, loopVariables, body, exit, kept: null);
    }

    public void WriteGenericForLoop(
        Variable iterator,
        Variable state,
        Variable control,
        IEnumerable<Variable> loopVariables,
        BasicBlock body,
        BasicBlock exit,
        /// <summary>
        /// Writes a generic-for loop header and opens its scope.
        /// </summary>
        /// <param name="iterator">The iterator function.</param>
        /// <param name="state">The state variable.</param>
        /// <param name="control">The control variable.</param>
        /// <param name="loopVariables">The variables bound per iteration.</param>
        /// <param name="body">The loop body block.</param>
        /// <param name="exit">The exit block.</param>
        /// <param name="kept">Loop variables still used after the loop, synced back each iteration.</param>
        IReadOnlySet<Variable>? kept)
    {
        FlushVariadic();

        List<(string Loop, Variable Kept)> syncs = [];
        var variables = DeclareLoopVariables(loopVariables, kept, syncs);

        string values = $"{GetVariableName(iterator)}{Comma}{GetVariableName(state)}{Comma}{GetVariableName(control)}";
        WriteStatement(Words($"for {string.Join(Comma, variables)} in", values, "do"));
        OpenScope(ScopeKind.Loop, new LoopContext(body, exit));

        foreach (var name in variables)
        {
            DeclareLocal(name);
        }

        foreach (var (loop, variable) in syncs)
        {
            WriteAssignment(variable, loop);
        }
    }

    // A generic for whose iterator, state and control all come from one call:
    // `for k, v in ipairs(t)` instead of `for k, v in iter, state, control`.
    /// <summary>
    /// Writes <c>for ... in &lt;call&gt; do</c> when the loop's iterator, state and control come from one call.
    /// </summary>
    /// <param name="call">The call producing them.</param>
    /// <param name="loopVariables">The variables bound per iteration.</param>
    /// <param name="body">The loop body block.</param>
    /// <param name="exit">The exit block.</param>
    /// <param name="kept">Loop variables still used after the loop, synced back each iteration.</param>
    public void WriteGenericForLoopHeader(
        LuauCall call,
        IEnumerable<Variable> loopVariables,
        BasicBlock body,
        BasicBlock exit,
        IReadOnlySet<Variable>? kept = null)
    {
        FlushVariadic();

        List<(string Loop, Variable Kept)> syncs = [];
        var variables = DeclareLoopVariables(loopVariables, kept, syncs);

        WriteStatement(Words($"for {string.Join(Comma, variables)} in", RenderCall(call), "do"));
        OpenScope(ScopeKind.Loop, new LoopContext(body, exit));

        foreach (var name in variables)
        {
            DeclareLocal(name);
        }

        foreach (var (loop, variable) in syncs)
        {
            WriteAssignment(variable, loop);
        }
    }

    /// <inheritdoc/>
    public override void WriteNumericForLoop(
        Variable counter,
        Variable limit,
        Variable step,
        BasicBlock body,
        BasicBlock exit)
    {
        WriteNumericForLoopHeader(counter, initial: null, limit, step, body, exit);
    }

    // A numeric for whose initial value the emitter folded out of the preheader:
    // `for i = 1, n, 1` instead of `i = 1` followed by `for i = i, n, 1`.
    /// <summary>
    /// Writes a numeric-for header and opens its scope.
    /// </summary>
    /// <param name="counter">The loop counter variable.</param>
    /// <param name="initial">The start value computed in the preheader, when folded out of the header.</param>
    /// <param name="limit">The upper limit variable.</param>
    /// <param name="step">The step variable.</param>
    /// <param name="body">The loop body block.</param>
    /// <param name="exit">The exit block.</param>
    /// <param name="keepsCounter">Whether the counter is read after the loop and must be kept in sync.</param>
    public void WriteNumericForLoopHeader(
        Variable counter,
        Variable? initial,
        Variable limit,
        Variable step,
        BasicBlock body,
        BasicBlock exit,
        bool keepsCounter = false)
    {
        FlushVariadic();

        // The initial value is read before the loop variable enters scope, so a
        // shadowing read is the value computed by the preheader.
        string start = initial is null ? GetVariableName(counter) : GetVariableName(initial);

        // A numeric for declares its own variable, so a counter that is read after the
        // loop - a `break` leaves the body with the value it reached - must not be
        // shadowed by it: the header advances a name of its own and the counter is kept
        // up to date at the top of every iteration, before anything can leave the body.
        string name = keepsCounter
            ? NameVariable(new Variable("__for"))
            : NameVariable(counter);
        string stop = GetVariableName(limit);
        string increment = GetVariableName(step);
        string range = increment == "1"
            ? $"{start}{Comma}{stop}"
            : $"{start}{Comma}{stop}{Comma}{increment}";
        WriteStatement(Words($"for {name}{EqualsSign}{range}", "do"));
        OpenScope(ScopeKind.Loop, new LoopContext(body, exit));
        DeclareLocal(name);

        if (keepsCounter)
        {
            WriteAssignment(counter, name);
        }
    }

    // Helpers

    private List<string> DeclareLoopVariables(
        IEnumerable<Variable> loopVariables,
        IReadOnlySet<Variable>? kept,
        List<(string Loop, Variable Kept)> syncs)
    {
        var variables = new List<string>();

        foreach (var loopVariable in loopVariables)
        {
            if (kept is not null && kept.Contains(loopVariable))
            {
                // The code reads this loop variable after the loop, so the header must not
                // shadow it: the loop advances a name of its own, copied into the variable
                // at the top of every iteration, before anything can leave the body.
                string name = NameVariable(new Variable("__for"));
                variables.Add(name);
                syncs.Add((name, loopVariable));
                continue;
            }

            variables.Add(NameVariable(loopVariable));
        }

        return variables;
    }

    private List<string> DeclareLoopVariables(IEnumerable<Variable> loopVariables)
    {
        var variables = loopVariables.Select(NameVariable).ToList();

        foreach (var variable in variables)
        {
            DeclareLocal(variable);
        }

        return variables;
    }

    private string RenderCall(LuauCall call)
    {
        var argumentTexts = call.Arguments.Select(GetVariableName).ToList();
        if (call.VariadicArgument is { } variadicArg)
        {
            argumentTexts.Add(RenderCall(variadicArg));
        }

        var arguments = string.Join(Comma, argumentTexts);

        if (call.BuiltIn is { } builtIn)
        {
            return $"{builtIn}({arguments})";
        }

        string callee = GetPrefixName(call.Callee ?? throw new InvalidOperationException("A call needs a callee."));

        return call.Method is { } method
            ? $"{callee}:{method}({arguments})"
            : $"{callee}({arguments})";
    }

    private void WriteAssignment(Variable destination, string rhs)
    {
        FlushVariadic();

        string name = NameVariable(destination);

        // A copy that lands in the local the value already sits in writes nothing:
        // values that never overlap can share a local, and so can a copy and the
        // value it duplicates.
        if (rhs == name)
        {
            return;
        }

        if (DeclareLocal(name))
        {
            WriteStatement($"local {name}{EqualsSign}{rhs}");
            return;
        }

        WriteStatement($"{name}{EqualsSign}{rhs}");
    }

    private void WriteMultiAssignment(IReadOnlyList<Variable> destinations, string rhs)
    {
        if (destinations.Count == 0)
        {
            WriteStatement(rhs);
            return;
        }

        var names = destinations.Select(NameVariable).Distinct().ToList();
        var fresh = names.Where(name => DeclareLocal(name)).ToList();

        if (fresh.Count == names.Count)
        {
            WriteStatement($"local {string.Join(Comma, names)}{EqualsSign}{rhs}");
            return;
        }

        if (fresh.Count > 0)
        {
            WriteStatement($"local {string.Join(Comma, fresh)}");
        }

        WriteStatement($"{string.Join(Comma, names)}{EqualsSign}{rhs}");
    }

    private void WriteCallExpression(string call, IReadOnlyList<Variable> destinations, bool setsVariadic)
    {
        FlushVariadic();

        if (setsVariadic)
        {
            if (destinations.Count > 0)
            {
                throw new NotSupportedException(
                    "A call that overflows to variadic values cannot also fix destinations without a temporary.");
            }

            CurrentFrame.PendingVariadic = call;
            return;
        }

        WriteMultiAssignment(destinations, call);
    }

    private string BuildArgumentList(IEnumerable<LuauArgument> arguments, bool usesVariadic)
    {
        var values = arguments.Select(argument => argument.Text ?? GetVariableName(argument.Variable!)).ToList();

        if (usesVariadic)
        {
            values.Add(TakeVariadic());
        }
        else
        {
            FlushVariadic();
        }

        return string.Join(Comma, values);
    }

    private string BuildArgumentList(IEnumerable<Variable> arguments, bool usesVariadic)
    {
        var values = arguments.Select(GetVariableName).ToList();

        if (usesVariadic)
        {
            values.Add(TakeVariadic());
        }
        else
        {
            FlushVariadic();
        }

        return string.Join(Comma, values);
    }

    private void FlushVariadic()
    {
        if (_frames.Count == 0 || CurrentFrame.PendingVariadic is not { } expression)
        {
            return;
        }

        CurrentFrame.PendingVariadic = null;
        WriteStatement(expression);
    }

    private string TakeVariadic()
    {
        string expression = CurrentFrame.PendingVariadic ?? "...";
        CurrentFrame.PendingVariadic = null;
        return expression;
    }

    /// <summary>
    /// Maps an IR operator to its Luau precedence.
    /// </summary>
    /// <param name="operator">The operator to map.</param>
    /// <returns>The Luau precedence.</returns>
    public static int GetOperatorPrecedence(Operator @operator)
    {
        return @operator switch
        {
            Operator.Or => 1,
            Operator.And => 2,
            Operator.EqualEqual or Operator.NotEqual or Operator.LessThan
                or Operator.LessThanOrEqual or Operator.GreaterThan or Operator.GreaterThanOrEqual => 3,
            Operator.Concat => 4,
            Operator.Plus or Operator.Minus => 5,
            Operator.Multiply or Operator.Divide or Operator.FloorDivide or Operator.Mod => 6,
            Operator.Not or Operator.Length => UnaryPrecedence,
            Operator.Pow => 8,
            _ => throw new NotSupportedException($"No Luau precedence is mapped for '{@operator}'."),
        };
    }

    // Equal precedence needs parentheses on the side opposite the associativity:
    // keep both (a ^ b) ^ c and a - (b - c) grouped as written.
    internal static (int Expression, int Left, int Right) BinaryPrecedence(Operator op)
    {
        int precedence = GetOperatorPrecedence(op);

        return IsRightAssociative(op)
            ? (precedence, precedence + 1, precedence)
            : (precedence, precedence, precedence + 1);
    }

    /// <summary>
    /// Whether an IR operator is right-associative in Luau.
    /// </summary>
    /// <param name="operator">The operator to test.</param>
    public static bool IsRightAssociative(Operator @operator)
    {
        return @operator is Operator.Concat or Operator.Pow;
    }

    /// <summary>
    /// Maps an IR operator to its Luau text.
    /// </summary>
    /// <param name="operator">The operator to map.</param>
    /// <returns>The operator's text.</returns>
    public static string GetOperatorText(Operator @operator)
    {
        return @operator switch
        {
            Operator.Plus => "+",
            Operator.Minus => "-",
            Operator.Multiply => "*",
            Operator.Divide => "/",
            Operator.FloorDivide => "//",
            Operator.Mod => "%",
            Operator.Pow => "^",
            Operator.Concat => "..",
            Operator.And => "and",
            Operator.Or => "or",
            Operator.EqualEqual => "==",
            Operator.NotEqual => "~=",
            Operator.LessThan => "<",
            Operator.LessThanOrEqual => "<=",
            Operator.GreaterThan => ">",
            Operator.GreaterThanOrEqual => ">=",
            Operator.Length => "#",
            Operator.Not => "not ",
            _ => throw new NotSupportedException($"No Luau operator is mapped for '{@operator}'."),
        };
    }
}