using Hydronium.Core.Instructions;

using T = Hydronium.Core.Analysis.RuntimeTypes;

namespace Hydronium.Core.Analysis;

/// <summary>
/// A snapshot of possible effects of live instructions in one closure. Includes effects of
/// code an instruction may invoke, but not of computing its SSA inputs or of a closure merely
/// being constructed. Control flow and termination are separate from these effects.
/// </summary>
public sealed class SideEffectAnalysis
{
    private readonly Dictionary<Instruction, Effects> _instructions = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<BasicBlock, Effects> _blocks = new(ReferenceEqualityComparer.Instance);

    internal SideEffectAnalysis(AnalysisContext context, Closure closure)
    {
        var types = context.GetTypes(closure);

        foreach (var block in closure.Blocks)
        {
            var summary = Effects.None;

            foreach (var instruction in block.LiveInstructions)
            {
                var effects = Classify(instruction, types, context.TrustBuiltins);
                _instructions.Add(instruction, effects);
                summary |= effects;
            }

            _blocks.Add(block, summary);
            Total |= summary;
        }
    }

    /// <summary>
    /// The union across all blocks in the closure, including disconnected blocks.
    /// </summary>
    public Effects Total { get; }

    /// <summary>
    /// Returns the instruction's effects, or <see cref="Effects.All"/> outside this snapshot.
    /// </summary>
    public Effects Get(Instruction instruction)
    {
        return _instructions.GetValueOrDefault(instruction, Effects.All);
    }

    /// <summary>
    /// Returns the block's local union, or <see cref="Effects.All"/> outside this snapshot.
    /// </summary>
    public Effects Get(BasicBlock block)
    {
        return _blocks.GetValueOrDefault(block, Effects.All);
    }

    private static Effects Classify(Instruction instruction, TypeAnalysis types, bool trustBuiltins)
    {
        return instruction switch
        {
            LoadNilInstruction or LoadBooleanInstruction or LoadNumberInstruction or LoadIntegerInstruction
                or LoadStringInstruction or LoadArgumentInstruction or LoadVariadicInstruction or SetLocalInstruction
                or PhiInstruction or JumpInstruction or JumpIfInstruction or ReturnInstruction => Effects.None,
            LoadClosureInstruction or NewTableInstruction => Effects.Allocate,
            LoadCellInstruction => Effects.ReadMemory | Effects.ReadCell,
            SetCellInstruction => Effects.WriteMemory | Effects.WriteCell,
            UnaryInstruction unary => unary.Operator switch
            {
                Operator.Not => Effects.None,
                Operator.Minus when types.GetAt(unary.Operand, unary.Parent) == T.Number => Effects.None,
                Operator.Length when types.GetAt(unary.Operand, unary.Parent) == T.String => Effects.None,
                _ => Effects.All
            },
            BinaryInstruction binary => Binary(binary.Operator,
                types.GetAt(binary.Left, binary.Parent), types.GetAt(binary.Right, binary.Parent)),
            NumericForLoopInstruction loop => Check(types.GetAt(loop.Counter, loop.Parent) == T.Number
                && types.GetAt(loop.Limit, loop.Parent) == T.Number
                && types.GetAt(loop.Step, loop.Parent) == T.Number),
            FastCallInstruction call when trustBuiltins => Effects.Call | BuiltinEffects(call, types),

            // The environment is itself a table. Even a global lookup, a table append (# and
            // assignment), or iterator setup can dispatch code that performs any other effect.
            GetGlobalInstruction or SetGlobalInstruction or GetTableInstruction or SetTableInstruction
                or AppendListInstruction or AppendListVariadicInstruction or GenericForLoopInstruction
                or CallInstruction or NameCallInstruction or FastCallInstruction => Effects.All,
            _ => Effects.All
        };
    }

    private static Effects Binary(Operator op, T left, T right)
    {
        const T convertible = T.String | T.Number;

        return op switch
        {
            Operator.And or Operator.Or => Effects.None,
            // Equality only tries __eq for a matching pair of tables or userdata.
            Operator.EqualEqual or Operator.NotEqual when (left & right & (T.Table | T.Userdata)) == 0 => Effects.None,
            Operator.GreaterThan or Operator.GreaterThanOrEqual or Operator.LessThan or Operator.LessThanOrEqual
                when left == right && left is T.Number or T.String => Effects.None,
            Operator.Plus or Operator.Minus or Operator.Multiply or Operator.Divide or Operator.FloorDivide
                or Operator.Pow or Operator.Mod when left == T.Number && right == T.Number => Effects.None,
            // Even primitive concatenation can exceed the string size limit.
            Operator.Concat when Only(left, convertible) && Only(right, convertible) =>
                Effects.Allocate | Effects.Throw,
            _ => Effects.All
        };
    }

    private static bool Only(T actual, T allowed)
    {
        return actual != T.None && (actual & ~allowed) == 0;
    }

    private static Effects Check(bool safe)
    {
        return safe ? Effects.None : Effects.Throw;
    }

    // The binding guarantee removes lookup effects, not argument errors, bounds checks,
    // memory accesses, or callbacks. Unknown IDs must not inherit trust by enum position.
    private static Effects BuiltinEffects(FastCallInstruction call, TypeAnalysis types)
    {
        var args = call.Arguments;
        var count = args.Count;

        T Arg(int index)
        {
            return index < count ? types.GetAt(args[index], call.Parent) : T.Unknown;
        }

        bool Numbers(int required)
        {
            for (var i = 0; i < required; i++)
            {
                if (Arg(i) != T.Number)
                {
                    return false;
                }
            }

            return true;
        }

        bool AllOf(T type)
        {
            return !call.UsesVariadic && args.TrueForAll(value => types.GetAt(value, call.Parent) == type);
        }

        // String library argument conversion may create a string from a number.
        Effects StringInput()
        {
            return (Arg(0) & T.Number) != 0 ? Effects.Allocate : Effects.None;
        }

        return call.BuiltIn switch
        {
            BuiltIn.RawEqual => Check(count >= 2),
            BuiltIn.RawGet => Effects.ReadMemory | Check(count >= 2 && Arg(0) == T.Table),
            // A correctly typed table can still be frozen, and keys can be nil or NaN.
            BuiltIn.RawSet or BuiltIn.TableClear => Effects.ReadMemory | Effects.WriteMemory | Effects.Throw,
            BuiltIn.RawLen when Arg(0) == T.String => Effects.None,
            BuiltIn.RawLen => Effects.ReadMemory | Check(Only(Arg(0), T.Table | T.String)),
            BuiltIn.GetMetatable => Effects.ReadMemory | Check(count >= 1),
            BuiltIn.SetMetatable or BuiltIn.TableInsert => Effects.ReadMemory | Effects.WriteMemory | Effects.Throw,
            BuiltIn.TableUnpack or BuiltIn.Unpack => Effects.ReadMemory | Effects.Throw,
            BuiltIn.TableCreate => Effects.Allocate | Effects.Throw,

            BuiltIn.BufferReadInt8 or BuiltIn.BufferReadUInt8 or BuiltIn.BufferReadInt16 or BuiltIn.BufferReadUInt16
                or BuiltIn.BufferReadInt32 or BuiltIn.BufferReadUInt32 or BuiltIn.BufferReadFloat or BuiltIn.BufferReadDouble
                or BuiltIn.BufferReadVectorF32X2 or BuiltIn.BufferReadVectorF32X3 or BuiltIn.BufferReadVectorF32X4
                => Effects.ReadMemory | Effects.ReadBuffer | Effects.Throw,
            BuiltIn.BufferWriteInt8 or BuiltIn.BufferWriteUInt8 or BuiltIn.BufferWriteInt16 or BuiltIn.BufferWriteUInt16
                or BuiltIn.BufferWriteInt32 or BuiltIn.BufferWriteUInt32 or BuiltIn.BufferWriteFloat or BuiltIn.BufferWriteDouble
                or BuiltIn.BufferWriteVectorF32X2 or BuiltIn.BufferWriteVectorF32X3 or BuiltIn.BufferWriteVectorF32X4
                => Effects.WriteMemory | Effects.WriteBuffer | Effects.Throw,

            BuiltIn.Type => Check(count >= 1),
            // typeof can report a host-defined userdata type rather than its primitive tag.
            BuiltIn.Typeof when (Arg(0) & T.Userdata) != 0 =>
                Effects.ReadMemory | Effects.ObserveRuntime | Check(count >= 1),
            BuiltIn.Typeof => Check(count >= 1),
            BuiltIn.ToString when Arg(0) == T.String => Effects.None,
            BuiltIn.ToString when Only(Arg(0), T.String | T.Number | T.Boolean | T.Nil) => Effects.Allocate,
            BuiltIn.ToString => Effects.All, // __tostring or an identity-derived representation
            BuiltIn.ToNumber when count == 1 && !call.UsesVariadic => Effects.None,
            BuiltIn.ToNumber => StringInput() | Effects.Throw,
            // Zero, empty strings, and all objects are truthy. A failed assertion may
            // construct a diagnostic, converting the optional message to a string.
            BuiltIn.Assert when Only(Arg(0), T.Unknown & ~(T.Nil | T.Boolean)) => Effects.None,
            BuiltIn.Assert => Effects.Throw | Effects.Allocate,
            BuiltIn.Select => Effects.Throw,
            BuiltIn.StringLen => StringInput() | Check(Arg(0) == T.String),
            BuiltIn.StringByte => StringInput() | Check(count == 1 && !call.UsesVariadic && Arg(0) == T.String),
            BuiltIn.StringChar => Effects.Allocate | Effects.Throw,
            BuiltIn.StringSub => Effects.Allocate | Check(Arg(0) == T.String && Arg(1) == T.Number
                && (count >= 3 ? Arg(2) == T.Number : !call.UsesVariadic)),

            BuiltIn.MathAbs or BuiltIn.MathAcos or BuiltIn.MathAsin or BuiltIn.MathAtan or BuiltIn.MathCeil
                or BuiltIn.MathCosh or BuiltIn.MathCos or BuiltIn.MathDeg or BuiltIn.MathExp or BuiltIn.MathFloor
                or BuiltIn.MathFrexp or BuiltIn.MathLog10 or BuiltIn.MathModf or BuiltIn.MathRad or BuiltIn.MathSinh
                or BuiltIn.MathSin or BuiltIn.MathSqrt or BuiltIn.MathTanh or BuiltIn.MathTan or BuiltIn.MathSign
                or BuiltIn.MathRound or BuiltIn.MathIsNan or BuiltIn.MathIsInf or BuiltIn.MathIsFinite
                or BuiltIn.Bit32Bnot or BuiltIn.Bit32CountLZ or BuiltIn.Bit32CountRZ or BuiltIn.Bit32ByteSwap
                => Check(Numbers(1)),
            BuiltIn.MathAtan2 or BuiltIn.MathFmod or BuiltIn.MathLdexp or BuiltIn.MathPow or BuiltIn.Bit32Arshift
                or BuiltIn.Bit32Lrotate or BuiltIn.Bit32Lshift or BuiltIn.Bit32Rrotate or BuiltIn.Bit32Rshift
                => Check(Numbers(2)),
            BuiltIn.MathLerp => Check(Numbers(3)),
            BuiltIn.MathLog => Check(Numbers(2) || (Numbers(1) && count == 1 && !call.UsesVariadic)),
            BuiltIn.MathMax or BuiltIn.MathMin => Check(count > 0 && AllOf(T.Number)),
            BuiltIn.Bit32Band or BuiltIn.Bit32Bor or BuiltIn.Bit32Bxor or BuiltIn.Bit32Btest => Check(AllOf(T.Number)),
            // Tags alone do not prove valid bit field widths or ordered clamp bounds.
            BuiltIn.MathClamp or BuiltIn.Bit32Extract or BuiltIn.Bit32Replace or BuiltIn.VectorClamp => Effects.Throw,
            BuiltIn.VectorCreate => Check(count >= 3 && AllOf(T.Number)),
            BuiltIn.VectorMagnitude or BuiltIn.VectorNormalize or BuiltIn.VectorFloor or BuiltIn.VectorCeil
                or BuiltIn.VectorAbs or BuiltIn.VectorSign => Check(Arg(0) == T.Vector),
            BuiltIn.VectorCross or BuiltIn.VectorDot => Check(Arg(0) == T.Vector && Arg(1) == T.Vector),
            BuiltIn.VectorLerp => Check(Arg(0) == T.Vector && Arg(1) == T.Vector && Arg(2) == T.Number),
            BuiltIn.VectorMin or BuiltIn.VectorMax => Check(count > 0 && AllOf(T.Vector)),
            _ => Effects.All
        };
    }
}