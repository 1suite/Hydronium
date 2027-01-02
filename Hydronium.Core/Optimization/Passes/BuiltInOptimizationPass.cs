using System.Diagnostics;

using Hydronium.Core.Analysis;
using Hydronium.Core.Instructions;

namespace Hydronium.Core.Optimization.Passes;

/// <summary>
/// Folds built-in calls with constant arguments and simplifies built-in identities.
/// </summary>
public class BuiltInOptimizationPass : IContextualMutationPass
{
    private static readonly Dictionary<string, BuiltIn> BuiltInsMapping = new()
    {
        ["assert"] = BuiltIn.Assert,
        ["math.abs"] = BuiltIn.MathAbs,
        ["math.acos"] = BuiltIn.MathAcos,
        ["math.asin"] = BuiltIn.MathAsin,
        ["math.atan2"] = BuiltIn.MathAtan2,
        ["math.atan"] = BuiltIn.MathAtan,
        ["math.ceil"] = BuiltIn.MathCeil,
        ["math.cosh"] = BuiltIn.MathCosh,
        ["math.cos"] = BuiltIn.MathCos,
        ["math.deg"] = BuiltIn.MathDeg,
        ["math.exp"] = BuiltIn.MathExp,
        ["math.floor"] = BuiltIn.MathFloor,
        ["math.fmod"] = BuiltIn.MathFmod,
        ["math.frexp"] = BuiltIn.MathFrexp,
        ["math.ldexp"] = BuiltIn.MathLdexp,
        ["math.log10"] = BuiltIn.MathLog10,
        ["math.log"] = BuiltIn.MathLog,
        ["math.max"] = BuiltIn.MathMax,
        ["math.min"] = BuiltIn.MathMin,
        ["math.modf"] = BuiltIn.MathModf,
        ["math.pow"] = BuiltIn.MathPow,
        ["math.rad"] = BuiltIn.MathRad,
        ["math.sinh"] = BuiltIn.MathSinh,
        ["math.sin"] = BuiltIn.MathSin,
        ["math.sqrt"] = BuiltIn.MathSqrt,
        ["math.tanh"] = BuiltIn.MathTanh,
        ["math.tan"] = BuiltIn.MathTan,
        ["bit32.arshift"] = BuiltIn.Bit32Arshift,
        ["bit32.band"] = BuiltIn.Bit32Band,
        ["bit32.bnot"] = BuiltIn.Bit32Bnot,
        ["bit32.bor"] = BuiltIn.Bit32Bor,
        ["bit32.bxor"] = BuiltIn.Bit32Bxor,
        ["bit32.btest"] = BuiltIn.Bit32Btest,
        ["bit32.extract"] = BuiltIn.Bit32Extract,
        ["bit32.lrotate"] = BuiltIn.Bit32Lrotate,
        ["bit32.lshift"] = BuiltIn.Bit32Lshift,
        ["bit32.replace"] = BuiltIn.Bit32Replace,
        ["bit32.rrotate"] = BuiltIn.Bit32Rrotate,
        ["bit32.rshift"] = BuiltIn.Bit32Rshift,
        ["type"] = BuiltIn.Type,
        ["string.byte"] = BuiltIn.StringByte,
        ["string.char"] = BuiltIn.StringChar,
        ["string.len"] = BuiltIn.StringLen,
        ["typeof"] = BuiltIn.Typeof,
        ["string.sub"] = BuiltIn.StringSub,
        ["math.clamp"] = BuiltIn.MathClamp,
        ["math.sign"] = BuiltIn.MathSign,
        ["math.round"] = BuiltIn.MathRound,
        ["rawset"] = BuiltIn.RawSet,
        ["rawget"] = BuiltIn.RawGet,
        ["rawequal"] = BuiltIn.RawEqual,
        ["table.insert"] = BuiltIn.TableInsert,
        ["table.unpack"] = BuiltIn.TableUnpack,
        ["unpack"] = BuiltIn.Unpack,
        ["table.create"] = BuiltIn.TableCreate,
        ["table.clear"] = BuiltIn.TableClear,
        ["vector.create"] = BuiltIn.VectorCreate,
        ["bit32.countlz"] = BuiltIn.Bit32CountLZ,
        ["bit32.countrz"] = BuiltIn.Bit32CountRZ,
        ["select"] = BuiltIn.Select,
        ["rawlen"] = BuiltIn.RawLen,
        ["getmetatable"] = BuiltIn.GetMetatable,
        ["setmetatable"] = BuiltIn.SetMetatable,
        ["tonumber"] = BuiltIn.ToNumber,
        ["tostring"] = BuiltIn.ToString,
        ["bit32.byteswap"] = BuiltIn.Bit32ByteSwap,
        ["buffer.readi8"] = BuiltIn.BufferReadInt8,
        ["buffer.readu8"] = BuiltIn.BufferReadUInt8,
        ["buffer.writei8"] = BuiltIn.BufferWriteInt8,
        ["buffer.writeu8"] = BuiltIn.BufferWriteUInt8,
        ["buffer.readi16"] = BuiltIn.BufferReadInt16,
        ["buffer.readu16"] = BuiltIn.BufferReadUInt16,
        ["buffer.writei16"] = BuiltIn.BufferWriteInt16,
        ["buffer.writeu16"] = BuiltIn.BufferWriteUInt16,
        ["buffer.readi32"] = BuiltIn.BufferReadInt32,
        ["buffer.readu32"] = BuiltIn.BufferReadUInt32,
        ["buffer.writei32"] = BuiltIn.BufferWriteInt32,
        ["buffer.writeu32"] = BuiltIn.BufferWriteUInt32,
        ["buffer.readf32"] = BuiltIn.BufferReadFloat,
        ["buffer.writef32"] = BuiltIn.BufferWriteFloat,
        ["buffer.readf64"] = BuiltIn.BufferReadDouble,
        ["buffer.writef64"] = BuiltIn.BufferWriteDouble,
        ["buffer.readvectorf32x2"] = BuiltIn.BufferReadVectorF32X2,
        ["buffer.readvectorf32x3"] = BuiltIn.BufferReadVectorF32X3,
        ["buffer.readvectorf32x4"] = BuiltIn.BufferReadVectorF32X4,
        ["buffer.writevectorf32x2"] = BuiltIn.BufferWriteVectorF32X2,
        ["buffer.writevectorf32x3"] = BuiltIn.BufferWriteVectorF32X3,
        ["buffer.writevectorf32x4"] = BuiltIn.BufferWriteVectorF32X4,
        ["vector.magnitude"] = BuiltIn.VectorMagnitude,
        ["vector.normalize"] = BuiltIn.VectorNormalize,
        ["vector.cross"] = BuiltIn.VectorCross,
        ["vector.dot"] = BuiltIn.VectorDot,
        ["vector.floor"] = BuiltIn.VectorFloor,
        ["vector.ceil"] = BuiltIn.VectorCeil,
        ["vector.abs"] = BuiltIn.VectorAbs,
        ["vector.sign"] = BuiltIn.VectorSign,
        ["vector.clamp"] = BuiltIn.VectorClamp,
        ["vector.min"] = BuiltIn.VectorMin,
        ["vector.max"] = BuiltIn.VectorMax,
        ["math.lerp"] = BuiltIn.MathLerp,
        ["vector.lerp"] = BuiltIn.VectorLerp,
        ["math.isnan"] = BuiltIn.MathIsNan,
        ["math.isinf"] = BuiltIn.MathIsInf,
        ["math.isfinite"] = BuiltIn.MathIsFinite,
    };

    /// <summary>
    /// Runs the pass on <paramref name="closure"/>; returns true when the IR changed.
    /// </summary>
    /// <param name="closure">The closure to optimize.</param>
    /// <returns>True when the pass changed the IR.</returns>
    public bool Run(Closure closure)
    {
        return Run(closure, closure.GetAllInstructions());
    }

    /// <inheritdoc/>
    public bool Run(Closure closure, AnalysisContext context)
    {
        return Run(closure, context.IR.GetAllClosures().SelectMany(candidate => candidate.GetAllInstructions()));
    }

    private static bool Run(Closure closure, IEnumerable<Instruction> programInstructions)
    {
        HashSet<string>? reassignedGlobals = null;
        var changed = false;

        foreach (var block in closure.Blocks)
        {
            for (var i = 0; i < block.Instructions.Count; i++)
            {
                var instruction = block.Instructions[i];

                if (instruction is CallInstruction call)
                {
                    if (!TryResolveBuiltin(call, out var global, out var builtIn))
                    {
                        continue;
                    }

                    // A write in any closure can change the function a lookup sees. Even a
                    // write after the lookup makes re-emitting a saved callee by name unsafe.
                    reassignedGlobals ??= programInstructions.OfType<SetGlobalInstruction>()
                        .Where(write => !write.IsDead)
                        .Select(write => write.Global)
                        .ToHashSet(StringComparer.Ordinal);

                    if (reassignedGlobals.Contains(global))
                    {
                        continue;
                    }

                    if (call.UsesVariadic || !FoldCall(block, call, builtIn))
                    {
                        ReplaceWithFastCall(block, call, builtIn);
                    }

                    changed = true;
                    continue;
                }

                if (instruction is not FastCallInstruction fastCall)
                {
                    continue;
                }

                if (!fastCall.UsesVariadic && FoldCall(block, fastCall, fastCall.BuiltIn))
                {
                    changed = true;
                }
            }
        }

        return changed;
    }

    private static bool TryResolveBuiltin(CallInstruction call, out string global, out BuiltIn builtIn)
    {
        switch (call.Callee.GetWriteLocation())
        {
            case GetGlobalInstruction getGlobal:
                global = getGlobal.Global;
                return BuiltInsMapping.TryGetValue(global, out builtIn);

            case GetTableInstruction getTable when
                getTable.Key.GetWriteLocation() is LoadStringInstruction key
                && getTable.Table.GetWriteLocation() is GetGlobalInstruction tableGlobal:
                global = tableGlobal.Global;
                return BuiltInsMapping.TryGetValue($"{global}.{key.Value}", out builtIn);

            default:
                global = string.Empty;
                builtIn = default;
                return false;
        }
    }

    private static bool FoldCall(BasicBlock block, ICallInstruction call, BuiltIn builtIn)
    {
        var callArgumentObjects = new object[call.Arguments.Count];

        // we can only fold if all the arguments are constant, and the built-in function is pure
        var canFold = !call.UsesVariadic;

        for (var i = 0; i < call.Arguments.Count && canFold; i++)
        {
            var arg = call.Arguments[i];

            if (arg.GetWriteLocation() is IConstantInstruction loadConstant)
            {
                callArgumentObjects[i] = loadConstant.Value!; // It may be null to represent nil
            }
            else
            {
                return false;
            }
        }

        var result = BuiltInFolder.Fold(builtIn, callArgumentObjects, out bool successfullyFolded);

        if (!successfullyFolded)
        {
            return false;
        }

        // Only math.frexp (and produce two values.
        var isMultipleValuesResult = result is ValueTuple<double, int>;

        if (call.Destinations.Count == 0 && !call.SetsVariadic)
        {
            // pure function's return value is discarded : therefore we can just remove the call
            block.RemoveInstruction((Instruction)call);
            return true;
        }

        var (dest0, dest1) = ((Variable)null!, (Variable)null!);

        // if the call sets variadic arguments (e.g. in `math.sin(math.deg(x))`, where math.deg does set variadic)
        // we need to check the next instruction that uses it (e.g. call to math.sin)
        if (call.SetsVariadic)
        {
            var callIndex = block.Instructions.IndexOf((Instruction)call);

            // Nothing has to consume the result: a call in a return list is flagged as setting the
            // variadic arguments while no variadic instruction follows it.
            var variadicInstruction = (IVariadicInstruction?)block.Instructions.FirstOrDefault(instruction =>
                instruction is IVariadicInstruction variadicInstruction
                && variadicInstruction.UsesVariadic
                && block.Instructions.IndexOf(instruction) > callIndex
            );

            if (variadicInstruction is null)
            {
                return false;
            }

            if (variadicInstruction is ICallInstruction callInstruction)
            {
                dest0 = CreateTemporary();

                callInstruction.UsesVariadic = false;
                callInstruction.Arguments.Add(dest0);
                dest0.AddReadLocation((Instruction)callInstruction);

                // Only append a second argument if the folded builtin produces two values (e.g. math.frexp)
                if (isMultipleValuesResult)
                {
                    dest1 = CreateTemporary();
                    callInstruction.Arguments.Add(dest1);
                    dest1.AddReadLocation((Instruction)callInstruction);
                }
            }
            else if (variadicInstruction is LoadVariadicInstruction loadVariadicInstruction)
            {
                dest0 = loadVariadicInstruction.Destinations[0];

                if (loadVariadicInstruction.Destinations.Count > 1)
                {
                    dest1 = loadVariadicInstruction.Destinations[1];

                    var loadNilInstructions = new LoadNilInstruction[loadVariadicInstruction.Destinations.Count];

                    for (int i = 2; i < loadNilInstructions.Length; i++)
                    {
                        var destination = loadVariadicInstruction.Destinations[i];
                        var loadNilInstruction = new LoadNilInstruction(destination, block);
                        destination.ReplaceWriteLocation(loadNilInstruction);

                        loadNilInstructions[i] = loadNilInstruction;
                    }
                }
            }
            else if (variadicInstruction is AppendListVariadicInstruction appendListVariadicInstruction)
            {
                var table = appendListVariadicInstruction.Table;

                dest0 = CreateTemporary();

                var appendArgs = new List<Variable> { dest0 };
                dest0.AddReadLocation(null!); // placeholder read location set below via AppendListInstruction

                if (isMultipleValuesResult)
                {
                    dest1 = CreateTemporary();
                    appendArgs.Add(dest1);
                }

                var appendListInstruction = new AppendListInstruction(table, appendArgs, block);

                dest0.RemoveReadLocation(null!); // undo placeholder; real AddReadLocation below
                dest0.AddReadLocation(appendListInstruction);
                dest1?.AddReadLocation(appendListInstruction);

                table.RemoveReadLocation(appendListVariadicInstruction);
                block.PatchInstruction(appendListVariadicInstruction, appendListInstruction);
                table.AddReadLocation(appendListInstruction);
            }
        }
        else
        {
            dest0 = call.Destinations[0];
            dest1 = call.Destinations.Count == 2
                ? call.Destinations[1]
                : null!;
        }

        Debug.Assert(dest0 is not null); // required

        Instruction instr0 = null!;
        Instruction instr1 = null!;

        switch (result)
        {
            case double d:
                instr0 = new LoadNumberInstruction(d, dest0, block);
                break;

            // Math Frexp special edge case
            case (double mantissa, int exponent):
                instr0 = new LoadNumberInstruction(mantissa, dest0, block);

                if (dest1 is not null)
                {
                    instr1 = new LoadNumberInstruction(exponent, dest1, block);
                }

                break;

            // Math Modf special edge case
            case (double integer, double fraction):
                instr0 = new LoadNumberInstruction(integer, dest0, block);

                if (dest1 is not null)
                {
                    instr1 = new LoadNumberInstruction(fraction, dest1, block);
                }

                break;

            case string s:
                instr0 = new LoadStringInstruction(s, dest0, block);
                break;

            case bool b:
                instr0 = new LoadBooleanInstruction(b, dest0, block);
                break;

            case null:
                instr0 = new LoadNilInstruction(dest0, block);
                break;
        }

        if (dest1 is not null && instr1 is null)
        {
            instr1 = new LoadNilInstruction(dest1, block);
        }

        dest0.ClearWriteLocation();
        dest0.Finalize(instr0);

        if (dest1 is not null)
        {
            dest1.ClearWriteLocation();
            dest1.Finalize(instr1);
        }

        var replacementInstructions = dest1 is not null
            ? [instr0, instr1]
            : new[] { instr0 };

        block.PatchInstructionWithRange((Instruction)call, replacementInstructions);

        return true;
    }

    private static void ReplaceWithFastCall(BasicBlock block, CallInstruction call, BuiltIn builtIn)
    {
        var fastCall = new FastCallInstruction(
            builtIn,
            call.Arguments,
            call.Destinations,
            call.UsesVariadic,
            call.SetsVariadic,
            block
        );

        block.PatchInstruction(call, fastCall);

        foreach (var argument in fastCall.Arguments)
        {
            argument.AddReadLocation(fastCall);
        }

        foreach (var destination in fastCall.Destinations)
        {
            destination.ReplaceWriteLocation(fastCall);
        }
    }

    private static Variable CreateTemporary()
    {
        return new Variable($"temp_BuiltInOptimizationPass_{RandomGuid()}");
    }

    private static string RandomGuid()
    {
        return Guid.NewGuid().ToString("B");
    }
}