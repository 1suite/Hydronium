using Hydronium.Core;
using Hydronium.Core.Analysis;
using Hydronium.Core.ControlFlow.Nodes;
using Hydronium.Core.Instructions;
using Hydronium.Core.Ssa;

namespace Hydronium.Emitters.Luau;

// Lowers an optimized Closure tree back to executable Luau. Emission is
// destructive (SSA destruction runs once per closure before structuring), and
// nested closures are discovered through a queue, like PseudoEmitter.
/// <summary>
/// Lowers an optimized closure tree back to executable Luau source.
/// </summary>
public sealed class LuauEmitter : IEmitter<Closure>
{
    // How far a folded value may travel from where it is produced to where it is
    // printed again.
    private enum InlineKind
    {
        // A literal, free to repeat anywhere: nil, booleans and numbers.
        Constant,

        // A single-use value whose text does not depend on when it is read.
        Stable,

        // A single-use value that observes mutable state (a global, a table, a
        // capture box) or that reads a value rewritten along the way, so it may
        // only be folded into a later instruction of the same block.
        Local,
    }

    private sealed class PreparedClosure(StructuredNode tree, List<BasicBlock> blocks)
    {
        public StructuredNode Tree = tree;
        public List<BasicBlock> Blocks = blocks;
        public readonly List<Cell> TopCells = [];
        public readonly Dictionary<BasicBlock, List<Cell>> LocalCells = [];
        public readonly HashSet<SetCellInstruction> InlineCellInits = [];
        public readonly Dictionary<LoadClosureInstruction, Cell> InlineCellFunctions = [];

        // Emission-order position of each instruction of the closure.
        public readonly Dictionary<Instruction, long> Positions = [];

        // Extra `do ... end` scopes freeing a captured local's register once its cell
        // dies, planned only for closures that would otherwise pass Luau's
        // active-local cap. Ranges with the same end share one scope.
        public readonly HashSet<long> DoOpensAt = [];
        public readonly Dictionary<long, List<Cell>> DeclaresAt = [];
        public readonly HashSet<long> DoClosesAt = [];
        public readonly HashSet<(SequenceNode Sequence, int Index)> DoClosesAfterChild = [];

        // Values folded into the instruction that reads them, and plain copies
        // folded into the value they duplicate.
        public readonly Dictionary<Variable, LuauExpression> InlineExpressions = [];
        public readonly Dictionary<Variable, InlineKind> FoldKinds = [];
        public readonly Dictionary<Variable, Variable> Aliases = [];

        // Instructions whose text now lives inside a fold, so they are not written.
        public readonly HashSet<Instruction> FoldedInstructions = [];

        // Instructions a `for` header absorbed: their text prints in the header,
        // which is after everything else in their block and at the top of the
        // block that follows.
        public readonly HashSet<Instruction> HeaderInstructions = [];

        // Tables whose stores were folded back into their constructor.
        public readonly Dictionary<NewTableInstruction, IReadOnlyList<LuauTableEntry>> TableLiterals = [];

        // Loop headers that absorbed the instruction setting up their operand.
        public readonly Dictionary<NumericForNode, Variable> NumericForInitials = [];
        public readonly Dictionary<GenericForNode, LuauCall> GenericForCalls = [];

        // Variables a `for` header declares, and the ones that have to be declared
        // at the top of the closure.
        public readonly HashSet<Variable> LoopVariables = [];
        public List<Variable> Hoisted = [];

        // The local of the closure each value is stored in, and the values that own
        // one: values dead at the same time share a single `local`.
        public readonly Dictionary<Variable, Variable> Slots = [];
        public List<Variable> SlotOwners = [];
    }

    private readonly LuauWriter _w = new();
    private readonly Queue<Closure> _closureQueue = new();
    private readonly HashSet<Closure> _seenClosures = [];
    private readonly Dictionary<Closure, PreparedClosure> _prepared = [];
    private readonly Stack<PreparedClosure> _emitting = new();
    private readonly Dictionary<Type, Action<LuauWriter, Instruction>> _instructionWriters = [];

    // `--; Bn` markers name the block a statement came from: useful while reading
    // a dump of the IR, noise in decompiled source.
    /// <summary>
    /// Whether to emit `--; Bn` block markers as comments.
    /// </summary>
    public bool BlockComments { get; init; } = true;

    // Writing for size: no indentation, no comments, single-letter names reused once
    // their scope ends, and the whole chunk on one line.
    /// <summary>
    /// Whether to emit the smallest source possible: one line, no comments, and short
    /// names reused once the scope that declared them ends.
    /// </summary>
    public bool Minify { get; init; }

    /// <summary>
    /// Whether to pack non-overlapping variable live ranges into shared register slots.
    /// Defaults to <see langword="true"/> to stay under Luau's 200 active-local limit;
    /// when <see langword="false"/>, closures within the budget emit distinct locals.
    /// </summary>
    public bool ReuseRegisterSlots { get; init; } = true;

    /// <summary>
    /// Whether to preserve usable source/semantic <see cref="Variable.Name"/> values
    /// instead of numbering every local <c>v0</c>, <c>v1</c>, ...
    /// </summary>
    public bool PreserveVariableNames { get; init; }

    /// <summary>
    /// Whether to emit <c>local function name(...)</c> instead of
    /// <c>local name = function(...)</c> for freshly declared local closures.
    /// </summary>
    public bool PreferLocalFunctions { get; init; }

    /// <summary>
    /// Whether to omit redundant parentheses around negative numeric literals in
    /// unambiguous positions (for example, <c>-250</c> instead of <c>(-250)</c>).
    /// </summary>
    public bool CleanNegativeLiterals { get; init; }

    /// <summary>
    /// Whether to collapse double negation (<c>if not (not expr) then</c>) when
    /// flipping an empty <c>if</c> arm.
    /// </summary>
    public bool SimplifyNegatedConditions { get; init; }

    /// <summary>
    /// Whether to fold a single-result <c>UsesVariadic</c> call paired with its
    /// immediately preceding <c>SetsVariadic</c> argument call into its sole consumer
    /// (for example, <c>loadstring(game:HttpGet(url))()</c>).
    /// </summary>
    public bool InlineVariadicCalls { get; init; }

    /// <summary>
    /// Whether to allocate synthetic cell names from the unified <c>vN</c> pool instead
    /// of emitting <c>c0</c>, <c>c0_</c>, <c>c0__</c>.
    /// </summary>
    public bool UnifyCellNames { get; init; }

    /// <summary>
    /// Whether to group pre-declared cells on one line and emit <c>local name = expr</c>
    /// (or <c>local function name(...)</c>) at a cell's first dominating store when safe.
    /// </summary>
    public bool InlineCellDeclarations { get; init; }

    /// <summary>
    /// Whether to omit a redundant trailing bare <c>return</c> at the end of a closure.
    /// </summary>
    public bool OmitTrailingBareReturn { get; init; }

    /// <summary>
    /// Emits the whole program rooted at <paramref name="root"/>.
    /// </summary>
    /// <param name="root">The root closure to emit.</param>
    /// <returns>The Luau source.</returns>
    public string Emit(Closure root)
    {
        _w.Clear();
        _w.Minify = Minify;
        _w.PreserveVariableNames = PreserveVariableNames && !Minify;
        _w.PreferLocalFunctions = PreferLocalFunctions && !Minify;
        _w.CleanNegativeLiterals = CleanNegativeLiterals;
        _w.SimplifyNegatedConditions = SimplifyNegatedConditions;
        _w.UnifyCellNames = UnifyCellNames && !Minify;
        _w.InlineCellDeclarations = InlineCellDeclarations && !Minify;

        // A `--` comment would swallow the rest of a single-line chunk.
        _w.BlockComments = BlockComments && !Minify;
        _closureQueue.Clear();
        _seenClosures.Clear();
        _prepared.Clear();
        _emitting.Clear();

        _w.ReserveNames(CollectGlobalNames(root));
        Prepare(root);

        EmitClosure(root, destination: null);

        return _w.ToString();
    }

    // The emitter knows the instructions the core ships with. An instruction a consumer adds is
    // written by the writer registered for its type, so extensions stay out of this assembly.
    /// <summary>
    /// Registers a writer for a custom instruction type, so extension instructions can be emitted.
    /// </summary>
    /// <param name="write">The callback writing the instruction.</param>
    /// <returns>This emitter, for chaining.</returns>
    public LuauEmitter RegisterInstructionWriter<TInstruction>(Action<LuauWriter, TInstruction> write)
        where TInstruction : Instruction
    {
        ArgumentNullException.ThrowIfNull(write);

        _instructionWriters[typeof(TInstruction)] = (
            writer,
            instruction) => write(writer, (TInstruction)instruction);

        return this;
    }

    // Destructs SSA and structures every closure ahead of emission. Doing this
    // up front means the writer never observes a half-prepared nested closure.
    private void Prepare(Closure root)
    {
        Enqueue(root);

        while (_closureQueue.TryDequeue(out var closure))
        {
            _ = SsaDestructor.DestructClosure(closure);

            var tree = new ControlFlowBuilder(closure).Structure();
            var prepared = new PreparedClosure(tree, CollectBlocks(tree));
            var writes = CollectWriteCounts(closure);

            PlanCells(prepared, closure);
            PlanLoopHeaders(prepared, tree, writes);
            PlanExpressions(prepared, closure, writes);
            if (InlineCellDeclarations && !Minify)
            {
                PlanInlineCellDeclarations(prepared, closure, writes);
            }
            prepared.Hoisted = CollectHoistedVariables(closure, prepared);
            if (ReuseRegisterSlots || ExceedsUnpackedLocalBudget(closure, prepared))
            {
                PlanSlots(prepared, closure);
            }
            PlanDoRanges(prepared, closure);
            PlanInitializers(prepared);

            _prepared[closure] = prepared;

            foreach (var instruction in closure.GetAllInstructions())
            {
                if (instruction is LoadClosureInstruction loadClosure)
                {
                    Enqueue(loadClosure.Value);
                }
            }
        }
    }

    // A slot first written in the outer entry block is visible everywhere after it.
    // Keep forward declarations for branch merges and synthetic capture scopes.
    private void PlanInitializers(PreparedClosure prepared)
    {
        if (prepared.DoOpensAt.Count != 0 || prepared.Tree is not SequenceNode sequence
            || sequence.Children.FirstOrDefault() is not BasicBlockNode entry)
        {
            return;
        }

        var initialized = new HashSet<Variable>();
        var owners = prepared.SlotOwners.ToHashSet();

        foreach (var instruction in entry.Block.Instructions)
        {
            if (prepared.FoldedInstructions.Contains(instruction)
                || ReferenceEquals(instruction, entry.Block.Terminator))
            {
                continue;
            }

            foreach (var destination in GetDestinations(instruction))
            {
                var owner = prepared.Slots.GetValueOrDefault(destination, destination);

                if (owners.Contains(owner))
                {
                    initialized.Add(owner);
                }
            }

            // One shared declaration beats repeating `local` at separate writes.
            if (Minify && initialized.Count > 0)
            {
                if (initialized.Count == owners.Count && prepared.Hoisted.Count == 0)
                {
                    prepared.SlotOwners.Clear();
                }

                return;
            }
        }

        prepared.SlotOwners.RemoveAll(initialized.Contains);
    }

    private void Enqueue(Closure closure)
    {
        if (_seenClosures.Add(closure))
        {
            _closureQueue.Enqueue(closure);
        }
    }

    private void EmitClosure(Closure closure, Variable? destination, string? overrideName = null)
    {
        if (!_prepared.TryGetValue(closure, out var prepared))
        {
            throw new InvalidOperationException("The closure was emitted before being prepared.");
        }

        using (_w.WriteClosure(closure, prepared.Blocks, destination, overrideName))
        {
            _w.SetInlineExpressions(prepared.InlineExpressions, prepared.Aliases);
            _w.SetSlots(prepared.Slots);
            _w.PreDeclareCells(prepared.TopCells);
            _w.PreDeclareVariables(prepared.Hoisted.Concat(prepared.SlotOwners));

            _emitting.Push(prepared);
            EmitNode(prepared.Tree, isTail: false, isClosureTail: true);
            _emitting.Pop();
        }
    }

    // `isTail` marks the last statement of a loop body: a `continue` there is what
    // falling out of the body already does, so it is not written.
    private void EmitNode(StructuredNode node, bool isTail = false, bool isClosureTail = false)
    {
        switch (node)
        {
            case SequenceNode sequence:
                EmitSequence(sequence, isTail, isClosureTail);
                break;

            case BasicBlockNode block:
                EmitBlock(block.Block, suppressJump: false, suppressBranch: false, isTail, isClosureTail);
                break;

            case IfNode:
                throw new InvalidOperationException("An if node must directly follow its branch block.");

            case LoopNode loop:
                _w.WriteLoopHeader(FirstBlock(loop.Body));
                EmitNode(loop.Body, isTail: true);
                _w.WriteEndBlock();
                break;

            case NumericForNode numericFor:
                // A counter the header cannot declare is one the code reads after the loop:
                // the loop then has to keep it in sync instead of shadowing it.
                bool counterOutlivesLoop = !_emitting.TryPeek(out var numericForPrepared)
                    || !numericForPrepared.LoopVariables.Contains(numericFor.Counter);

                _w.WriteNumericForLoopHeader(
                    numericFor.Counter,
                    numericForPrepared?.NumericForInitials.GetValueOrDefault(numericFor),
                    numericFor.Limit,
                    numericFor.Step,
                    numericFor.BodyBlock,
                    numericFor.ExitBlock,
                    keepsCounter: counterOutlivesLoop);
                EmitNode(numericFor.Body, isTail: true);
                _w.WriteEndBlock();
                break;

            case GenericForNode genericFor:
                EmitGenericFor(genericFor);
                EmitNode(genericFor.Body, isTail: true);
                _w.WriteEndBlock();
                break;

            case FlaggedLoopNode flagged:
                // The flag is declared where the guarded loop starts, so the body and
                // the exit chain both see it.
                _w.WriteLoadBoolean(false, flagged.Flag);
                EmitNode(flagged.Loop);
                _w.WriteExitGuard(flagged.Flag);
                EmitNode(flagged.Exit, isTail);
                _w.WriteEndBlock();
                break;

            case SetFlagNode setFlag:
                _w.WriteLoadBoolean(true, setFlag.Flag);
                break;

            case BreakNode:
                _w.WriteBreak();
                break;

            case ContinueNode:
                if (!isTail)
                {
                    _w.WriteContinue();
                }

                break;

            default:
                throw new NotSupportedException($"Unhandled structured node '{node.GetType().Name}'.");
        }
    }

    private void EmitGenericFor(GenericForNode genericFor)
    {
        var kept = _emitting.TryPeek(out var prepared)
            ? genericFor.LoopVariables.Where(variable => !prepared.LoopVariables.Contains(variable)).ToHashSet()
            : null;

        if (prepared is not null && prepared.GenericForCalls.TryGetValue(genericFor, out var call))
        {
            _w.WriteGenericForLoopHeader(
                call,
                genericFor.LoopVariables,
                genericFor.BodyBlock,
                genericFor.ExitBlock,
                kept);
            return;
        }

        _w.WriteGenericForLoop(
            genericFor.Iterator,
            genericFor.State,
            genericFor.Control,
            genericFor.LoopVariables,
            genericFor.BodyBlock,
            genericFor.ExitBlock,
            kept);
    }

    private void EmitSequence(SequenceNode sequence, bool isTail, bool isClosureTail = false)
    {
        JumpIfInstruction? branch = null;

        for (int i = 0; i < sequence.Children.Count; i++)
        {
            var child = sequence.Children[i];
            bool isLastChild = i + 1 == sequence.Children.Count;
            bool childIsTail = isTail && isLastChild;
            bool childIsClosureTail = isClosureTail && isLastChild;

            EmitChild(child, i, childIsTail, childIsClosureTail);

            // A live range that ends inside this child closes its `do` here.
            if (_emitting.TryPeek(out var prepared)
                && prepared.DoClosesAfterChild.Contains((sequence, i)))
            {
                _w.WriteEndBlock();
            }
        }

        void EmitChild(StructuredNode child, int index, bool childIsTail, bool childIsClosureTail)
        {
            if (child is BasicBlockNode blockNode)
            {
                // A trailing continue/break is the structured form of this
                // block's jump, so the jump itself must not be written twice.
                bool suppressJump = index + 1 < sequence.Children.Count
                    && sequence.Children[index + 1] is ContinueNode or BreakNode;

                // A following if/for node owns this block's terminator. A guarded loop
                // still opens with the for header, so it owns it too.
                bool suppressTerminator = index + 1 < sequence.Children.Count
                    && sequence.Children[index + 1] is IfNode or NumericForNode or GenericForNode or FlaggedLoopNode;

                EmitBlock(blockNode.Block, suppressJump, suppressTerminator, childIsTail, childIsClosureTail);
                branch = blockNode.Block.Terminator as JumpIfInstruction;
                return;
            }

            if (child is IfNode ifNode)
            {
                if (branch is null)
                {
                    throw new InvalidOperationException("An if node has no branch instruction to attach to.");
                }

                _w.WriteJumpIf(ifNode.Condition, branch.TruthyTarget, branch.FalsyTarget);
                branch = null;

                EmitNode(ifNode.Then, childIsTail, childIsClosureTail);

                EmitElse(ifNode.Else, childIsTail, childIsClosureTail);

                _w.WriteEndBlock();
                return;
            }

            branch = null;
            EmitNode(child, childIsTail, isClosureTail: false);
        }
    }

    // The else of an if, flattened into `elseif` arms where the chain link
    // carries nothing but its terminator.
    private void EmitElse(StructuredNode? elseNode, bool isTail, bool isClosureTail = false)
    {
        if (elseNode is null)
        {
            return;
        }

        // Only flatten when the arm before the chain printed content: an empty arm is
        // better served by the negation WriteElseHeader applies, which does not compose
        // with an elseif arm, so such a chain keeps its nested form.
        if (_w.CurrentIfArmHasContent && TryGetElseIfLink(elseNode, out var innerIf))
        {
            _w.WriteElseIfHeader(innerIf.Condition);
            EmitNode(innerIf.Then, isTail, isClosureTail);
            EmitElse(innerIf.Else, isTail, isClosureTail);
            return;
        }

        _w.WriteElseHeader();
        EmitNode(elseNode, isTail, isClosureTail);
    }

    private bool TryGetElseIfLink(StructuredNode elseNode, out IfNode innerIf)
    {
        innerIf = null!;

        if (elseNode is not SequenceNode sequence || sequence.Children.Count != 2
            || sequence.Children[0] is not BasicBlockNode blockNode
            || sequence.Children[1] is not IfNode inner)
        {
            return false;
        }

        var block = blockNode.Block;

        if (block.Terminator is not JumpIfInstruction)
        {
            return false;
        }

        // Without the prepared plan there is no way to know the block prints nothing,
        // so the chain stays nested.
        if (!_emitting.TryPeek(out var prepared))
        {
            return false;
        }

        // Every non-terminator instruction must be folded into the expression that
        // reads it (the branch condition above all): a folded instruction still sits in
        // the block but prints at its reader, so skipping the block loses no text. Any
        // instruction that would print as a statement runs when the outer condition
        // fails and has no place in an `elseif` header, so the chain stays nested.
        foreach (var instruction in block.Instructions)
        {
            if (ReferenceEquals(instruction, block.Terminator))
            {
                continue;
            }

            if (!prepared.FoldedInstructions.Contains(instruction)
                && !prepared.HeaderInstructions.Contains(instruction))
            {
                return false;
            }
        }

        // Cell declarations and `do` ranges are written with the block, so a block that
        // owns any cannot be skipped.
        if (prepared.LocalCells.ContainsKey(block) || BlockHasDoRange(prepared, block))
        {
            return false;
        }

        innerIf = inner;
        return true;
    }

    private static bool BlockHasDoRange(PreparedClosure prepared, BasicBlock block)
    {
        foreach (var instruction in block.Instructions)
        {
            if (prepared.Positions.TryGetValue(instruction, out long position)
                && (prepared.DoOpensAt.Contains(position)
                    || prepared.DeclaresAt.ContainsKey(position)
                    || prepared.DoClosesAt.Contains(position)))
            {
                return true;
            }
        }

        return false;
    }

    private void EmitBlock(BasicBlock block, bool suppressJump, bool suppressBranch, bool isTail, bool isClosureTail = false)
    {
        using (_w.WriteBlock(block))
        {
            var prepared = _emitting.TryPeek(out var current) ? current : null;

            if (prepared is not null && prepared.LocalCells.TryGetValue(block, out var cells))
            {
                _w.DeclareCells(cells);
            }

            foreach (var instruction in block.Instructions)
            {
                // A live range starting here opens before its cells are declared, so
                // the declarations land inside the `do` and pop with it.
                if (prepared is not null && prepared.Positions.TryGetValue(instruction, out long position))
                {
                    if (prepared.DoOpensAt.Contains(position))
                    {
                        _w.WriteDoBlock();
                    }

                    if (prepared.DeclaresAt.TryGetValue(position, out var declared))
                    {
                        _w.DeclareCells(declared);
                    }
                }

                if (ReferenceEquals(instruction, block.Terminator))
                {
                    EmitTerminator(instruction, suppressJump, suppressBranch, isTail, isClosureTail);
                }
                else
                {
                    EmitInstruction(instruction);
                }

                // A live range ending at this instruction closes its `do` after it.
                if (prepared is not null
                    && prepared.Positions.TryGetValue(instruction, out position)
                    && prepared.DoClosesAt.Contains(position))
                {
                    _w.WriteEndBlock();
                }
            }
        }
    }

    private void EmitTerminator(Instruction terminator, bool suppressJump, bool suppressBranch, bool isTail, bool isClosureTail = false)
    {
        switch (terminator)
        {
            case ReturnInstruction @return:
                if (OmitTrailingBareReturn && isClosureTail && @return.Arguments.Count == 0 && !@return.UsesVariadic)
                {
                    break;
                }

                _w.WriteReturn(@return.Arguments, @return.UsesVariadic);
                break;

            case JumpInstruction jump:
                if (!suppressJump)
                {
                    _w.WriteJump(jump.Target, suppressContinue: isTail);
                }

                break;

            case JumpIfInstruction:
                if (!suppressBranch)
                {
                    throw new InvalidOperationException(
                        "A conditional branch must be emitted as a structured if node.");
                }

                break;

            case NumericForLoopInstruction or GenericForLoopInstruction:
                if (!suppressBranch)
                {
                    throw new InvalidOperationException("A loop terminator must be emitted as a structured for node.");
                }

                break;

            default:
                throw new NotSupportedException($"Unhandled terminator '{terminator.GetType().Name}'.");
        }
    }

    private void EmitInstruction(Instruction instruction)
    {
        if (_emitting.TryPeek(out var prepared) && prepared.FoldedInstructions.Contains(instruction))
        {
            // The value was folded into its single use, so the temporary is gone.
            return;
        }

        switch (instruction)
        {
            case LoadNilInstruction x:
                _w.WriteLoadNil(x.Destination);
                break;

            case LoadStringInstruction x:
                _w.WriteLoadString(x.Value, x.Destination);
                break;

            case LoadNumberInstruction x:
                _w.WriteLoadNumber(x.Value, x.Destination);
                break;

            case LoadIntegerInstruction x:
                _w.WriteLoadInteger(x.Value, x.Destination);
                break;

            case LoadBooleanInstruction x:
                _w.WriteLoadBoolean(x.Value, x.Destination);
                break;

            case LoadClosureInstruction x:
                if (prepared is not null && prepared.InlineCellFunctions.TryGetValue(x, out var targetCell))
                {
                    EmitClosure(x.Value, x.Destination, _w.ResolveCellName(targetCell));
                    break;
                }

                EmitClosure(x.Value, x.Destination);
                break;

            case GetGlobalInstruction x:
                _w.WriteGetGlobal(x.Global, x.Destination);
                break;

            case SetGlobalInstruction x:
                _w.WriteSetGlobal(x.Source, x.Global);
                break;

            case GetTableInstruction x:
                _w.WriteGetTable(x.Table, x.Key, x.Destination);
                break;

            case SetTableInstruction x:
                _w.WriteSetTable(x.Table, x.Key, x.Value);
                break;

            case SetLocalInstruction x:
                _w.WriteSetLocal(x.Source, x.Destination);
                break;

            case NewTableInstruction x:
                if (prepared is not null && prepared.TableLiterals.TryGetValue(x, out var entries))
                {
                    _w.WriteNewTableLiteral(x.Destination, entries);
                    break;
                }

                _w.WriteNewTable(x.Destination, x.Size);
                break;

            case AppendListInstruction x:
                _w.WriteAppendList(x.Table, x.Sources);
                break;

            case AppendListVariadicInstruction x:
                _w.WriteAppendListVariadic(x.Table);
                break;

            case LoadCellInstruction x:
                _w.WriteLoadCell(x.Cell, x.Destination);
                break;

            case SetCellInstruction x:
                _w.WriteSetCell(x.Cell, x.Value, declareLocal: prepared is not null && prepared.InlineCellInits.Contains(x));
                break;

            case UnaryInstruction x:
                _w.WriteUnary(x.Operand, x.Operator, x.Destination);
                break;

            case BinaryInstruction x:
                _w.WriteBinary(x.Left, x.Right, x.Operator, x.Destination);
                break;

            case CallInstruction x:
                _w.WriteCall(x.Callee, x.Arguments, x.Destinations, x.UsesVariadic, x.SetsVariadic);
                break;

            case FastCallInstruction x:
                _w.WriteFastCall(x.BuiltIn, x.Arguments, x.Destinations, x.UsesVariadic, x.SetsVariadic);
                break;

            case NameCallInstruction x:
                _w.WriteNameCall(x.Userdata, x.Method, x.Arguments, x.Destinations, x.UsesVariadic, x.SetsVariadic);
                break;

            case LoadArgumentInstruction x:
                _w.WriteLoadArgument(x.Index, x.Destination);
                break;

            case LoadVariadicInstruction x:
                _w.WriteLoadVariadic(x.Destinations);
                break;

            case PhiInstruction:
                throw new InvalidOperationException(
                    "A phi instruction survived SSA destruction; the closure was not prepared.");

            default:
                if (!TryWriteRegisteredInstruction(instruction))
                {
                    throw new NotSupportedException(
                        $"Unhandled instruction '{instruction.GetType().Name}' in Luau emission.");
                }

                break;
        }
    }

    private bool TryWriteRegisteredInstruction(Instruction instruction)
    {
        for (var type = instruction.GetType(); type is not null; type = type.BaseType)
        {
            if (_instructionWriters.TryGetValue(type, out var write))
            {
                write(_w, instruction);

                return true;
            }
        }

        return false;
    }

    private static BasicBlock FirstBlock(StructuredNode node)
    {
        return node switch
        {
            BasicBlockNode block => block.Block,
            SequenceNode sequence => FirstBlock(sequence.Children[0]),
            IfNode ifNode => FirstBlock(ifNode.Then),
            LoopNode loop => FirstBlock(loop.Body),
            FlaggedLoopNode flagged => FirstBlock(flagged.Loop),
            NumericForNode numericFor => numericFor.BodyBlock,
            GenericForNode genericFor => genericFor.BodyBlock,
            _ => throw new NotSupportedException($"'{node.GetType().Name}' does not contain a block."),
        };
    }

    private static List<BasicBlock> CollectBlocks(StructuredNode node)
    {
        var blocks = new List<BasicBlock>();
        Collect(node, blocks);
        return blocks;
    }

    private static void Collect(StructuredNode node, List<BasicBlock> blocks)
    {
        switch (node)
        {
            case SequenceNode sequence:
                foreach (var child in sequence.Children)
                {
                    Collect(child, blocks);
                }

                break;

            case BasicBlockNode block:
                blocks.Add(block.Block);
                break;

            case IfNode ifNode:
                Collect(ifNode.Then, blocks);

                if (ifNode.Else is not null)
                {
                    Collect(ifNode.Else, blocks);
                }

                break;

            case LoopNode loop:
                Collect(loop.Body, blocks);
                break;

            case FlaggedLoopNode flagged:
                Collect(flagged.Loop, blocks);
                Collect(flagged.Exit, blocks);
                break;

            case NumericForNode numericFor:
                Collect(numericFor.Body, blocks);
                break;

            case GenericForNode genericFor:
                Collect(genericFor.Body, blocks);
                break;
        }
    }

    // A capture box normally lives at the closure top, so every closure created
    // anywhere in the function shares it. When all of a cell's references are
    // dominated by the block that first stores it, the box can instead be
    // declared in that block: a cell declared in a loop body then gets a fresh
    // box per iteration, which is what a source-level `local` capture means.
    private static void PlanCells(PreparedClosure prepared, Closure closure)
    {
        var dominators = new DominatorAnalysis(closure);
        var loadBlocks = CollectNestedClosureLoads(closure);
        var parents = CollectNestedClosureParents(closure);

        var order = new Dictionary<BasicBlock, int>();
        var appearances = new Dictionary<BasicBlock, int>();

        for (int i = 0; i < prepared.Blocks.Count; i++)
        {
            var block = prepared.Blocks[i];
            order.TryAdd(block, i);
            appearances[block] = appearances.GetValueOrDefault(block) + 1;
        }

        var cells = closure
            .GetAllCells()
            .Where(cell => cell.DeclaringClosure == closure)
            .Distinct();

        foreach (var cell in cells)
        {
            if (!TryFindHomeBlock(
                cell,
                closure,
                dominators,
                loadBlocks,
                parents,
                order,
                appearances,
                out var home))
            {
                prepared.TopCells.Add(cell);
                continue;
            }

            if (!prepared.LocalCells.TryGetValue(home, out var localCells))
            {
                prepared.LocalCells[home] = localCells = [];
            }

            localCells.Add(cell);
        }
    }

    // Moves cells whose first encounter in their home block is a SetCellInstruction
    // from block-top bare `local cX` declarations to inline `local cX = expr` (or
    // `local function cX(...)` when storing an immediately preceding closure).
    private void PlanInlineCellDeclarations(PreparedClosure prepared, Closure closure, Dictionary<Variable, int> writes)
    {
        TryInlineInBlock(closure.AssociatedBlock, prepared.TopCells);

        foreach (var (home, localCells) in prepared.LocalCells)
        {
            TryInlineInBlock(home, localCells);
        }

        void TryInlineInBlock(BasicBlock home, List<Cell> cells)
        {
            if (cells.Count == 0)
            {
                return;
            }

            var instructions = home.Instructions;
            var toRemove = new List<Cell>();

            foreach (var cell in cells)
            {
                SetCellInstruction? firstSet = null;
                var firstSetIndex = -1;
                var blocked = false;

                for (int i = 0; i < instructions.Count; i++)
                {
                    var inst = instructions[i];
                    if (inst.IsDead)
                    {
                        continue;
                    }

                    if (inst is LoadCellInstruction lc && ReferenceEquals(lc.Cell, cell))
                    {
                        blocked = true;
                        break;
                    }

                    if (inst is LoadClosureInstruction loadClosure && loadClosure.Value.Upvalues.Contains(cell))
                    {
                        // A closure created immediately before `cell = fn` that becomes `local function cell(...)`
                        // keeps `cell` in scope for recursion.
                        if (PreferLocalFunctions
                            && i + 1 < instructions.Count
                            && instructions[i + 1] is SetCellInstruction directSet
                            && ReferenceEquals(directSet.Cell, cell)
                            && ReferenceEquals(directSet.Value, loadClosure.Destination)
                            && writes.GetValueOrDefault(loadClosure.Destination) == 1
                            && loadClosure.Destination.GetReadLocations().Count == 1)
                        {
                            firstSet = directSet;
                            firstSetIndex = i + 1;
                            break;
                        }

                        blocked = true;
                        break;
                    }

                    if (inst is SetCellInstruction sc && ReferenceEquals(sc.Cell, cell))
                    {
                        firstSet = sc;
                        firstSetIndex = i;
                        break;
                    }
                }

                if (blocked || firstSet is null || firstSetIndex < 0)
                {
                    continue;
                }

                if (PreferLocalFunctions
                    && firstSetIndex > 0
                    && instructions[firstSetIndex - 1] is LoadClosureInstruction prevClosure
                    && ReferenceEquals(prevClosure.Destination, firstSet.Value)
                    && writes.GetValueOrDefault(prevClosure.Destination) == 1
                    && prevClosure.Destination.GetReadLocations().Count == 1)
                {
                    prepared.InlineCellFunctions[prevClosure] = cell;
                    prepared.FoldedInstructions.Add(firstSet);
                    toRemove.Add(cell);
                    continue;
                }

                prepared.InlineCellInits.Add(firstSet);
                toRemove.Add(cell);
            }

            foreach (var cell in toRemove)
            {
                cells.Remove(cell);
            }
        }
    }
    // A captured local keeps its register until its declaring scope ends, so big
    // functions can pass Luau's 200-active-local cap even with few live cells. For
    // those, each cell is declared at its first use inside a `do ... end` covering
    // its live range, and the register is reused once the cell dies. A range never
    // crosses a structured node boundary, so emitted scopes nest properly.
    private static void PlanDoRanges(PreparedClosure prepared, Closure closure)
    {
        var positions = CollectPositions(prepared);

        foreach (var (instruction, position) in positions)
        {
            prepared.Positions[instruction] = position;
        }

        // A block the tree emits twice would fire the planned scopes on both passes.
        if (prepared.Blocks.Count != prepared.Blocks.Distinct().Count() || !NeedsScoping(prepared, closure))
        {
            return;
        }

        var blockAt = new Dictionary<long, BasicBlock>();
        var instructionAt = new Dictionary<long, Instruction>();
        var firstOf = new Dictionary<BasicBlock, long>();
        var lastOf = new Dictionary<BasicBlock, long>();

        foreach (var block in prepared.Blocks)
        {
            foreach (var instruction in block.Instructions)
            {
                if (positions.TryGetValue(instruction, out var position))
                {
                    blockAt[position] = block;
                    instructionAt[position] = instruction;
                    firstOf[block] = firstOf.TryGetValue(block, out var first)
                        ? Math.Min(first, position)
                        : position;
                    lastOf[block] = lastOf.TryGetValue(block, out var last)
                        ? Math.Max(last, position)
                        : position;
                }
            }
        }

        var spanOf = CollectBlockSpans(prepared.Tree);
        var loaderSites = CollectCaptureSites(closure, positions);

        // The live range of each cell, keyed by the position it starts at. Cells first
        // used at the same point share a declaration, so their ranges merge into the
        // longest of them: declared together, they also end together.
        var intervals = new Dictionary<long, long>();
        var cellsAt = new Dictionary<long, List<Cell>>();
        var homeOf = new Dictionary<Cell, BasicBlock>();

        foreach (var (home, cells) in prepared.LocalCells)
        {
            if (!firstOf.TryGetValue(home, out long homeStart))
            {
                continue;
            }

            foreach (var cell in cells)
            {
                long start = long.MaxValue;
                long end = homeStart;

                foreach (var reference in cell.GetReferences())
                {
                    if (!positions.TryGetValue(reference, out var position))
                    {
                        continue;
                    }

                    start = Math.Min(start, position);

                    // A folded instruction prints inside the instruction that reads it,
                    // which can be anywhere later in the same block.
                    long use = prepared.FoldedInstructions.Contains(reference)
                        && blockAt.TryGetValue(position, out var referenceBlock)
                        ? lastOf[referenceBlock]
                        : position;

                    end = Math.Max(end, use);
                }

                if (loaderSites.TryGetValue(cell, out var sites))
                {
                    start = Math.Min(start, sites.First);
                    end = Math.Max(end, sites.Last);
                }

                if (start == long.MaxValue)
                {
                    start = homeStart;
                }

                intervals[start] = intervals.TryGetValue(start, out long maxEnd)
                    ? Math.Max(maxEnd, end)
                    : end;
                homeOf[cell] = home;

                if (!cellsAt.TryGetValue(start, out var declared))
                {
                    cellsAt[start] = declared = [];
                }

                declared.Add(cell);
            }
        }

        if (prepared.Blocks.Count == 1 && TryBatchCaptures(prepared, closure, intervals, cellsAt))
        {
            return;
        }

        foreach (var (start, end) in Laminarize([.. intervals.Select(pair => (pair.Key, pair.Value))]))
        {
            if (!blockAt.TryGetValue(start, out var startBlock)
                || !blockAt.TryGetValue(end, out var endBlock)
                || !spanOf.TryGetValue(startBlock, out var startSpan)
                || !spanOf.TryGetValue(endBlock, out var endSpan)
                || !ReferenceEquals(startSpan.Sequence, endSpan.Sequence))
            {
                continue;
            }

            // A terminator's operands print in the structured header after the block,
            // and a header-absorbed instruction prints in the header of the next child,
            // so a range ending on one closes after that child instead.
            bool endsInHeader = instructionAt.TryGetValue(end, out var endInstruction)
                && (prepared.HeaderInstructions.Contains(endInstruction)
                    || ReferenceEquals(endInstruction, endBlock.Terminator)
                        && endInstruction is JumpIfInstruction or NumericForLoopInstruction or GenericForLoopInstruction);

            if (ReferenceEquals(startBlock, endBlock) && !endsInHeader)
            {
                // Ranges are visited outermost first. Cells closing together need
                // only the outer wrapper, even when their declarations differ.
                if (prepared.DoClosesAt.Add(end))
                {
                    prepared.DoOpensAt.Add(start);
                }
            }
            else
            {
                int closeIndex = endSpan.Index + (endsInHeader ? 1 : 0);

                if (closeIndex >= startSpan.Sequence.Children.Count)
                {
                    continue;
                }

                if (prepared.DoClosesAfterChild.Add((startSpan.Sequence, closeIndex)))
                {
                    prepared.DoOpensAt.Add(start);
                }
            }

            // The cells of this range move from the block start to the range start.
            foreach (var cell in cellsAt[start])
            {
                prepared.LocalCells[homeOf[cell]].Remove(cell);

                if (!prepared.DeclaresAt.TryGetValue(start, out var declared))
                {
                    prepared.DeclaresAt[start] = declared = [];
                }

                declared.Add(cell);
            }
        }
    }

    private static int CellBudget(PreparedClosure prepared, Closure closure)
    {
        int slots = prepared.Hoisted.Select(variable => prepared.Slots.GetValueOrDefault(variable, variable))
            .Union(prepared.SlotOwners).Count();

        return LuauWriter.MaxLocalsPerClosure - closure.ArgumentCount - prepared.TopCells.Count - slots;
    }

    // A call needs contiguous registers above the active locals for the callee,
    // arguments and (for a method) its receiver. Count the variadic tail's base too.
    private static bool NeedsTemporarySpace(BasicBlock block, int remainingLocals)
    {
        const int maxRegisters = 255;
        int remainingRegisters = remainingLocals + maxRegisters - LuauWriter.MaxLocalsPerClosure;

        foreach (var instruction in block.Instructions)
        {
            if (instruction is AppendListVariadicInstruction && remainingLocals < LuauWriter.VariadicAppendLocals)
            {
                return true;
            }

            int registers = instruction switch
            {
                CallInstruction call => 1 + call.Arguments.Count + (call.UsesVariadic ? 1 : 0),
                FastCallInstruction call => 1 + call.Arguments.Count + (call.UsesVariadic ? 1 : 0),
                NameCallInstruction call => 2 + call.Arguments.Count + (call.UsesVariadic ? 1 : 0),
                _ => 0,
            };

            if (registers > remainingRegisters)
            {
                return true;
            }
        }

        return false;
    }

    // Sibling arms and loops don't share a lifetime. Count only the declarations
    // active along one path, including the names introduced by loop headers.
    private static bool NeedsScoping(PreparedClosure prepared, Closure closure)
    {
        if (prepared.LocalCells.Count == 0)
        {
            return false;
        }

        int budget = CellBudget(prepared, closure);
        int active = 0;

        return Exceeds(prepared.Tree, ref active);

        bool Exceeds(StructuredNode node, ref int count)
        {
            int nested = count;

            switch (node)
            {
                case BasicBlockNode block:
                    count += prepared.LocalCells.GetValueOrDefault(block.Block)?.Count ?? 0;
                    return count > budget || NeedsTemporarySpace(block.Block, budget - count);

                case SequenceNode sequence:
                    foreach (var child in sequence.Children)
                    {
                        if (Exceeds(child, ref count))
                        {
                            return true;
                        }
                    }

                    break;

                case IfNode branch:
                    int other = count;

                    return Exceeds(branch.Then, ref nested)
                        || branch.Else is not null && Exceeds(branch.Else, ref other);

                case FlaggedLoopNode flagged:
                    count++;
                    nested = count;
                    return Exceeds(flagged.Loop, ref nested) || Exceeds(flagged.Exit, ref nested);

                case LoopNode loop:
                    return Exceeds(loop.Body, ref nested);

                case NumericForNode numeric:
                    nested++;
                    return nested > budget || Exceeds(numeric.Body, ref nested);

                case GenericForNode generic:
                    nested += generic.LoopVariables.Count;
                    return nested > budget || Exceeds(generic.Body, ref nested);
            }

            return count > budget;
        }
    }

    // In a straight-line block, cut only where no capture crosses the cut.
    // Leave the final batch in the surrounding scope. If overlapping captures
    // don't fit in one batch, fall back to the nested lifetime planner.
    private static bool TryBatchCaptures(
        PreparedClosure prepared,
        Closure closure,
        Dictionary<long, long> intervals,
        Dictionary<long, List<Cell>> cellsAt)
    {
        // Extending lifetimes across arbitrary expressions can starve a wide
        // call of registers or leave no locals for a variadic append loop.
        // Batch only simple capture setup; keep precise scopes everywhere else.
        if (prepared.Blocks[0].Instructions.Any(instruction => instruction is not (
            LoadClosureInstruction or SetCellInstruction or SetTableInstruction or NewTableInstruction
            or GetGlobalInstruction or LoadNumberInstruction or LoadIntegerInstruction or LoadStringInstruction
            or LoadBooleanInstruction or LoadNilInstruction or SetLocalInstruction or LoadArgumentInstruction
            or CallInstruction { Arguments.Count: 0, Destinations.Count: 1, UsesVariadic: false, SetsVariadic: false }
            or ReturnInstruction { Arguments.Count: <= 1, UsesVariadic: false })))
        {
            return false;
        }

        int budget = CellBudget(prepared, closure);
        var batches = new List<(long Start, long End)>();
        long start = intervals.Keys.Min();
        long end = -1;
        int count = 0;
        int group = 0;
        long groupStart = 0;

        foreach (var (position, last) in intervals.OrderBy(pair => pair.Key))
        {
            if (position > end)
            {
                groupStart = position;
                group = 0;
            }

            group += cellsAt[position].Count;

            if (group > budget)
            {
                return false;
            }

            count += cellsAt[position].Count;

            if (count > budget)
            {
                batches.Add((start, groupStart - 1));
                start = groupStart;
                count = group;
            }

            end = Math.Max(end, last);
        }

        foreach (var (open, close) in batches)
        {
            prepared.DoOpensAt.Add(open);
            prepared.DoClosesAt.Add(close);
        }

        prepared.LocalCells.Clear();

        foreach (var (position, cells) in cellsAt)
        {
            prepared.DeclaresAt[position] = cells;
        }

        return true;
    }

    // An indirect capture or a write-only capture needs the cell in scope at
    // the site that creates the immediately nested function, too.
    private static Dictionary<Cell, (long First, long Last)> CollectCaptureSites(
        Closure closure, Dictionary<Instruction, long> positions)
    {
        var sites = new Dictionary<Cell, (long First, long Last)>();

        foreach (var (instruction, position) in positions)
        {
            if (instruction is not LoadClosureInstruction load)
            {
                continue;
            }

            foreach (var cell in load.Value.GetAllCells().Where(cell => cell.DeclaringClosure == closure))
            {
                var (first, last) = sites.GetValueOrDefault(cell, (position, position));
                sites[cell] = (Math.Min(first, position), Math.Max(last, position));
            }
        }

        return sites;
    }

    // Maps each block of the tree to the sequence child it is emitted as, so a live
    // range can wrap whole children of one sequence.
    private static Dictionary<BasicBlock, (SequenceNode Sequence, int Index)> CollectBlockSpans(StructuredNode node)
    {
        var spans = new Dictionary<BasicBlock, (SequenceNode, int)>();
        Collect(node, spans);
        return spans;

        static void Collect(StructuredNode node, Dictionary<BasicBlock, (SequenceNode, int)> spans)
        {
            switch (node)
            {
                case SequenceNode sequence:
                    for (int i = 0; i < sequence.Children.Count; i++)
                    {
                        if (sequence.Children[i] is BasicBlockNode blockNode)
                        {
                            spans[blockNode.Block] = (sequence, i);
                        }
                        else
                        {
                            Collect(sequence.Children[i], spans);
                        }
                    }

                    break;

                case IfNode ifNode:
                    Collect(ifNode.Then, spans);

                    if (ifNode.Else is not null)
                    {
                        Collect(ifNode.Else, spans);
                    }

                    break;

                case LoopNode loop:
                    Collect(loop.Body, spans);
                    break;

                case FlaggedLoopNode flagged:
                    Collect(flagged.Loop, spans);
                    Collect(flagged.Exit, spans);
                    break;

                case NumericForNode numericFor:
                    Collect(numericFor.Body, spans);
                    break;

                case GenericForNode genericFor:
                    Collect(genericFor.Body, spans);
                    break;
            }
        }
    }

    // Turns cell live ranges into a laminar family of ranges to wrap in `do ... end`.
    // The outermost range of a group is extended over every range that starts inside
    // it, and the ranges inside become nested scopes, so every emitted scope properly
    // nests and closes.
    private static List<(long Start, long End)> Laminarize(List<(long Start, long End)> intervals)
    {
        var sorted = intervals
            .OrderBy(interval => interval.Start)
            .ThenByDescending(interval => interval.End)
            .ToList();
        var result = new List<(long Start, long End)>();

        Build(sorted, 0, sorted.Count, result);

        return result;

        static void Build(
            List<(long Start, long End)> intervals,
            int from,
            int to,
            List<(long Start, long End)> result)
        {
            int i = from;

            while (i < to)
            {
                long start = intervals[i].Start;
                long end = intervals[i].End;
                int j = i + 1;

                while (j < to && intervals[j].Start <= end)
                {
                    if (intervals[j].End > end)
                    {
                        end = intervals[j].End;
                    }

                    j++;
                }

                result.Add((start, end));
                Build(intervals, i + 1, j, result);
                i = j;
            }
        }
    }




    private static bool TryFindHomeBlock(
        Cell cell,
        Closure closure,
        DominatorAnalysis dominators,
        Dictionary<Closure, HashSet<BasicBlock>> loadBlocks,
        Dictionary<Closure, Closure> parents,
        Dictionary<BasicBlock, int> order,
        Dictionary<BasicBlock, int> appearances,
        out BasicBlock home)
    {
        home = null!;

        BasicBlock? candidate = null;
        int candidateIndex = int.MaxValue;

        foreach (var reference in cell.GetReferences())
        {
            if (reference.Parent.AssociatedClosure != closure || reference is not SetCellInstruction)
            {
                continue;
            }

            if (!order.TryGetValue(reference.Parent, out int index) || index >= candidateIndex)
            {
                continue;
            }

            candidate = reference.Parent;
            candidateIndex = index;
        }

        if (candidate is null || appearances.GetValueOrDefault(candidate) != 1)
        {
            return false;
        }

        home = candidate;

        foreach (var reference in cell.GetReferences())
        {
            var referenceClosure = reference.Parent.AssociatedClosure;

            if (referenceClosure == closure)
            {
                if (!dominators.Dominates(home, reference.Parent))
                {
                    return false;
                }

                continue;
            }

            var child = referenceClosure;

            while (parents.TryGetValue(child, out var parent) && parent != closure)
            {
                child = parent;
            }

            if (!parents.TryGetValue(child, out var directParent) || directParent != closure)
            {
                return false;
            }

            if (!loadBlocks.TryGetValue(child, out var blocks))
            {
                return false;
            }

            foreach (var block in blocks)
            {
                if (!dominators.Dominates(home, block))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static Dictionary<Closure, HashSet<BasicBlock>> CollectNestedClosureLoads(Closure closure)
    {
        var result = new Dictionary<Closure, HashSet<BasicBlock>>();

        foreach (var block in closure.Blocks)
        {
            foreach (var instruction in block.Instructions)
            {
                if (instruction is not LoadClosureInstruction loadClosure)
                {
                    continue;
                }

                if (!result.TryGetValue(loadClosure.Value, out var blocks))
                {
                    result[loadClosure.Value] = blocks = [];
                }

                blocks.Add(block);
            }
        }

        return result;
    }

    private static Dictionary<Closure, Closure> CollectNestedClosureParents(Closure closure)
    {
        var parents = new Dictionary<Closure, Closure>();
        var queue = new Queue<Closure>();
        queue.Enqueue(closure);

        while (queue.TryDequeue(out var current))
        {
            foreach (var nested in current.NestedClosures)
            {
                if (parents.TryAdd(nested, current))
                {
                    queue.Enqueue(nested);
                }
            }
        }

        return parents;
    }

    // Folds values the emitter can re-materialize into the instruction that
    // consumes them, which removes the one-assignment `local` SSA leaves behind.
    // A fold drops the producer from the output, so where it may be printed again
    // depends on the kind of value it is.
    private void PlanExpressions(
        PreparedClosure prepared,
        Closure closure,
        Dictionary<Variable, int> writes)
    {
        var order = new Dictionary<BasicBlock, int>();
        var positions = new Dictionary<Instruction, int>();

        for (int i = 0; i < prepared.Blocks.Count; i++)
        {
            order.TryAdd(prepared.Blocks[i], i);
        }

        foreach (var block in prepared.Blocks.Distinct())
        {
            var instructions = block.Instructions;

            for (int i = 0; i < instructions.Count; i++)
            {
                positions.TryAdd(instructions[i], i);
            }
        }

        var positionIndependent = CollectPositionIndependent(closure, writes);
        var tables = new List<(BasicBlock Block, int Index, NewTableInstruction Table)>();

        foreach (var block in prepared.Blocks.Distinct())
        {
            var instructions = block.Instructions;

            for (int i = 0; i < instructions.Count; i++)
            {
                if (instructions[i] is NewTableInstruction newTable)
                {
                    // Planned once the entries know how they are rendered.
                    tables.Add((block, i, newTable));
                }
            }
        }

        // Folding one value can leave the next one with a shorter path to its read:
        // `local a = t[1]` blocks `local b = a[2]` until `a` is gone, so the plan
        // repeats until a round folds nothing.
        while (PlanFoldedValues(prepared, positionIndependent, order, positions, writes))
        {
        }

        foreach (var (block, index, newTable) in tables)
        {
            PlanTableLiteral(prepared, newTable, block, index, order, positions, writes);
        }
    }

    private bool PlanFoldedValues(
        PreparedClosure prepared,
        HashSet<Variable> positionIndependent,
        Dictionary<BasicBlock, int> order,
        Dictionary<Instruction, int> positions,
        Dictionary<Variable, int> writes)
    {
        var changed = false;

        foreach (var block in prepared.Blocks.Distinct())
        {
            var instructions = block.Instructions;

            for (int i = 0; i < instructions.Count; i++)
            {
                var producer = instructions[i];

                // Calls fold too, but only with one result: a multi-result call
                // cannot become a single expression.
                var destinations = GetDestinations(producer).ToList();

                if (destinations.Count != 1)
                {
                    continue;
                }

                // A call reading or overflowing the variadic values moves `...`
                // around, so it stays a statement unless InlineVariadicCalls pairs it.
                if (producer is ICallInstruction callProducer)
                {
                    if (callProducer.SetsVariadic)
                    {
                        continue;
                    }

                    if (callProducer.UsesVariadic)
                    {
                        if (!InlineVariadicCalls)
                        {
                            continue;
                        }

                        var targetVar = destinations[0];
                        var targetReads = targetVar.GetReadLocations();
                        if (writes.GetValueOrDefault(targetVar) != 1
                            || targetReads.Count != 1
                            || prepared.InlineExpressions.ContainsKey(targetVar)
                            || prepared.Aliases.ContainsKey(targetVar))
                        {
                            continue;
                        }

                        if (!TryFindPrecedingVariadicProducer(prepared, block, i, out var variadicProducer))
                        {
                            continue;
                        }

                        var combinedCall = BuildLuauCall(producer, BuildLuauCall(variadicProducer));
                        var combinedExpr = FoldedCall(combinedCall);
                        var combinedWatched = CollectWatchedVariables(prepared, combinedExpr.GetOperands());

                        if (!IsReadAllowed(
                            prepared,
                            targetReads[0],
                            targetVar,
                            combinedExpr.IsPrefix,
                            InlineKind.Local,
                            block,
                            i,
                            combinedWatched,
                            order,
                            positions,
                            strict: true))
                        {
                            continue;
                        }

                        prepared.InlineExpressions[targetVar] = combinedExpr;
                        prepared.FoldKinds[targetVar] = InlineKind.Local;
                        prepared.FoldedInstructions.Add(variadicProducer);
                        prepared.FoldedInstructions.Add(producer);
                        changed = true;
                        continue;
                    }
                }

                var variable = destinations[0];
                var reads = variable.GetReadLocations();

                // A producer an earlier round folded is not printed any more, so
                // there is nothing left to plan for it.
                if (writes.GetValueOrDefault(variable) != 1
                    || reads.Count == 0
                    || prepared.InlineExpressions.ContainsKey(variable)
                    || prepared.Aliases.ContainsKey(variable))
                {
                    continue;
                }

                if (producer is SetLocalInstruction copy)
                {
                    changed |= PlanAlias(prepared, copy, block, i, writes, positionIndependent, order, positions);
                    continue;
                }

                if (!TryGetProducerTemplate(
                    producer,
                    positionIndependent,
                    out var expression,
                    out var kind))
                {
                    continue;
                }

                // A parameter is already a local. The single-write check above keeps
                // reassigned values out, and each read still has to be in this closure.
                if (kind != InlineKind.Constant && producer is not LoadArgumentInstruction && reads.Count != 1)
                {
                    continue;
                }

                var watched = CollectWatchedVariables(prepared, expression.GetOperands());
                var isCallFold = producer is ICallInstruction;
                Instruction? allowedVariadicProducer = null;

                if (InlineVariadicCalls
                    && producer is GetGlobalInstruction
                    && reads.Count == 1
                    && reads[0] is CallInstruction { UsesVariadic: true } callRead
                    && callRead.Parent == block
                    && callRead.Callee == variable
                    && !callRead.Arguments.Contains(variable)
                    && positions.TryGetValue(callRead, out int callReadIndex)
                    && TryFindPrecedingVariadicProducer(prepared, block, callReadIndex, out var pairedProducer))
                {
                    allowedVariadicProducer = pairedProducer;
                }

                if (!reads.All(read => IsReadAllowed(
                    prepared,
                    read,
                    variable,
                    expression.IsPrefix,
                    kind,
                    block,
                    i,
                    watched,
                    order,
                    positions,
                    strict: isCallFold,
                    ignoredInstruction: allowedVariadicProducer)))
                {
                    continue;
                }

                prepared.InlineExpressions[variable] = expression;
                prepared.FoldKinds[variable] = kind;
                prepared.FoldedInstructions.Add(producer);
                changed = true;
            }
        }

        return changed;
    }

    // `local a = b` is the copy SSA destruction inserts for a phi (and the copy
    // of a loop-carried value). Printing `a` as `b` removes the copy, as long as
    // `b` still holds the value it had when the copy ran.
    private static bool PlanAlias(
        PreparedClosure prepared,
        SetLocalInstruction copy,
        BasicBlock block,
        int index,
        Dictionary<Variable, int> writes,
        HashSet<Variable> positionIndependent,
        Dictionary<BasicBlock, int> order,
        Dictionary<Instruction, int> positions)
    {
        var source = copy.Source;
        var destination = copy.Destination;

        if (!source.IsFinalized)
        {
            return false;
        }

        // A source with several definitions is rewritten along the way, so the
        // copy may only be folded into a later instruction of the same block.
        var kind = positionIndependent.Contains(source) && writes.GetValueOrDefault(source) == 1
            ? InlineKind.Stable
            : InlineKind.Local;

        bool isPrefix = IsPrefixValue(prepared, source);
        var reads = destination.GetReadLocations();
        var watched = CollectWatchedVariables(prepared, [source]);

        if (!reads.All(read => IsReadAllowed(
            prepared,
            read,
            destination,
            isPrefix,
            kind,
            block,
            index,
            watched,
            order,
            positions)))
        {
            return false;
        }

        prepared.Aliases[destination] = source;
        prepared.FoldedInstructions.Add(copy);
        return true;
    }

    // Every variable the printed text of a fold reads, including the operands of
    // the folds nested in it: rewriting any of them changes the text.
    private static HashSet<Variable> CollectWatchedVariables(
        PreparedClosure prepared,
        IEnumerable<Variable> variables)
    {
        var watched = new HashSet<Variable>();
        var queue = new Queue<Variable>(variables);

        while (queue.TryDequeue(out var variable))
        {
            if (!watched.Add(variable))
            {
                continue;
            }

            if (prepared.InlineExpressions.TryGetValue(variable, out var expression))
            {
                foreach (var operand in expression.GetOperands())
                {
                    queue.Enqueue(operand);
                }

                continue;
            }

            if (prepared.Aliases.TryGetValue(variable, out var source))
            {
                queue.Enqueue(source);
            }
        }

        return watched;
    }

    private static bool IsPrefixValue(PreparedClosure prepared, Variable variable)
    {
        for (int i = 0; i < 1024 && prepared.Aliases.TryGetValue(variable, out var source); i++)
        {
            variable = source;
        }

        return !prepared.InlineExpressions.TryGetValue(variable, out var expression)
            || expression.IsPrefix;
    }

    // A call is a prefix expression at atom precedence: `f(x)(y)` and `f(x).y` are valid.
    private static LuauExpression FoldedCall(LuauCall call)
    {
        return new([new LuauFoldedCall(call)], LuauWriter.AtomPrecedence, IsPrefix: true);
    }

    // A bare minus binds less tightly than exponentiation, even for -0.
    private static LuauExpression NumericLiteral(string text)
    {
        return text[0] == '-'
            ? new([new LuauText(text)], LuauWriter.UnaryPrecedence, IsPrefix: false)
            : LuauExpression.Atom(text);
    }

    private bool TryGetProducerTemplate(
        Instruction instruction,
        HashSet<Variable> positionIndependent,
        out LuauExpression expression,
        out InlineKind kind)
    {
        switch (instruction)
        {
            case LoadNilInstruction:
                (expression, kind) = (LuauExpression.Atom("nil"), InlineKind.Constant);
                return true;

            case LoadBooleanInstruction x:
                (expression, kind) = (LuauExpression.Atom(IWriter.Bool(x.Value)), InlineKind.Constant);
                return true;

            case LoadNumberInstruction x:
                (expression, kind) = (NumericLiteral(CleanNegativeLiterals ? LuauWriter.FormatCleanDouble(x.Value) : _w.FormatNumber(x.Value)), InlineKind.Constant);
                return true;

            case LoadIntegerInstruction x:
                (expression, kind) = (NumericLiteral(CleanNegativeLiterals ? LuauWriter.FormatCleanInteger(x.Value) : _w.FormatInteger(x.Value)), InlineKind.Constant);
                return true;

            case LoadStringInstruction x:
                (expression, kind) = (LuauExpression.Atom(IWriter.Quote(x.Value)), InlineKind.Constant);
                return true;

            case LoadArgumentInstruction x:
                (expression, kind) = (LuauExpression.Parameter(x.Index), InlineKind.Stable);
                return true;

            case GetGlobalInstruction x:
                (expression, kind) = (LuauExpression.Reference(x.Global), InlineKind.Local);
                return true;

            case LoadCellInstruction x:
                (expression, kind) = (LuauExpression.Cell(x.Cell), InlineKind.Local);
                return true;

            case GetTableInstruction x:
                // A key that is already the text of a field prints with the dot form
                // and leaves the key out of the folded text entirely.
                var table = new LuauValue(x.Table, MinimumPrecedence: 0, RequirePrefix: true);

                expression = GetFieldName(x.Key) is { } field
                    ? new LuauExpression(
                        [table, new LuauText($".{field}")],
                        LuauWriter.AtomPrecedence,
                        IsPrefix: true)
                    : new LuauExpression(
                        [
                            table,
                            new LuauText("["),
                            new LuauValue(x.Key, MinimumPrecedence: 0, RequirePrefix: false),
                            new LuauText("]"),
                        ],
                        LuauWriter.AtomPrecedence,
                        IsPrefix: true);
                kind = InlineKind.Local;
                return true;

            case BinaryInstruction x:
                var (precedence, leftPrecedence, rightPrecedence) = LuauWriter.BinaryPrecedence(x.Operator);

                expression = new LuauExpression(
                    [
                        new LuauValue(x.Left, leftPrecedence, RequirePrefix: false),
                        Minify
                            ? new LuauText(LuauWriter.GetOperatorText(x.Operator))
                            : new LuauText($" {LuauWriter.GetOperatorText(x.Operator)} "),
                        new LuauValue(x.Right, rightPrecedence, RequirePrefix: false),
                    ],
                    precedence,
                    IsPrefix: false);
                kind = positionIndependent.Contains(x.Left) && positionIndependent.Contains(x.Right)
                    ? InlineKind.Stable
                    : InlineKind.Local;
                return true;

            case UnaryInstruction x:
                expression = new LuauExpression(
                    [
                        new LuauText(LuauWriter.GetOperatorText(x.Operator)),
                        new LuauValue(x.Operand, LuauWriter.UnaryPrecedence, RequirePrefix: false),
                    ],
                    LuauWriter.UnaryPrecedence,
                    IsPrefix: false);
                kind = positionIndependent.Contains(x.Operand) ? InlineKind.Stable : InlineKind.Local;
                return true;

            case CallInstruction x:
                expression = FoldedCall(new LuauCall(BuiltIn: null, Method: null, x.Callee, [.. x.Arguments]));
                kind = InlineKind.Local;
                return true;

            case FastCallInstruction x:
                expression = FoldedCall(
                    new LuauCall(LuauBuiltInNames.Get(x.BuiltIn), Method: null, Callee: null, [.. x.Arguments]));
                kind = InlineKind.Local;
                return true;

            case NameCallInstruction x:
                expression = FoldedCall(new LuauCall(BuiltIn: null, x.Method, x.Userdata, [.. x.Arguments]));
                kind = InlineKind.Local;
                return true;

            default:
                (expression, kind) = (null!, InlineKind.Constant);
                return false;
        }
    }

    // Folds the stores that immediately follow a table constructor back into it,
    // so `local t = {}` + `t[1] = 1` prints as `{ 1 }` again.
    private static void PlanTableLiteral(
        PreparedClosure prepared,
        NewTableInstruction newTable,
        BasicBlock block,
        int index,
        Dictionary<BasicBlock, int> order,
        Dictionary<Instruction, int> positions,
        Dictionary<Variable, int> writes)
    {
        var table = newTable.Destination;
        var instructions = block.Instructions;
        int literalOrder = order.GetValueOrDefault(block);
        var entries = new List<LuauTableEntry>();
        var folded = new List<Instruction>();

        for (int i = index + 1; i < instructions.Count; i++)
        {
            var instruction = instructions[i];

            if (instruction is not SetTableInstruction and not AppendListInstruction)
            {
                // The producers of the entry operands sit between the constructor
                // and the store that consumes them.
                if (IsEntryOperandProducer(prepared, instruction, table, writes))
                {
                    continue;
                }

                break;
            }

            if (instruction is AppendListInstruction append)
            {
                if (append.Table != table
                    || append.Sources.Contains(table)
                    || !append.Sources.All(source =>
                        IsRenderedAtConstructor(prepared, source, literalOrder, index, order, positions)))
                {
                    break;
                }

                foreach (var source in append.Sources)
                {
                    entries.Add(new LuauTableEntry(Key: null, source));
                }

                folded.Add(append);
                continue;
            }

            var setTable = (SetTableInstruction)instruction;

            if (setTable.Table != table
                || setTable.Value == table
                || !TryGetConstantKey(setTable.Key, writes, out var number)
                || !IsRenderedAtConstructor(prepared, setTable.Key, literalOrder, index, order, positions)
                || !IsRenderedAtConstructor(prepared, setTable.Value, literalOrder, index, order, positions))
            {
                break;
            }

            // A store at the next array index keeps the positional `{ 1, 2, 3 }` form.
            // Every entry before it has to be positional too: a keyed entry leaves a
            // hole in the array part.
            entries.Add(number is { } position && position == entries.Count + 1
                    && entries.TrueForAll(entry => entry.Key is null)
                ? new LuauTableEntry(Key: null, setTable.Value)
                : new LuauTableEntry(setTable.Key, setTable.Value, GetFieldName(setTable.Key)));

            folded.Add(setTable);
        }

        if (folded.Count == 0)
        {
            return;
        }

        prepared.TableLiterals[newTable] = entries;

        foreach (var instruction in folded)
        {
            prepared.FoldedInstructions.Add(instruction);
        }

        PlanTableLiteralExpression(prepared, newTable, block, index, entries, order, positions, writes);
    }

    // A constructor whose table is read once is printed at that read instead of in a
    // local of its own: `return { 1, 2 }` rather than `local t = { 1, 2 }` + `return t`.
    private static void PlanTableLiteralExpression(
        PreparedClosure prepared,
        NewTableInstruction newTable,
        BasicBlock block,
        int index,
        IReadOnlyList<LuauTableEntry> entries,
        Dictionary<BasicBlock, int> order,
        Dictionary<Instruction, int> positions,
        Dictionary<Variable, int> writes)
    {
        var table = newTable.Destination;

        // The stores folded into the constructor read the table to write to it; only
        // the reads that see its value matter.
        var reads = table.GetReadLocations()
            .Where(location => !IsEntryStore(location, table))
            .ToList();

        if (writes.GetValueOrDefault(table) != 1
            || reads.Count != 1
            || table.GetReadLocations().Any(location =>
                IsEntryStore(location, table) && !prepared.FoldedInstructions.Contains(location)))
        {
            return;
        }

        var read = reads[0];

        // A constructor makes a new table every time it runs, so it may only be
        // printed where it ran: any other block could run more often than the
        // constructor, and the table would be rebuilt there. A loop header is the
        // exception -- it evaluates its operands once per entry, and the `for` is
        // the only reader, so a fresh table is indistinguishable.
        if (read.Parent != block && !IsLoopEntryRead(read))
        {
            return;
        }

        int readOrder = order.GetValueOrDefault(read.Parent);
        int readIndex = positions.GetValueOrDefault(read);

        if (!IsInlineableConsumer(read, table, isPrefix: false)
            || !IsReadAllowed(
                prepared,
                read,
                table,
                isPrefix: false,
                InlineKind.Stable,
                block,
                index,
                [],
                order,
                positions)
            || !entries.All(
                entry => IsEntryValueStableAtRead(prepared, entry, readOrder, readIndex, order, positions, writes)))
        {
            return;
        }

        prepared.InlineExpressions[table] = LuauExpression.Literal(entries);
        prepared.FoldKinds[table] = InlineKind.Stable;
        prepared.TableLiterals.Remove(newTable);
        prepared.FoldedInstructions.Add(newTable);
    }

    private static bool IsLoopEntryRead(Instruction read)
    {
        return read is GenericForLoopInstruction or NumericForLoopInstruction;
    }

    // A string key that Luau prints as a plain field name: `{ a = 1 }` rather than
    // `{ ["a"] = 1 }`. Keywords and anything that is not an identifier stay bracketed.
    // The name a key reads as when it is a string literal fit for a field.
    private static string? GetFieldName(Variable key)
    {
        return LuauFieldNames.Of(key);
    }

    private static bool IsEntryStore(Instruction instruction, Variable table)
    {
        return instruction switch
        {
            SetTableInstruction setTable => setTable.Table == table,
            AppendListInstruction append => append.Table == table,
            _ => false,
        };
    }

    // The entries are printed where the constructor moved to, so their values have to
    // be the same there as they were at the constructor.
    private static bool IsEntryValueStableAtRead(
        PreparedClosure prepared,
        LuauTableEntry entry,
        int readOrder,
        int readIndex,
        Dictionary<BasicBlock, int> order,
        Dictionary<Instruction, int> positions,
        Dictionary<Variable, int> writes)
    {
        var operands = entry.Key is { } key
            ? new List<Variable> { key, entry.Value }
            : [entry.Value];

        return operands.All(operand =>
            IsStableAtRead(prepared, operand, readOrder, readIndex, order, positions, writes));
    }

    private static bool IsStableAtRead(
        PreparedClosure prepared,
        Variable variable,
        int readOrder,
        int readIndex,
        Dictionary<BasicBlock, int> order,
        Dictionary<Instruction, int> positions,
        Dictionary<Variable, int> writes)
    {
        for (int i = 0; i < 1024 && prepared.Aliases.TryGetValue(variable, out var alias); i++)
        {
            variable = alias;
        }

        return prepared.InlineExpressions.TryGetValue(variable, out var expression)
            ? prepared.FoldKinds.GetValueOrDefault(variable) != InlineKind.Local
                && expression.GetOperands().All(operand =>
                    IsStableAtRead(prepared, operand, readOrder, readIndex, order, positions, writes))
            : writes.GetValueOrDefault(variable) == 1
            && IsRenderedAtConstructor(prepared, variable, readOrder, readIndex, order, positions);
    }

    // The key and value producers of a constructor sit between the constructor and
    // the store that reads them, so they do not end the run of folds.
    private static bool IsEntryOperandProducer(
        PreparedClosure prepared,
        Instruction instruction,
        Variable table,
        Dictionary<Variable, int> writes)
    {
        if (!IsPureProducer(instruction))
        {
            return false;
        }

        foreach (var destination in GetDestinations(instruction))
        {
            // The value is printed where it is read, so the store already has it.
            if (prepared.InlineExpressions.ContainsKey(destination) || prepared.Aliases.ContainsKey(destination))
            {
                continue;
            }

            if (writes.GetValueOrDefault(destination) != 1)
            {
                return false;
            }

            foreach (var read in destination.GetReadLocations())
            {
                bool storesIntoTable = read switch
                {
                    SetTableInstruction setTable => setTable.Table == table,
                    AppendListInstruction append => append.Table == table,
                    _ => false,
                };

                if (!storesIntoTable)
                {
                    return false;
                }
            }
        }

        return true;
    }

    // An instruction whose result has no effect but to produce its value.
    private static bool IsPureProducer(Instruction instruction)
    {
        return instruction switch
        {
            LoadNilInstruction or LoadBooleanInstruction or LoadNumberInstruction
                or LoadIntegerInstruction or LoadStringInstruction or LoadArgumentInstruction
                or BinaryInstruction or UnaryInstruction or GetGlobalInstruction
                or LoadCellInstruction or GetTableInstruction or NewTableInstruction => true,
            _ => false,
        };
    }

    // Whether the text of a value can be printed at the constructor: a fold that
    // does not depend on where it stands, or a local that is already declared there.
    private static bool IsRenderedAtConstructor(
        PreparedClosure prepared,
        Variable variable,
        int literalOrder,
        int literalIndex,
        Dictionary<BasicBlock, int> order,
        Dictionary<Instruction, int> positions)
    {
        for (int i = 0; i < 1024 && prepared.Aliases.TryGetValue(variable, out var alias); i++)
        {
            variable = alias;
        }

        if (prepared.InlineExpressions.TryGetValue(variable, out var expression))
        {
            return prepared.FoldKinds.GetValueOrDefault(variable) != InlineKind.Local && expression
                .GetOperands()
                .All(
                    operand => IsRenderedAtConstructor(prepared, operand, literalOrder, literalIndex, order, positions));
        }

        if (!variable.IsFinalized)
        {
            return false;
        }

        var write = variable.GetWriteLocation();

        return positions.TryGetValue(write, out int writeIndex)
            && order.TryGetValue(write.Parent, out int writeOrder) && (writeOrder < literalOrder
                || (writeOrder == literalOrder && writeIndex < literalIndex));
    }

    private static bool TryGetConstantKey(Variable key, Dictionary<Variable, int> writes, out double? number)
    {
        number = null;

        if (!key.IsFinalized || writes.GetValueOrDefault(key) != 1)
        {
            return false;
        }

        switch (key.GetWriteLocation())
        {
            case LoadNilInstruction:
            case LoadBooleanInstruction:
            case LoadStringInstruction:
                return true;

            case LoadNumberInstruction loadNumber:
                number = loadNumber.Value;
                return true;

            case LoadIntegerInstruction loadInteger:
                number = loadInteger.Value;
                return true;

            default:
                return false;
        }
    }

    // A value is position independent when it is a literal or a pure operation on
    // position independent operands: printing it later yields the same value.
    private static HashSet<Variable> CollectPositionIndependent(
        Closure closure,
        Dictionary<Variable, int> writes)
    {
        var independent = new HashSet<Variable>();

        foreach (var block in closure.Blocks)
        {
            foreach (var instruction in block.Instructions)
            {
                if (instruction is not IAssignationInstruction assignation
                    || writes.GetValueOrDefault(assignation.Destination) != 1)
                {
                    continue;
                }

                bool isIndependent = instruction switch
                {
                    LoadNilInstruction or LoadBooleanInstruction or LoadNumberInstruction
                        or LoadIntegerInstruction or LoadStringInstruction or LoadArgumentInstruction => true,
                    BinaryInstruction binary =>
                        independent.Contains(binary.Left) && independent.Contains(binary.Right),
                    UnaryInstruction unary => independent.Contains(unary.Operand),
                    _ => false,
                };

                if (isIndependent)
                {
                    independent.Add(assignation.Destination);
                }
            }
        }

        return independent;
    }

    private static LuauCall BuildLuauCall(Instruction instruction, LuauCall? variadicArgument = null) =>
        instruction switch
        {
            CallInstruction x => new LuauCall(BuiltIn: null, Method: null, x.Callee, [.. x.Arguments], variadicArgument),
            FastCallInstruction x => new LuauCall(LuauBuiltInNames.Get(x.BuiltIn), Method: null, Callee: null, [.. x.Arguments], variadicArgument),
            NameCallInstruction x => new LuauCall(BuiltIn: null, x.Method, x.Userdata, [.. x.Arguments], variadicArgument),
            _ => throw new NotSupportedException($"Unhandled call '{instruction.GetType().Name}'."),
        };

    private static bool TryFindPrecedingVariadicProducer(
        PreparedClosure prepared,
        BasicBlock block,
        int consumerIndex,
        out Instruction variadicProducer)
    {
        var instructions = block.Instructions;
        for (int j = consumerIndex - 1; j >= 0; j--)
        {
            var prev = instructions[j];
            if (prev.IsDead || prepared.FoldedInstructions.Contains(prev))
            {
                continue;
            }

            if (prev is ICallInstruction prevCall)
            {
                if (prevCall.SetsVariadic && !GetDestinations(prev).Any())
                {
                    variadicProducer = prev;
                    return true;
                }

                break;
            }

            if (prev is not (LoadNilInstruction or LoadBooleanInstruction or LoadNumberInstruction
                or LoadIntegerInstruction or LoadStringInstruction or LoadArgumentInstruction
                or LoadClosureInstruction or SetLocalInstruction or PhiInstruction))
            {
                break;
            }
        }

        variadicProducer = null!;
        return false;
    }

    private static bool IsReadAllowed(
        PreparedClosure prepared,
        Instruction read,
        Variable variable,
        bool isPrefix,
        InlineKind kind,
        BasicBlock producerBlock,
        int producerIndex,
        IReadOnlyCollection<Variable> watched,
        Dictionary<BasicBlock, int> order,
        Dictionary<Instruction, int> positions,
        bool strict = false,
        Instruction? ignoredInstruction = null)
    {
        if (read.Parent.AssociatedClosure != producerBlock.AssociatedClosure)
        {
            return false;
        }

        if (!IsInlineableConsumer(read, variable, isPrefix))
        {
            return false;
        }

        // A constant is the same value wherever it is printed.
        if (kind == InlineKind.Constant)
        {
            return true;
        }

        if (!order.TryGetValue(read.Parent, out int readOrder)
            || !order.TryGetValue(producerBlock, out int producerOrder)
            || readOrder < producerOrder)
        {
            return false;
        }

        if (read.Parent != producerBlock)
        {
            return kind != InlineKind.Local;
        }

        if (!positions.TryGetValue(read, out int readIndex) || readIndex <= producerIndex)
        {
            return false;
        }

        // A value that only holds where it stands may not cross anything that could
        // rewrite it.
        return kind != InlineKind.Local
            || !HasInterference(prepared, producerBlock, producerIndex, readIndex, watched, positions, strict, ignoredInstruction);
    }

    // A store into a table this block just built runs no code of its own: a fresh
    // table has no metatable, so the store cannot reach anything but the table.
    private static bool IsPrivateStore(
        SetTableInstruction store,
        BasicBlock block,
        Dictionary<Instruction, int> positions)
    {
        if (!store.Table.IsFinalized
            || store.Table.GetWriteLocation() is not NewTableInstruction constructor
            || constructor.Parent != block
            || !positions.TryGetValue(constructor, out int index)
            || !positions.TryGetValue(store, out int storeIndex)
            || index >= storeIndex)
        {
            return false;
        }

        // Only a call can hand the table a metatable, which is what would make the
        // store run code.
        for (int i = index + 1; i < storeIndex; i++)
        {
            if (block.Instructions[i] is ICallInstruction)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsPrivateAppend(
        AppendListInstruction append,
        BasicBlock block,
        Dictionary<Instruction, int> positions)
    {
        if (!append.Table.IsFinalized
            || append.Table.GetWriteLocation() is not NewTableInstruction constructor
            || constructor.Parent != block
            || !positions.TryGetValue(constructor, out int index)
            || !positions.TryGetValue(append, out int appendIndex)
            || index >= appendIndex)
        {
            return false;
        }

        for (int i = index + 1; i < appendIndex; i++)
        {
            if (block.Instructions[i] is ICallInstruction)
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasInterference(
        PreparedClosure prepared,
        BasicBlock block,
        int from,
        int to,
        IReadOnlyCollection<Variable> watched,
        Dictionary<Instruction, int> positions,
        bool strict = false,
        Instruction? ignoredInstruction = null)
    {
        var instructions = block.Instructions;

        for (int i = from + 1; i < to; i++)
        {
            var instruction = instructions[i];

            if (prepared.FoldedInstructions.Contains(instruction) || ReferenceEquals(instruction, ignoredInstruction))
            {
                continue;
            }

            // A folded call runs code, so it may only move past instructions that
            // neither read nor write state the call could observe or change.
            if (strict && instruction is not (LoadNilInstruction or LoadBooleanInstruction
                or LoadNumberInstruction or LoadIntegerInstruction or LoadStringInstruction
                or LoadArgumentInstruction or LoadClosureInstruction or BinaryInstruction
                or UnaryInstruction or SetLocalInstruction or PhiInstruction))
            {
                return true;
            }

            if (instruction is SetTableInstruction store && IsPrivateStore(store, block, positions))
            {
                continue;
            }

            if (instruction is AppendListInstruction append && IsPrivateAppend(append, block, positions))
            {
                continue;
            }

            if (instruction is ICallInstruction or SetTableInstruction or SetCellInstruction
                or SetGlobalInstruction or GetTableInstruction)
            {
                return true;
            }

            foreach (var destination in GetDestinations(instruction))
            {
                if (watched.Contains(destination))
                {
                    return true;
                }
            }
        }

        return false;
    }

    // The folded text is an expression, so it can only replace a read in an
    // expression position: a call callee, method receiver or subscript base has to
    // stay a primary expression.
    private static bool IsInlineableConsumer(Instruction read, Variable variable, bool isPrefix)
    {
        return read switch
        {
            CallInstruction call => call.Arguments.Contains(variable)
                || (isPrefix && call.Callee == variable),
            FastCallInstruction fastCall => fastCall.Arguments.Contains(variable),
            NameCallInstruction nameCall => nameCall.Arguments.Contains(variable)
                || (isPrefix && nameCall.Userdata == variable),
            SetTableInstruction setTable => setTable.Key == variable
                || setTable.Value == variable
                || (isPrefix && setTable.Table == variable),
            GetTableInstruction getTable => getTable.Key == variable
                || (isPrefix && getTable.Table == variable),
            SetCellInstruction setCell => setCell.Value == variable,
            SetGlobalInstruction setGlobal => setGlobal.Source == variable,
            SetLocalInstruction setLocal => setLocal.Source == variable,
            ReturnInstruction @return => @return.Arguments.Contains(variable),
            BinaryInstruction binary => binary.Left == variable || binary.Right == variable,
            UnaryInstruction unary => unary.Operand == variable,
            JumpIfInstruction jumpIf => jumpIf.Condition == variable,

            // Loop headers print their operands as expressions, and a `for` never
            // assigns them. The counter is excluded: the loop rewrites it.
            GenericForLoopInstruction genericFor => genericFor.Iterator == variable
                || genericFor.State == variable
                || genericFor.Control == variable,
            NumericForLoopInstruction numericFor => numericFor.Limit == variable || numericFor.Step == variable,
            _ => false,
        };
    }

    // Absorbs the preheader of a loop into its header: the copy that sets up a
    // numeric for counter becomes its initial value, and the call that produces
    // the iterator, state and control of a generic for becomes its expression.
    private static void PlanLoopHeaders(
        PreparedClosure prepared,
        StructuredNode node,
        Dictionary<Variable, int> writes)
    {
        switch (node)
        {
            case SequenceNode sequence:
                // Instructions the writer prints right before a loop, in order. A
                // loop header can absorb its setup from any preceding block.
                var pending = new List<Instruction>();

                for (int i = 0; i < sequence.Children.Count; i++)
                {
                    var child = sequence.Children[i];

                    if (child is BasicBlockNode blockNode)
                    {
                        pending.AddRange(blockNode.Block.Instructions
                            .Where(instruction => !ReferenceEquals(instruction, blockNode.Block.Terminator)));
                        continue;
                    }

                    switch (child)
                    {
                        case NumericForNode numericFor:
                            PlanNumericForInitial(prepared, pending, numericFor);
                            break;

                        case GenericForNode genericFor:
                            PlanGenericForCall(prepared, pending, genericFor);
                            break;

                        // A guarded loop is still a loop: its header can absorb the
                        // setup its exit chain sits behind.
                        case FlaggedLoopNode { Loop: NumericForNode flaggedFor }:
                            PlanNumericForInitial(prepared, pending, flaggedFor);
                            break;

                        case FlaggedLoopNode { Loop: GenericForNode flaggedGenericFor }:
                            PlanGenericForCall(prepared, pending, flaggedGenericFor);
                            break;
                    }

                    pending.Clear();
                    PlanLoopHeaders(prepared, child, writes);
                }

                break;

            case IfNode ifNode:
                PlanLoopHeaders(prepared, ifNode.Then, writes);

                if (ifNode.Else is not null)
                {
                    PlanLoopHeaders(prepared, ifNode.Else, writes);
                }

                break;

            case LoopNode loop:
                PlanLoopHeaders(prepared, loop.Body, writes);
                break;

            case FlaggedLoopNode flagged:
                PlanLoopHeaders(prepared, flagged.Loop, writes);
                PlanLoopHeaders(prepared, flagged.Exit, writes);
                break;

            case NumericForNode numericFor:
                PlanLoopHeaders(prepared, numericFor.Body, writes);
                break;

            case GenericForNode genericFor:
                PlanLoopHeaders(prepared, genericFor.Body, writes);
                break;
        }
    }

    private static void PlanNumericForInitial(
        PreparedClosure prepared,
        List<Instruction> emitted,
        NumericForNode numericFor)
    {
        var counter = numericFor.Counter;

        // The header declares the counter, so it must not be read outside the loop.
        if (!IsLoopLocal(counter, numericFor))
        {
            return;
        }

        for (int i = emitted.Count - 1; i >= 0; i--)
        {
            if (emitted[i] is not SetLocalInstruction copy || copy.Destination != counter)
            {
                continue;
            }

            if (!IsReadableAtHeader(copy.Source, emitted, i))
            {
                return;
            }

            // Only a counter the header can start from is one the header declares: otherwise the
            // copies of the incoming value stay where SSA destruction left them, and a declaration
            // written at the first of them would not cover the others.
            prepared.LoopVariables.Add(counter);
            prepared.NumericForInitials[numericFor] = copy.Source;
            prepared.FoldedInstructions.Add(copy);
            prepared.HeaderInstructions.Add(copy);

            PlanDeadCounterWrites(prepared, numericFor);
            return;
        }
    }

    // With the counter declared by the header, a write to it in the body only
    // matters for the reads of the counter that follow it: the loop advances the
    // counter itself, which makes the increment `continue` needs dead.
    private static void PlanDeadCounterWrites(PreparedClosure prepared, NumericForNode numericFor)
    {
        var counter = numericFor.Counter;
        var order = new Dictionary<BasicBlock, int>();

        foreach (var block in prepared.Blocks)
        {
            order.TryAdd(block, order.Count);
        }

        var positions = new Dictionary<Instruction, int>();

        foreach (var block in prepared.Blocks.Distinct())
        {
            var instructions = block.Instructions;

            for (int i = 0; i < instructions.Count; i++)
            {
                positions.TryAdd(instructions[i], i);
            }
        }

        (int Block, int Index) Position(Instruction instruction)
        {
            return (order.GetValueOrDefault(instruction.Parent), positions.GetValueOrDefault(instruction, -1));
        }

        var latestRead = (-1, -1);

        foreach (var read in counter.GetReadLocations())
        {
            if (Position(read).CompareTo(latestRead) > 0)
            {
                latestRead = Position(read);
            }
        }

        foreach (var block in CollectBlocks(numericFor.Body).Distinct())
        {
            foreach (var instruction in block.Instructions.ToList())
            {
                if (instruction is not SetLocalInstruction copy
                    || copy.Destination != counter
                    || Position(copy).CompareTo(latestRead) < 0)
                {
                    continue;
                }

                prepared.FoldedInstructions.Add(copy);

                // The value the copy advanced the counter with is dead as well.
                var source = copy.Source;

                if (!source.IsFinalized
                    || prepared.InlineExpressions.ContainsKey(source)
                    || prepared.Aliases.ContainsKey(source)
                    || source.GetReadLocations().Count != 1)
                {
                    continue;
                }

                var producer = source.GetWriteLocation();

                if (IsPureProducer(producer))
                {
                    prepared.FoldedInstructions.Add(producer);
                }
            }
        }
    }

    private static void PlanGenericForCall(
        PreparedClosure prepared,
        List<Instruction> emitted,
        GenericForNode genericFor)
    {
        // A variable the code reads after the loop cannot be declared by the header: the
        // header's variable would shadow it, and the loop is the only thing assigning it.
        var genericForBody = CollectBlocks(genericFor.Body);

        foreach (var variable in genericFor.LoopVariables)
        {
            if (IsLoopLocal(variable, genericForBody))
            {
                prepared.LoopVariables.Add(variable);
            }
        }

        var operations = new[] { genericFor.Iterator, genericFor.State, genericFor.Control };

        for (int i = 0; i < emitted.Count; i++)
        {
            var instruction = emitted[i];

            if (instruction is not ICallInstruction call
                || instruction is not IMultiAssignationInstruction assignation
                || call.UsesVariadic
                || call.SetsVariadic
                || !assignation.Destinations.SequenceEqual(operations)
                || operations.Any(operation => operation.GetReadLocations().Count != 1)
                || !CanMovePastCall(emitted, i))
            {
                continue;
            }

            var arguments = call.Arguments.ToList();

            prepared.GenericForCalls[genericFor] = instruction switch
            {
                FastCallInstruction fastCall => new LuauCall(
                    LuauBuiltInNames.Get(fastCall.BuiltIn), Method: null, Callee: null, arguments),
                NameCallInstruction nameCall => new LuauCall(
                    BuiltIn: null, nameCall.Method, nameCall.Userdata, arguments),
                CallInstruction plainCall => new LuauCall(
                    BuiltIn: null, Method: null, plainCall.Callee, arguments),
                _ => throw new NotSupportedException($"Unhandled call '{instruction.GetType().Name}'."),
            };

            prepared.FoldedInstructions.Add(instruction);
            prepared.HeaderInstructions.Add(instruction);
            return;
        }
    }

    private static bool IsLoopLocal(Variable variable, NumericForNode numericFor)
    {
        return IsLoopLocal(variable, CollectBlocks(numericFor.Body));
    }

    private static bool IsLoopLocal(Variable variable, IReadOnlyCollection<BasicBlock> bodyBlocks)
    {

        foreach (var read in variable.GetReadLocations())
        {
            if (read is NumericForLoopInstruction)
            {
                continue;
            }

            if (!bodyBlocks.Contains(read.Parent))
            {
                return false;
            }
        }

        return true;
    }

    // The value has to survive being read at the loop header instead of in the
    // preheader: nothing that can rewrite or observe it may run in between.
    private static bool IsReadableAtHeader(Variable source, List<Instruction> emitted, int index)
    {
        if (!source.IsFinalized)
        {
            return false;
        }

        for (int i = index + 1; i < emitted.Count; i++)
        {
            var instruction = emitted[i];

            if (instruction is ICallInstruction or SetTableInstruction or SetCellInstruction
                or SetGlobalInstruction or GetTableInstruction)
            {
                return false;
            }

            if (GetDestinations(instruction).Contains(source))
            {
                return false;
            }
        }

        return true;
    }

    private static bool CanMovePastCall(List<Instruction> emitted, int index)
    {
        for (int i = index + 1; i < emitted.Count; i++)
        {
            if (emitted[i] is ICallInstruction or SetTableInstruction or SetGlobalInstruction
                or GetTableInstruction)
            {
                return false;
            }
        }

        return true;
    }

    // One `local` per value a closure produces runs a big function out of the 200
    // locals Luau allows. Two values that are never alive at the same time can
    // share one `local` instead, which is what a slot is: the closure declares
    // every slot at its top and each write assigns the slot it owns.
    private const int UnpackedLocalBudget = 180;

    private static bool ExceedsUnpackedLocalBudget(Closure closure, PreparedClosure prepared)
    {
        var distinct = new HashSet<Variable>(prepared.Hoisted);
        foreach (var block in prepared.Blocks)
        {
            foreach (var instruction in block.Instructions)
            {
                if (prepared.FoldedInstructions.Contains(instruction) || prepared.HeaderInstructions.Contains(instruction))
                {
                    continue;
                }

                if (instruction is IAssignationInstruction assign)
                {
                    distinct.Add(assign.Destination);
                }
                else if (instruction is IMultiAssignationInstruction multi)
                {
                    foreach (var dest in multi.Destinations)
                    {
                        distinct.Add(dest);
                    }
                }
            }
        }

        return closure.ArgumentCount + prepared.TopCells.Count + distinct.Count > UnpackedLocalBudget;
    }

    private static void PlanSlots(PreparedClosure prepared, Closure closure)
    {
        var positions = CollectPositions(prepared);
        var printed = CollectPrintedVariables(
            prepared,
            closure,
            positions,
            out var reads,
            out var captured);

        reads = FilterReads(reads, printed);
        captured.IntersectWith(printed);

        var headerReads = CollectHeaderReads(prepared, reads);

        var liveIn = CollectLiveIn(
            prepared,
            printed,
            reads,
            captured,
            headerReads);
        var graph = CollectInterference(
            prepared,
            printed,
            reads,
            liveIn,
            headerReads);

        var slots = new Dictionary<Variable, int>();
        var taken = new HashSet<int>();

        // Colouring the values that share a name with the most others first keeps
        // the number of slots close to the number of values alive at once.
        foreach (var variable in printed.OrderByDescending(variable => graph[variable].Count))
        {
            taken.Clear();

            foreach (var neighbour in graph[variable])
            {
                if (slots.TryGetValue(neighbour, out int neighbourSlot))
                {
                    taken.Add(neighbourSlot);
                }
            }

            int slot = 0;

            while (taken.Contains(slot))
            {
                slot++;
            }

            slots[variable] = slot;
        }

        // A value the plan folded away for good is never printed, so the slot it was
        // coloured with has no `local` to own: the first value that is printed does.
        var used = new HashSet<Variable>(captured);

        foreach (var names in reads.Values)
        {
            used.UnionWith(names);
        }

        var owners = new Dictionary<int, Variable>();

        foreach (var (variable, slot) in slots)
        {
            if (used.Contains(variable) && !owners.ContainsKey(slot))
            {
                owners[slot] = variable;
            }
        }

        prepared.SlotOwners = [.. owners.OrderBy(entry => entry.Key).Select(entry => entry.Value)];

        foreach (var (variable, slot) in slots)
        {
            if (used.Contains(variable)
                && owners.TryGetValue(slot, out var owner)
                && !ReferenceEquals(owner, variable))
            {
                prepared.Slots[variable] = owner;
            }
        }
    }

    private static Dictionary<Instruction, long> CollectPositions(PreparedClosure prepared)
    {
        var positions = new Dictionary<Instruction, long>();
        long next = 0;

        foreach (var block in prepared.Blocks.Distinct())
        {
            foreach (var instruction in block.Instructions)
            {
                if (positions.TryAdd(instruction, next))
                {
                    next++;
                }
            }
        }

        return positions;
    }

    private static Dictionary<Instruction, HashSet<Variable>> FilterReads(
        Dictionary<Instruction, HashSet<Variable>> reads,
        HashSet<Variable> printed)
    {
        foreach (var names in reads.Values)
        {
            names.IntersectWith(printed);
        }

        return reads;
    }

    // What the instructions a `for` header absorbed read, per block. A header
    // prints them at the top of the block that follows, i.e. after the writes its
    // own block ends with, so those values stay alive until the block is left.
    private static Dictionary<BasicBlock, HashSet<Variable>> CollectHeaderReads(
        PreparedClosure prepared,
        Dictionary<Instruction, HashSet<Variable>> reads)
    {
        var headerReads = new Dictionary<BasicBlock, HashSet<Variable>>();

        foreach (var instruction in prepared.HeaderInstructions)
        {
            if (!reads.TryGetValue(instruction, out var names))
            {
                continue;
            }

            if (!headerReads.TryGetValue(instruction.Parent, out var blockNames))
            {
                headerReads[instruction.Parent] = blockNames = [];
            }

            blockNames.UnionWith(names);
        }

        return headerReads;
    }

    // The values the closure stores in a local of its own. A folded value is
    // printed as the expression its reads were replaced with and a copy is printed
    // as the value it duplicates, so neither needs storage: the values their text
    // names do.
    private static HashSet<Variable> CollectPrintedVariables(
        PreparedClosure prepared,
        Closure closure,
        Dictionary<Instruction, long> positions,
        out Dictionary<Instruction, HashSet<Variable>> reads,
        out HashSet<Variable> captured)
    {
        var candidates = new HashSet<Variable>();

        foreach (var block in prepared.Blocks.Distinct())
        {
            foreach (var instruction in block.Instructions)
            {
                foreach (var destination in GetDestinations(instruction))
                {
                    candidates.Add(destination);
                }
            }
        }

        foreach (var expression in prepared.InlineExpressions.Values)
        {
            candidates.UnionWith(expression.GetOperands());
        }

        candidates.UnionWith(prepared.Aliases.Values);

        // A `for` header declares its variables, so they cannot be declared at the
        // top of the closure: they keep a name of their own.
        var printed = candidates
            .Where(candidate => !prepared.InlineExpressions.ContainsKey(candidate)
                && !prepared.Aliases.ContainsKey(candidate)
                && !prepared.LoopVariables.Contains(candidate))
            .ToHashSet();

        reads = [];
        captured = [];

        foreach (var variable in candidates)
        {
            var names = GetPrintedNames(prepared, variable);

            foreach (var read in variable.GetReadLocations())
            {
                // A read inside a nested closure runs later, and a read the plan
                // folded away is printed in its place: either way the name has to
                // stay alive wherever the text that prints it runs.
                if (read.Parent.AssociatedClosure != closure || !positions.ContainsKey(read))
                {
                    captured.UnionWith(names);
                    continue;
                }

                if (!reads.TryGetValue(read, out var readNames))
                {
                    reads[read] = readNames = [];
                }

                readNames.UnionWith(names);
            }
        }

        return printed;
    }

    // The names printed where a value is read: its own, the value a copy
    // duplicates, or the operands of the expression it was folded into. A value
    // the plan folded into a loop header prints no name at all.
    private static HashSet<Variable> GetPrintedNames(PreparedClosure prepared, Variable variable)
    {
        var names = new HashSet<Variable>();
        var stack = new Stack<Variable>([variable]);

        while (stack.TryPop(out var current))
        {
            if (prepared.Aliases.TryGetValue(current, out var source))
            {
                stack.Push(source);
                continue;
            }

            if (prepared.InlineExpressions.TryGetValue(current, out var expression))
            {
                foreach (var operand in expression.GetOperands())
                {
                    stack.Push(operand);
                }

                continue;
            }

            // A header absorbs the values of a `for` it prints itself, so neither
            // they nor the values they were built from are named anywhere.
            if (current.IsFinalized && prepared.FoldedInstructions.Contains(current.GetWriteLocation()))
            {
                continue;
            }

            names.Add(current);
        }

        return names;
    }

    // What is alive where: a value is live at a block when a path from there reads
    // it before writing it again, and a value a nested closure reads stays live
    // wherever the body holding it runs.
    private static Dictionary<BasicBlock, HashSet<Variable>> CollectLiveIn(
        PreparedClosure prepared,
        HashSet<Variable> printed,
        Dictionary<Instruction, HashSet<Variable>> reads,
        HashSet<Variable> captured,
        Dictionary<BasicBlock, HashSet<Variable>> headerReads)
    {
        var blocks = prepared.Blocks.Distinct().ToList();
        var liveIn = blocks.ToDictionary(block => block, _ => new HashSet<Variable>());
        var liveOut = blocks.ToDictionary(block => block, _ => new HashSet<Variable>());
        var uses = blocks.ToDictionary(block => block, _ => new HashSet<Variable>());
        var definitions = blocks.ToDictionary(block => block, _ => new HashSet<Variable>());

        foreach (var block in blocks)
        {
            var defined = new HashSet<Variable>();

            foreach (var instruction in block.Instructions)
            {
                if (reads.TryGetValue(instruction, out var names))
                {
                    foreach (var name in names)
                    {
                        if (!defined.Contains(name))
                        {
                            uses[block].Add(name);
                        }
                    }
                }

                foreach (var destination in GetDestinations(instruction))
                {
                    if (printed.Contains(destination))
                    {
                        defined.Add(destination);
                    }
                }
            }

            definitions[block] = defined;
        }

        for (bool changed = true; changed;)
        {
            changed = false;

            foreach (var block in blocks)
            {
                var live = liveOut[block];
                live.Clear();

                foreach (var successor in block.Successors)
                {
                    if (liveIn.TryGetValue(successor, out var successorLive))
                    {
                        live.UnionWith(successorLive);
                    }
                }

                // Only what the block defines is killed: a value it reads before
                // defining it is still live where the block starts.
                var next = new HashSet<Variable>(live);
                next.ExceptWith(definitions[block]);
                next.UnionWith(uses[block]);
                next.UnionWith(captured);

                var current = liveIn[block];

                if (next.SetEquals(current))
                {
                    continue;
                }

                current.Clear();
                current.UnionWith(next);
                changed = true;
            }
        }

        // What a header prints late is still alive when its block is left: the
        // header reads it at the top of the following block.
        foreach (var (block, names) in headerReads)
        {
            liveIn[block].UnionWith(names);

            foreach (var successor in block.Successors)
            {
                if (liveIn.TryGetValue(successor, out var successorLive))
                {
                    successorLive.UnionWith(names);
                }
            }
        }

        return liveIn;
    }

    private static Dictionary<Variable, HashSet<Variable>> CollectInterference(
        PreparedClosure prepared,
        HashSet<Variable> printed,
        Dictionary<Instruction, HashSet<Variable>> reads,
        Dictionary<BasicBlock, HashSet<Variable>> liveIn,
        Dictionary<BasicBlock, HashSet<Variable>> headerReads)
    {
        var graph = printed.ToDictionary(variable => variable, _ => new HashSet<Variable>());

        void Interfere(Variable left, Variable right)
        {
            if (ReferenceEquals(left, right))
            {
                return;
            }

            graph[left].Add(right);
            graph[right].Add(left);
        }

        foreach (var block in prepared.Blocks.Distinct())
        {
            // Walking backwards from the end of the block, where the values its
            // successors read are still alive.
            var live = new HashSet<Variable>();

            // A header prints its instruction in the next block, so what that
            // instruction reads is alive for the whole of this one.
            var extended = headerReads.GetValueOrDefault(block, []);

            foreach (var successor in block.Successors)
            {
                if (liveIn.TryGetValue(successor, out var successorLive))
                {
                    live.UnionWith(successorLive);
                }
            }

            live.UnionWith(extended);

            for (int i = block.Instructions.Count - 1; i >= 0; i--)
            {
                var instruction = block.Instructions[i];
                var destinations = GetDestinations(instruction).Where(printed.Contains).ToList();

                // The value a write is about to store is alive at the same time as
                // everything live past the instruction, and as its siblings.
                foreach (var destination in destinations)
                {
                    foreach (var other in live)
                    {
                        Interfere(destination, other);
                    }

                    foreach (var sibling in destinations)
                    {
                        Interfere(destination, sibling);
                    }
                }

                foreach (var destination in destinations)
                {
                    if (!extended.Contains(destination))
                    {
                        live.Remove(destination);
                    }
                }

                if (reads.TryGetValue(instruction, out var names))
                {
                    live.UnionWith(names);
                }
            }
        }

        return graph;
    }

    // Variables that can be declared where they are produced stay local to that
    // block; the rest is declared at the top of the closure so every block that
    // reaches them sees the same local.
    private static List<Variable> CollectHoistedVariables(Closure closure, PreparedClosure prepared)
    {
        var order = new Dictionary<BasicBlock, int>();
        var appearances = new Dictionary<BasicBlock, int>();

        foreach (var block in prepared.Blocks)
        {
            order.TryAdd(block, order.Count);
            appearances[block] = appearances.GetValueOrDefault(block) + 1;
        }

        var scopes = CollectScopePaths(prepared.Tree);
        var writes = new Dictionary<Variable, List<(BasicBlock Block, int Index)>>();

        foreach (var block in closure.Blocks)
        {
            var instructions = block.Instructions;

            for (int i = 0; i < instructions.Count; i++)
            {
                foreach (var destination in GetDestinations(instructions[i]))
                {
                    if (!writes.TryGetValue(destination, out var locations))
                    {
                        writes[destination] = locations = [];
                    }

                    locations.Add((block, i));
                }
            }
        }

        var candidates = new List<(Variable Variable, int Order, int Index)>();

        foreach (var (variable, locations) in writes)
        {
            if (prepared.InlineExpressions.ContainsKey(variable)
                || prepared.Aliases.ContainsKey(variable)
                || prepared.LoopVariables.Contains(variable))
            {
                continue;
            }

            var first = locations
                .OrderBy(location => order.GetValueOrDefault(location.Block))
                .ThenBy(location => location.Index)
                .First();

            if (!MustBeHoisted(variable, first, closure, order, appearances, scopes))
            {
                continue;
            }

            candidates.Add((variable, order.GetValueOrDefault(first.Block), first.Index));
        }

        return [.. candidates
            .OrderBy(candidate => candidate.Order)
            .ThenBy(candidate => candidate.Index)
            .Select(candidate => candidate.Variable)];
    }

    // A variable can be declared where it is first written when that declaration
    // is in scope for every read and runs before it. Everything else (a value
    // merged from several branches, a block the structurer copied, a read from a
    // sibling scope or from a nested closure) is declared at the closure top.
    private static bool MustBeHoisted(
        Variable variable,
        (BasicBlock Block, int Index) first,
        Closure closure,
        Dictionary<BasicBlock, int> order,
        Dictionary<BasicBlock, int> appearances,
        Dictionary<BasicBlock, List<int>> scopes)
    {
        var (writeBlock, writeIndex) = first;

        // The block is emitted more than once, so the declaration is not shared.
        if (appearances.GetValueOrDefault(writeBlock) > 1)
        {
            return true;
        }

        int writeOrder = order.GetValueOrDefault(writeBlock);
        var writeScope = scopes.GetValueOrDefault(writeBlock);

        if (writeScope is null)
        {
            return true;
        }

        foreach (var read in variable.GetReadLocations())
        {
            if (read.Parent.AssociatedClosure != closure)
            {
                return true;
            }

            // The declaration has to be in scope where the value is read.
            var readScope = scopes.GetValueOrDefault(read.Parent);

            if (readScope is null || !IsScopePrefix(writeScope, readScope))
            {
                return true;
            }

            if (read.Parent != writeBlock)
            {
                if (order.GetValueOrDefault(read.Parent) < writeOrder)
                {
                    return true;
                }

                continue;
            }

            int readIndex = writeBlock.Instructions.IndexOf(read);

            if (readIndex < 0 || readIndex < writeIndex)
            {
                return true;
            }
        }

        return false;
    }

    // Which scopes (if arms, loop bodies) a block is nested in, from the closure
    // body down. A declaration is visible where its path is a prefix of the path
    // of the block reading it.
    private static Dictionary<BasicBlock, List<int>> CollectScopePaths(StructuredNode tree)
    {
        var paths = new Dictionary<BasicBlock, List<int>>();
        int nextId = 0;

        Walk(tree, []);

        return paths;

        void Walk(StructuredNode node, List<int> path)
        {
            switch (node)
            {
                case SequenceNode sequence:
                    foreach (var child in sequence.Children)
                    {
                        Walk(child, path);
                    }

                    break;

                case BasicBlockNode block:
                    paths.TryAdd(block.Block, path);
                    break;

                case IfNode ifNode:
                    Walk(ifNode.Then, [.. path, nextId++]);

                    if (ifNode.Else is not null)
                    {
                        Walk(ifNode.Else, [.. path, nextId++]);
                    }

                    break;

                case LoopNode loop:
                    Walk(loop.Body, [.. path, nextId++]);
                    break;

                case FlaggedLoopNode flagged:
                    Walk(flagged.Loop, [.. path, nextId++]);
                    Walk(flagged.Exit, path);
                    break;

                case NumericForNode numericFor:
                    Walk(numericFor.Body, [.. path, nextId++]);
                    break;

                case GenericForNode genericFor:
                    Walk(genericFor.Body, [.. path, nextId++]);
                    break;
            }
        }
    }

    private static bool IsScopePrefix(List<int> scope, List<int> nested)
    {
        if (scope.Count > nested.Count)
        {
            return false;
        }

        for (int i = 0; i < scope.Count; i++)
        {
            if (scope[i] != nested[i])
            {
                return false;
            }
        }

        return true;
    }

    private static Dictionary<Variable, int> CollectWriteCounts(Closure closure)
    {
        var counts = new Dictionary<Variable, int>();

        foreach (var instruction in closure.GetAllInstructions())
        {
            foreach (var destination in GetDestinations(instruction))
            {
                counts[destination] = counts.GetValueOrDefault(destination) + 1;
            }
        }

        return counts;
    }

    private static IEnumerable<Variable> GetDestinations(Instruction instruction)
    {
        switch (instruction)
        {
            case IAssignationInstruction assignation:
                yield return assignation.Destination;
                break;

            case IMultiAssignationInstruction multiAssignation:
                foreach (var destination in multiAssignation.Destinations)
                {
                    yield return destination;
                }

                break;

            case LoadVariadicInstruction variadic:
                foreach (var destination in variadic.Destinations)
                {
                    yield return destination;
                }

                break;

            case GenericForLoopInstruction genericFor:
                foreach (var loopVariable in genericFor.LoopVariables)
                {
                    yield return loopVariable;
                }

                break;
        }
    }

    private static IEnumerable<string> CollectGlobalNames(Closure root)
    {
        var seen = new HashSet<Closure>();
        var stack = new Stack<Closure>([root]);

        while (stack.TryPop(out var closure))
        {
            if (!seen.Add(closure))
            {
                continue;
            }

            foreach (var instruction in closure.GetAllInstructions())
            {
                switch (instruction)
                {
                    case GetGlobalInstruction getGlobal:
                        yield return getGlobal.Global;
                        break;

                    case SetGlobalInstruction setGlobal:
                        yield return setGlobal.Global;
                        break;

                    case LoadClosureInstruction loadClosure:
                        stack.Push(loadClosure.Value);
                        break;
                }
            }
        }
    }
}