using Hydronium.Core.Instructions;

using T = Hydronium.Core.Analysis.RuntimeTypes;

namespace Hydronium.Core.Analysis;

/// <summary>
/// Conservative runtime tags of SSA values on normal completion. A result type does not imply
/// the producer is pure or cannot throw. Source annotations and mutable locations are not proofs.
/// </summary>
public sealed class TypeAnalysis
{
    private const T Falsy = T.Nil | T.Boolean;
    private const T Truthy = T.Unknown & ~T.Nil;
    private readonly Dictionary<Variable, T> _types = [];
    private readonly Dictionary<Variable, Variable> _roots = [];
    private readonly Dictionary<(BasicBlock Block, Variable Root), T> _guards = [];
    private readonly Dictionary<(BasicBlock From, BasicBlock To, Variable Root), T> _edges = [];
    private readonly bool _trustBuiltins;
    private readonly HashSet<Variable> _counters = [];

    internal bool MayCoerceCounter(Variable value)
    {
        return _counters.Contains(value) && (Get(value) & (T.String | T.Integer)) != 0;
    }

    internal TypeAnalysis(AnalysisContext context, Closure closure)
    {
        _trustBuiltins = context.TrustBuiltins;

        var facts = context.GetDefUse(closure);

        foreach (var instruction in facts.Instructions)
        {
            if (instruction is NumericForLoopInstruction loop)
            {
                _counters.Add(loop.Counter);
            }

            foreach (var value in facts.Definitions(instruction))
            {
                _types.Add(value, T.None);
            }
        }

        // Index every copy, including aliases made before a different copy was tested.
        foreach (var copy in facts.Instructions.OfType<SetLocalInstruction>())
        {
            IndexCopies(copy.Destination, facts);
        }

        foreach (var branch in facts.Instructions.OfType<JumpIfInstruction>())
        {
            RecordGuards(branch, facts, closure.AssociatedBlock);
        }

        Solve(facts);
    }

    /// <summary>
    /// Returns the union at the definition, or Unknown for a foreign or unproven value.
    /// </summary>
    public RuntimeTypes Get(Variable value)
    {
        return _types.GetValueOrDefault(value, T.Unknown);
    }

    /// <summary>
    /// Returns the possible tags of <paramref name="value"/> when used in <paramref name="block"/>,
    /// including guards proven by a unique incoming edge. Phi inputs are evaluated on their own edges.
    /// </summary>
    public RuntimeTypes GetAt(Variable value, BasicBlock block)
    {
        var result = At(value, block);

        return result == T.None ? T.Unknown : result;
    }

    private T At(Variable value, BasicBlock block)
    {
        return Get(value) & _guards.GetValueOrDefault((block, Root(value)), T.Unknown);
    }

    private void Solve(DefUseAnalysis facts)
    {
        var work = new Queue<Instruction>(facts.Instructions);
        var pending = new HashSet<Instruction>(facts.Instructions);

        void Widen(Variable value, T types)
        {
            // A numeric-for body can see the converted counter even after pruning
            // the latch phi. Its initial value and its iteration binding need not agree.
            if (_counters.Contains(value) && (types & (T.String | T.Integer)) != 0)
            {
                types |= T.Number;
            }

            var previous = _types[value];

            if ((previous | types) == previous)
            {
                return;
            }

            _types[value] = previous | types;

            foreach (var use in facts.Uses(value))
            {
                if (pending.Add(use.Instruction))
                {
                    work.Enqueue(use.Instruction);
                }
            }
        }

        void Drain()
        {
            while (work.TryDequeue(out var instruction))
            {
                pending.Remove(instruction);

                var definitions = facts.Definitions(instruction);

                for (var i = 0; i < definitions.Count; i++)
                {
                    Widen(definitions[i], Infer(instruction, i));
                }
            }
        }

        // Starting at bottom allows a numeric induction phi to seed its own recurrence.
        // A component left entirely unseeded is not evidence; widen it and its dependents.
        Drain();

        foreach (var (value, types) in _types)
        {
            if (types == T.None)
            {
                Widen(value, T.Unknown);
            }
        }

        Drain();
    }

    private T Infer(Instruction instruction, int slot)
    {
        return instruction switch
        {
            LoadNilInstruction => T.Nil,
            LoadBooleanInstruction => T.Boolean,
            LoadStringInstruction => T.String,
            LoadNumberInstruction => T.Number,
            LoadIntegerInstruction => T.Integer,
            LoadClosureInstruction => T.Function,
            NewTableInstruction => T.Table,
            SetLocalInstruction copy => At(copy.Source, copy.Parent),
            PhiInstruction phi => Join(phi),
            UnaryInstruction unary => Unary(unary.Operator, At(unary.Operand, unary.Parent)),
            BinaryInstruction binary =>
                Binary(binary.Operator, At(binary.Left, binary.Parent), At(binary.Right, binary.Parent)),
            FastCallInstruction call when _trustBuiltins => FastCall(call, slot),
            _ => T.Unknown,
        };
    }

    private T Join(PhiInstruction phi)
    {
        var result = T.None;

        foreach (var candidate in phi.Candidates)
        {
            var value = candidate.Value;
            var key = (candidate.Predecessor, phi.Parent, Root(value));
            result |= At(value, candidate.Predecessor) & _edges.GetValueOrDefault(key, T.Unknown);
        }

        return result;
    }

    private static T Unary(Operator op, T operand)
    {
        return op switch
        {
            Operator.Not => T.Boolean,
            _ when operand == T.None => T.None,
            Operator.Minus when operand is T.Number or T.Vector => operand,
            Operator.Length when operand == T.String => T.Number,
            _ => T.Unknown,
        };
    }

    private static T Binary(Operator op, T left, T right)
    {
        return op switch
        {
            Operator.EqualEqual or Operator.NotEqual or Operator.LessThan or Operator.LessThanOrEqual
                or Operator.GreaterThan or Operator.GreaterThanOrEqual => T.Boolean,
            _ when left == T.None || right == T.None => T.None,
            Operator.And => (left & Falsy) | ((left & Truthy) != T.None ? right : T.None),
            Operator.Or => (left & Truthy) | ((left & Falsy) != T.None ? right : T.None),
            Operator.Concat when ((left | right) & ~(T.String | T.Number)) == T.None => T.String,
            Operator.Plus or Operator.Minus or Operator.Multiply or Operator.Divide or Operator.FloorDivide
                or Operator.Mod or Operator.Pow when left == T.Number && right == T.Number => T.Number,
            // Neither the presence of a numeric operand nor a fresh table proves that dispatch
            // cannot reach a metamethod. A table's metatable can change without an SSA write.
            _ => T.Unknown,
        };
    }

    private T FastCall(FastCallInstruction call, int slot)
    {
        switch (call.BuiltIn)
        {
            case BuiltIn.ToString:
                // A custom __tostring is not a primitive conversion.
                var argument = call.Arguments.Count == 0 ? T.Unknown : At(call.Arguments[0], call.Parent);

                return slot != 0
                    ? T.Nil
                    : (argument & ~(T.String | T.Number | T.Boolean | T.Nil)) == T.None
                        ? T.String
                        : T.Unknown;

            case BuiltIn.Assert:
                if (slot >= call.Arguments.Count)
                {
                    return call.UsesVariadic ? T.Unknown : T.Nil;
                }

                return At(call.Arguments[slot], call.Parent) & (slot == 0 ? Truthy : T.Unknown);

            case BuiltIn.StringByte:
                // The selected slice may be empty or shorter than the destination list.
                return T.Number | T.Nil;

            case BuiltIn.MathFrexp or BuiltIn.MathModf:
                return slot < 2 ? T.Number : T.Nil;

            case BuiltIn.TableUnpack or BuiltIn.Unpack or BuiltIn.Select:
                return T.Unknown;
        }

        var first = call.BuiltIn switch
        {
            BuiltIn.MathAbs or BuiltIn.MathAcos or BuiltIn.MathAsin or BuiltIn.MathAtan2 or BuiltIn.MathAtan
                or BuiltIn.MathCeil or BuiltIn.MathCosh or BuiltIn.MathCos or BuiltIn.MathDeg or BuiltIn.MathExp
                or BuiltIn.MathFloor or BuiltIn.MathFmod or BuiltIn.MathLdexp or BuiltIn.MathLog10 or BuiltIn.MathLog
                or BuiltIn.MathMax or BuiltIn.MathMin or BuiltIn.MathPow or BuiltIn.MathRad or BuiltIn.MathSinh
                or BuiltIn.MathSin or BuiltIn.MathSqrt or BuiltIn.MathTanh or BuiltIn.MathTan or BuiltIn.MathClamp
                or BuiltIn.MathSign or BuiltIn.MathRound or BuiltIn.MathLerp => T.Number,
            BuiltIn.Bit32Arshift or BuiltIn.Bit32Band or BuiltIn.Bit32Bnot or BuiltIn.Bit32Bor or BuiltIn.Bit32Bxor
                or BuiltIn.Bit32Extract or BuiltIn.Bit32Lrotate or BuiltIn.Bit32Lshift or BuiltIn.Bit32Replace
                or BuiltIn.Bit32Rrotate or BuiltIn.Bit32Rshift or BuiltIn.Bit32CountLZ or BuiltIn.Bit32CountRZ
                or BuiltIn.Bit32ByteSwap => T.Number,
            BuiltIn.BufferReadInt8 or BuiltIn.BufferReadUInt8 or BuiltIn.BufferReadInt16 or BuiltIn.BufferReadUInt16
                or BuiltIn.BufferReadInt32 or BuiltIn.BufferReadUInt32 or BuiltIn.BufferReadFloat or BuiltIn.BufferReadDouble
                or BuiltIn.StringLen or BuiltIn.RawLen or BuiltIn.VectorMagnitude or BuiltIn.VectorDot => T.Number,
            BuiltIn.BufferWriteInt8 or BuiltIn.BufferWriteUInt8 or BuiltIn.BufferWriteInt16 or BuiltIn.BufferWriteUInt16
                or BuiltIn.BufferWriteInt32 or BuiltIn.BufferWriteUInt32 or BuiltIn.BufferWriteFloat or BuiltIn.BufferWriteDouble
                or BuiltIn.BufferWriteVectorF32X2 or BuiltIn.BufferWriteVectorF32X3 or BuiltIn.BufferWriteVectorF32X4
                or BuiltIn.TableInsert or BuiltIn.TableClear => T.Nil,
            BuiltIn.VectorCreate or BuiltIn.VectorNormalize or BuiltIn.VectorCross or BuiltIn.VectorFloor
                or BuiltIn.VectorCeil or BuiltIn.VectorAbs or BuiltIn.VectorSign or BuiltIn.VectorClamp
                or BuiltIn.VectorMin or BuiltIn.VectorMax or BuiltIn.VectorLerp or BuiltIn.BufferReadVectorF32X2
                or BuiltIn.BufferReadVectorF32X3 or BuiltIn.BufferReadVectorF32X4 => T.Vector,
            BuiltIn.Bit32Btest or BuiltIn.RawEqual
                or BuiltIn.MathIsNan or BuiltIn.MathIsInf or BuiltIn.MathIsFinite => T.Boolean,
            BuiltIn.Type or BuiltIn.Typeof or BuiltIn.StringChar or BuiltIn.StringSub => T.String,
            BuiltIn.ToNumber => T.Number | T.Nil,
            BuiltIn.RawSet or BuiltIn.SetMetatable or BuiltIn.TableCreate => T.Table,
            // A protected metatable and a raw table element can contain any value.
            BuiltIn.RawGet or BuiltIn.GetMetatable => T.Unknown,
            _ => T.None,
        };

        return first == T.None ? T.Unknown : slot == 0 ? first : T.Nil;
    }

    private void RecordGuards(JumpIfInstruction branch, DefUseAnalysis facts, BasicBlock entry)
    {
        var from = branch.Parent;

        if (branch.TruthyTarget == branch.FalsyTarget || from.Terminator != branch)
        {
            return;
        }

        void Guard(Variable value, T yes, T no)
        {
            var root = Root(value);

            if (facts.Definition(root) is null)
            {
                return;
            }

            Add(branch.TruthyTarget, root, yes);
            Add(branch.FalsyTarget, root, no);
        }

        void Add(BasicBlock to, Variable root, T mask)
        {
            var edge = (from, to, root);
            _edges[edge] = _edges.GetValueOrDefault(edge, T.Unknown) & mask;

            if (to != entry && to.Predecessors.Count == 1 && to.Predecessors.Contains(from))
            {
                _guards[(to, root)] = _edges[edge];
            }
        }

        var condition = Root(branch.Condition);
        Guard(condition, Truthy, Falsy);

        var positive = true;

        if (facts.Definition(condition) is UnaryInstruction { Operator: Operator.Not } not)
        {
            condition = Root(not.Operand);
            Guard(condition, Falsy, Truthy);
            positive = false;
        }

        if (facts.Definition(condition) is not BinaryInstruction
            { Operator: Operator.EqualEqual or Operator.NotEqual } comparison)
        {
            return;
        }

        var equal = positive == (comparison.Operator == Operator.EqualEqual);
        Check(comparison.Left, comparison.Right);
        Check(comparison.Right, comparison.Left);

        void Check(Variable value, Variable literal)
        {
            var source = Root(value);
            var constant = facts.Definition(Root(literal));

            if (constant is LoadNilInstruction)
            {
                Guard(source, equal ? T.Nil : Truthy, equal ? Truthy : T.Nil);
            }
            // Only type has canonical tags. typeof can report host-defined userdata names.
            else if (_trustBuiltins && constant is LoadStringInstruction name
                && facts.Definition(source) is FastCallInstruction { BuiltIn: BuiltIn.Type, Arguments.Count: > 0 } call
                && call.Destinations[0] == source && Tag(name.Value) is not T.None and var tag)
            {
                Guard(call.Arguments[0], equal ? tag : T.Unknown & ~tag, equal ? T.Unknown & ~tag : tag);
            }
        }
    }

    private static T Tag(string name)
    {
        return name switch
        {
            "nil" => T.Nil,
            "boolean" => T.Boolean,
            "number" => T.Number,
            "integer" => T.Integer,
            "string" => T.String,
            "function" => T.Function,
            "table" => T.Table,
            "thread" => T.Thread,
            "userdata" => T.Userdata,
            "buffer" => T.Buffer,
            "vector" => T.Vector,
            _ => T.None,
        };
    }

    // Only copies preserve the tested identity unconditionally. Do not look through phis,
    // repeated global/cell loads, or multiple calls with the same spelling.
    private Variable Root(Variable value)
    {
        return _roots.GetValueOrDefault(value, value);
    }

    private void IndexCopies(Variable value, DefUseAnalysis facts)
    {
        if (_roots.ContainsKey(value))
        {
            return;
        }

        var root = value;

        while (!_counters.Contains(root)
            && !_roots.ContainsKey(root)
            && facts.Definition(root) is SetLocalInstruction copy)
        {
            _roots[root] = root;
            root = copy.Source;
        }

        root = Root(root);

        while (value != root && facts.Definition(value) is SetLocalInstruction copy)
        {
            _roots[value] = root;
            value = copy.Source;
        }
    }
}