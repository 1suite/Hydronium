using Hydronium.Core.Instructions;

namespace Hydronium.Core.Analysis;

/// <summary>
/// Forward sparse range analysis over live SSA definitions and executable CFG edges.
/// Facts hold on normal completion, not as evidence that an operation cannot throw.
/// </summary>
/// <remarks>
/// Starting at the empty set, executable edges and possible truth values only accumulate.
/// After two changes to a phi, a moving endpoint widens to infinity (or first to a
/// fixed numeric-for exit bound). Each endpoint can therefore change only finitely often;
/// the remaining flags form a finite lattice. Every cycle in valid SSA passes through
/// a phi. A FIFO queue and stable instruction/use order make widening reproducible.
/// </remarks>
public sealed class NumericRangeAnalysis
{
    private readonly Dictionary<Variable, NumericRange> _ranges = [];

    internal NumericRangeAnalysis(AnalysisContext context, Closure closure)
    {
        var solver = new Solver(context.GetDefUse(closure), context.GetTypes(closure), context.TrustBuiltins, _ranges);
        solver.Run(closure.AssociatedBlock);
    }

    /// <summary>
    /// Gets the range at the definition. Non-numbers (including suffixed integers),
    /// unbound operands and unsupported operations return <see cref="NumericRange.Unknown"/>.
    /// A loop header includes its final failed test; the body binding sees the guard.
    /// </summary>
    public NumericRange Get(Variable value)
    {
        return _ranges.GetValueOrDefault(value, NumericRange.Unknown);
    }

    // Keep all mutable worklist state local to construction. Readers only see the
    // completed dictionary and immutable values; no later query consults live IR.
    private sealed class Solver(
        DefUseAnalysis facts,
        TypeAnalysis types,
        bool trustBuiltins,
        Dictionary<Variable, NumericRange> ranges)
    {
        private readonly Queue<Instruction> _queue = [];
        private readonly HashSet<Instruction> _pending = [];
        private readonly HashSet<BasicBlock> _reachable = [];
        private readonly HashSet<(BasicBlock From, BasicBlock To)> _edges = [];
        private readonly Dictionary<Variable, bool?> _truth = [];
        private readonly Dictionary<Variable, int> _changes = [];
        private readonly Dictionary<PhiInstruction, double> _thresholds = [];
        private readonly Dictionary<(BasicBlock Block, Variable Counter), NumericForLoopInstruction> _guards = [];

        internal void Run(BasicBlock entry)
        {
            foreach (var instruction in facts.Instructions)
            {
                foreach (var result in facts.Definitions(instruction))
                {
                    ranges.Add(result, NumericRange.Unreachable);
                }

                if (instruction is NumericForLoopInstruction loop && loop.Body != loop.Exit && loop.Body != entry
                    && loop.Body.Predecessors.Count == 1 && loop.Body.Predecessors.Contains(loop.Parent))
                {
                    _guards[(loop.Body, loop.Counter)] = loop;

                    // The frontend emits a separate latch for the increment. A chain of
                    // sole predecessors proves that the same body guard holds there too.
                    foreach (var use in facts.Uses(loop.Counter))
                    {
                        if (use.Instruction is BinaryInstruction { Operator: Operator.Plus } increment
                            && increment.Right == loop.Step && OnlyVia(increment.Parent, loop.Body, entry))
                        {
                            _guards[(increment.Parent, loop.Counter)] = loop;
                        }
                    }
                }
            }

            _reachable.Add(entry);

            foreach (var instruction in entry.LiveInstructions)
            {
                Schedule(instruction);
            }

            while (_queue.TryDequeue(out var instruction))
            {
                _pending.Remove(instruction);
                Visit(instruction);
            }
        }

        private static bool OnlyVia(BasicBlock block, BasicBlock body, BasicBlock entry)
        {
            HashSet<BasicBlock> seen = [];

            while (block != body)
            {
                if (block == entry || block.Predecessors.Count != 1 || !seen.Add(block))
                {
                    return false;
                }

                block = block.Predecessors.Single();
            }

            return true;
        }

        private void Schedule(Instruction instruction)
        {
            if (_reachable.Contains(instruction.Parent) && _pending.Add(instruction))
            {
                _queue.Enqueue(instruction);
            }
        }

        private void Connect(BasicBlock from, BasicBlock to)
        {
            if (!_edges.Add((from, to)))
            {
                return;
            }

            var first = _reachable.Add(to);

            foreach (var instruction in to.LiveInstructions)
            {
                if (first || instruction is PhiInstruction)
                {
                    Schedule(instruction);
                }
            }
        }

        private NumericRange Read(Variable value)
        {
            return ranges.GetValueOrDefault(value, NumericRange.Unknown);
        }

        private NumericRange At(Variable value, BasicBlock block)
        {
            var range = Read(value);

            if (!_guards.TryGetValue((block, value), out var loop) || !NumericLoop(loop))
            {
                return range;
            }

            var limit = Read(loop.Limit);
            var step = Read(loop.Step);

            return step.Lower > 0
                ? range.Restrict(double.NegativeInfinity, limit.Upper)
                : step.Upper < 0 ? range.Restrict(limit.Lower, double.PositiveInfinity) : range;
        }

        private bool NumericLoop(NumericForLoopInstruction loop)
        {
            return types.Get(loop.Counter) == RuntimeTypes.Number
                && types.Get(loop.Step) == RuntimeTypes.Number
                && types.Get(loop.Limit) == RuntimeTypes.Number
                && Read(loop.Step).IsFinite
                && Read(loop.Limit).IsFinite;
        }

        private void Visit(Instruction instruction)
        {
            if (instruction is not PhiInstruction
                && facts.Operands(instruction).Any(value => Read(value).IsUnreachable))
            {
                return;
            }

            foreach (var result in facts.Definitions(instruction))
            {
                var inferred = Infer(instruction, result);

                if (inferred.IsUnreachable)
                {
                    continue;
                }

                var previous = ranges[result];
                var next = previous.Join(inferred);

                if (instruction is PhiInstruction phi && previous != next)
                {
                    var changes = _changes.GetValueOrDefault(result);

                    if (changes >= 2 && previous.HasOrderedValues && next.HasOrderedValues)
                    {
                        next = Widen(phi, previous, next);
                    }

                    _changes[result] = changes + 1;
                }

                var truth = Truth(instruction);

                if (_truth.TryGetValue(result, out var oldTruth))
                {
                    if (oldTruth != truth)
                    {
                        truth = null;
                    }

                    if (previous == next && oldTruth == truth)
                    {
                        continue;
                    }
                }

                ranges[result] = next;
                _truth[result] = truth;

                foreach (var use in facts.Uses(result))
                {
                    Schedule(use.Instruction);
                }
            }

            var block = instruction.Parent;

            switch (instruction)
            {
                case JumpInstruction jump:
                    Connect(block, jump.Target);
                    break;

                case JumpIfInstruction branch:
                    Branch(
                        block,
                        _truth.GetValueOrDefault(branch.Condition),
                        branch.TruthyTarget,
                        branch.FalsyTarget);
                    break;

                case NumericForLoopInstruction loop:
                    var step = Read(loop.Step);
                    bool? enters = !NumericLoop(loop)
                        ? null
                        : step.Lower > 0
                            ? NumericTransfer.Compare(Operator.LessThanOrEqual, Read(loop.Counter), Read(loop.Limit))
                            : step.Upper < 0
                                ? NumericTransfer.Compare(Operator.GreaterThanOrEqual, Read(loop.Counter), Read(loop.Limit))
                                : null;

                    Branch(block, enters, loop.Body, loop.Exit);

                    // A change of step/limit also changes the implicit operand guard.
                    foreach (var use in facts.Uses(loop.Counter))
                    {
                        if (_guards.GetValueOrDefault((use.Instruction.Parent, loop.Counter)) == loop)
                        {
                            Schedule(use.Instruction);
                        }
                    }

                    break;

                case GenericForLoopInstruction generic:
                    Branch(block, null, generic.Body, generic.Exit);
                    break;

                case ITerminatorInstruction:
                    // Consumer-defined terminators expose operands but need not expose
                    // branch semantics. Every CFG successor remains executable.
                    foreach (var successor in block.Successors)
                    {
                        Connect(block, successor);
                    }

                    break;
            }
        }

        private void Branch(BasicBlock block, bool? truth, BasicBlock yes, BasicBlock no)
        {
            if (truth != false)
            {
                Connect(block, yes);
            }

            if (truth != true)
            {
                Connect(block, no);
            }
        }

        private NumericRange Widen(PhiInstruction phi, NumericRange previous, NumericRange next)
        {
            var lower = next.Lower;
            var upper = next.Upper;

            // Sample once: following a moving limit would itself allow an unbounded
            // sequence. A threshold only ever widens; if later exceeded, use infinity.
            if (!_thresholds.TryGetValue(phi, out var threshold))
            {
                threshold = phi.Parent.Terminator is NumericForLoopInstruction loop
                    && loop.Counter == phi.Destination
                    && Read(loop.Limit).TryGetConstant(out var limit)
                    && Read(loop.Step).TryGetConstant(out var step)
                        ? limit + step
                        : double.NaN;

                _thresholds[phi] = threshold;
            }

            if (lower < previous.Lower)
            {
                lower = threshold <= lower ? threshold : double.NegativeInfinity;
            }

            if (upper > previous.Upper)
            {
                upper = threshold >= upper ? threshold : double.PositiveInfinity;
            }

            // Widening a whole-number interval must not invent an exact integer proof.
            return NumericRange.Interval(lower, upper, next.MayBeFractional, next.IsExactInteger, next.MayBeNaN);
        }

        private bool? Truth(Instruction instruction)
        {
            return instruction switch
            {
                LoadBooleanInstruction boolean => boolean.Value,
                LoadNilInstruction => false,
                LoadNumberInstruction or LoadStringInstruction or NewTableInstruction or LoadClosureInstruction => true,
                SetLocalInstruction copy => _truth.GetValueOrDefault(copy.Source),
                UnaryInstruction { Operator: Operator.Not } not => !_truth.GetValueOrDefault(not.Operand),
                BinaryInstruction binary when types.Get(binary.Left) == RuntimeTypes.Number
                    && types.Get(binary.Right) == RuntimeTypes.Number =>
                    NumericTransfer.Compare(binary.Operator, Read(binary.Left), Read(binary.Right)),
                _ => null,
            };
        }

        private NumericRange Infer(Instruction instruction, Variable result)
        {
            var block = instruction.Parent;

            switch (instruction)
            {
                case LoadNumberInstruction load:
                    return NumericRange.Constant(load.Value, true);

                case SetLocalInstruction copy:
                    return At(copy.Source, block);

                case PhiInstruction phi:
                    var merged = NumericRange.Unreachable;

                    foreach (var candidate in phi.Candidates)
                    {
                        if (_edges.Contains((candidate.Predecessor, block)))
                        {
                            merged = merged.Join(Read(candidate.Value));
                        }
                    }

                    return merged;

                case UnaryInstruction { Operator: Operator.Minus } unary when types.Get(unary.Operand) == RuntimeTypes.Number:
                    return At(unary.Operand, block).Negate();

                case UnaryInstruction { Operator: Operator.Length } length when types.Get(length.Operand) == RuntimeTypes.String:
                    return NumericRange.Integers(0, uint.MaxValue);

                case BinaryInstruction binary when binary.Operator is Operator.Plus or Operator.Minus or Operator.Multiply
                    or Operator.Divide or Operator.FloorDivide or Operator.Mod or Operator.Pow
                    && types.Get(binary.Left) == RuntimeTypes.Number && types.Get(binary.Right) == RuntimeTypes.Number:
                    return NumericTransfer.Binary(binary.Operator, At(binary.Left, block), At(binary.Right, block));

                case FastCallInstruction { UsesVariadic: false, SetsVariadic: false } call when trustBuiltins
                    && call.Destinations[0] == result:
                    return Builtin(call);

                default:
                    return NumericRange.Unknown;
            }
        }

        private NumericRange Builtin(FastCallInstruction call)
        {
            var args = call.Arguments;
            var first = args.Count == 0 ? NumericRange.Unknown : Read(args[0]);

            return call.BuiltIn switch
            {
                BuiltIn.MathAbs when args.Count == 1 => first.Absolute(),
                BuiltIn.MathMin or BuiltIn.MathMax when args.Count > 0 => args.Skip(1).Aggregate(first,
                    (
                        result,
                        arg) => NumericTransfer.Select(result, Read(arg), call.BuiltIn == BuiltIn.MathMin)),
                BuiltIn.MathClamp when args.Count == 3 => NumericTransfer.Clamp(first, Read(args[1]), Read(args[2])),
                BuiltIn.MathFloor when args.Count == 1 => NumericTransfer.Round(first, Math.Floor),
                BuiltIn.MathCeil when args.Count == 1 => NumericTransfer.Round(first, Math.Ceiling),
                BuiltIn.MathRound when args.Count == 1 =>
                    NumericTransfer.Round(first, static x => Math.Round(x, MidpointRounding.AwayFromZero)),
                BuiltIn.MathSign when args.Count == 1 => NumericRange.Interval(-1, 1, false, true),
                BuiltIn.MathPow when args.Count == 2 => NumericTransfer.Binary(Operator.Pow, first, Read(args[1])),
                BuiltIn.Bit32CountLZ or BuiltIn.Bit32CountRZ => NumericRange.Integers(0, 32),
                BuiltIn.Bit32Arshift or BuiltIn.Bit32Band or BuiltIn.Bit32Bnot or BuiltIn.Bit32Bor or BuiltIn.Bit32Bxor
                    or BuiltIn.Bit32Extract or BuiltIn.Bit32Lrotate or BuiltIn.Bit32Lshift or BuiltIn.Bit32Replace
                    or BuiltIn.Bit32Rrotate or BuiltIn.Bit32Rshift or BuiltIn.Bit32ByteSwap
                    or BuiltIn.BufferReadUInt32 or BuiltIn.StringLen => NumericRange.Integers(0, uint.MaxValue),
                BuiltIn.BufferReadInt8 => NumericRange.Integers(sbyte.MinValue, sbyte.MaxValue),
                BuiltIn.BufferReadUInt8 => NumericRange.Integers(0, byte.MaxValue),
                BuiltIn.BufferReadInt16 => NumericRange.Integers(short.MinValue, short.MaxValue),
                BuiltIn.BufferReadUInt16 => NumericRange.Integers(0, ushort.MaxValue),
                BuiltIn.BufferReadInt32 => NumericRange.Integers(int.MinValue, int.MaxValue),
                _ => NumericRange.Unknown,
            };
        }
    }
}