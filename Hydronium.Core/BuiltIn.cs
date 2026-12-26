using System.Globalization;

/// <summary>
/// Represents a built-in function in the IR.
/// See https://github.com/luau-lang/luau/blob/87276f76eb6c86f977d6ca3c1dc88a9ad7d0896d/VM/src/lbuiltins.cpp# for the full list of built-ins.
/// </summary>

namespace Hydronium.Core;

/// <summary>
/// Luau built-in functions that can appear as direct call targets.
/// </summary>
public enum BuiltIn
{
    Assert,
    MathAbs,
    MathAcos,
    MathAsin,
    MathAtan2,
    MathAtan,
    MathCeil,
    MathCosh,
    MathCos,
    MathDeg,
    MathExp,
    MathFloor,
    MathFmod,
    MathFrexp,
    MathLdexp,
    MathLog10,
    MathLog,
    MathMax,
    MathMin,
    MathModf,
    MathPow,
    MathRad,
    MathSinh,
    MathSin,
    MathSqrt,
    MathTanh,
    MathTan,
    Bit32Arshift,
    Bit32Band,
    Bit32Bnot,
    Bit32Bor,
    Bit32Bxor,
    Bit32Btest,
    Bit32Extract,
    Bit32Lrotate,
    Bit32Lshift,
    Bit32Replace,
    Bit32Rrotate,
    Bit32Rshift,
    Type,
    StringByte,
    StringChar,
    StringLen,
    Typeof,
    StringSub,
    MathClamp,
    MathSign,
    MathRound,
    RawSet,
    RawGet,
    RawEqual,
    TableInsert,
    TableUnpack,
    // Bare `unpack` is the same function as `table.unpack` (a single LBF_TABLE_UNPACK
    // id in Luau) but a distinct global name, so it keeps its own member to re-emit
    // the path it was recognized from.
    Unpack,
    VectorCreate,
    Bit32CountLZ,
    Bit32CountRZ,
    Select,
    RawLen,
    GetMetatable,
    SetMetatable,
    ToNumber,
    ToString,
    Bit32ByteSwap,
    BufferReadInt8,
    BufferReadUInt8,
    BufferWriteInt8,
    BufferWriteUInt8,
    BufferReadInt16,
    BufferReadUInt16,
    BufferWriteInt16,
    BufferWriteUInt16,
    BufferReadInt32,
    BufferReadUInt32,
    BufferWriteInt32,
    BufferWriteUInt32,
    BufferReadFloat,
    BufferWriteFloat,
    BufferReadDouble,
    BufferWriteDouble,
    VectorMagnitude,
    VectorNormalize,
    VectorCross,
    VectorDot,
    VectorFloor,
    VectorCeil,
    VectorAbs,
    VectorSign,
    VectorClamp,
    VectorMin,
    VectorMax,
    MathLerp,
    VectorLerp,
    MathIsNan,
    MathIsInf,
    MathIsFinite,
    TableCreate,
    TableClear,
    BufferReadVectorF32X2,
    BufferReadVectorF32X3,
    BufferReadVectorF32X4,
    BufferWriteVectorF32X2,
    BufferWriteVectorF32X3,
    BufferWriteVectorF32X4,

    Count, // This must be the last member of the enum
}

/// <summary>
/// Constant-folds calls to built-ins whose arguments are all constant.
/// </summary>
public static class BuiltInFolder
{
    /// <summary>
    /// Evaluates <paramref name="builtIn"/> on constant <paramref name="arguments"/>; <paramref name="couldFold"/> reports whether it succeeded.
    /// </summary>
    /// <param name="builtIn">The built-in to evaluate.</param>
    /// <param name="arguments">The constant arguments.</param>
    /// <param name="couldFold">Output: whether the call could be folded.</param>
    /// <returns>The folded constant value, or null when not foldable.</returns>
    public static object? Fold(BuiltIn builtIn, object?[] arguments, out bool couldFold)
    {
        couldFold = true;

        switch (builtIn)
        {
            case BuiltIn.Assert: // We do not fold assert since it can have side effects
                couldFold = false;
                return null;

            case BuiltIn.MathAbs:
                {
                    // todo: put arguments.Length > 0 in other stmt 
                    if (arguments.Length > 0 && arguments[0] is double d)
                    {
                        return Math.Abs(d);
                    }

                    couldFold = false;
                    return null;
                }

            case BuiltIn.MathAcos:
                {
                    if (arguments.Length > 0 && arguments[0] is double d)
                    {
                        return Math.Acos(d);
                    }

                    couldFold = false;
                    return null;
                }

            case BuiltIn.MathAsin:
                {
                    if (arguments.Length > 0 && arguments[0] is double d)
                    {
                        return Math.Asin(d);
                    }

                    couldFold = false;
                    return null;
                }

            case BuiltIn.MathAtan2:
                {
                    if (arguments.Length > 0 && arguments[0] is double y && arguments[1] is double x)
                    {
                        return Math.Atan2(y, x);
                    }

                    couldFold = false;
                    return null;
                }

            case BuiltIn.MathAtan:
                {
                    if (arguments.Length > 0 && arguments[0] is double d)
                    {
                        return Math.Atan(d);
                    }

                    couldFold = false;
                    return null;
                }

            case BuiltIn.MathCeil:
                {
                    if (arguments.Length > 0 && arguments[0] is double d)
                    {
                        return Math.Ceiling(d);
                    }

                    couldFold = false;
                    return null;
                }

            case BuiltIn.MathCosh:
                {
                    if (arguments.Length > 0 && arguments[0] is double d)
                    {
                        return Math.Cosh(d);
                    }

                    couldFold = false;
                    return null;
                }

            case BuiltIn.MathCos:
                {
                    if (arguments.Length > 0 && arguments[0] is double d)
                    {
                        return Math.Cos(d);
                    }

                    couldFold = false;
                    return null;
                }

            case BuiltIn.MathDeg:
                {
                    if (arguments.Length > 0 && arguments[0] is double d)
                    {
                        return d * (180.0 / Math.PI);
                    }

                    couldFold = false;
                    return null;
                }

            case BuiltIn.MathExp:
                {
                    if (arguments.Length > 0 && arguments[0] is double d)
                    {
                        return Math.Exp(d);
                    }

                    couldFold = false;
                    return null;
                }

            case BuiltIn.MathFloor:
                {
                    if (arguments.Length > 0 && arguments[0] is double d)
                    {
                        return Math.Floor(d);
                    }

                    couldFold = false;
                    return null;
                }

            case BuiltIn.MathFmod:
                {
                    if (arguments.Length > 0 && arguments[0] is double x && arguments[1] is double y)
                    {
                        return x - Math.Truncate(x / y) * y;
                    }

                    couldFold = false;
                    return null;
                }

            case BuiltIn.MathLog10:
                {
                    if (arguments.Length > 0 && arguments[0] is double d)
                    {
                        return Math.Log10(d);
                    }

                    couldFold = false;
                    return null;
                }

            case BuiltIn.MathLog:
                {
                    if (arguments.Length > 0 && arguments[0] is double d)
                    {
                        return Math.Log(d);
                    }

                    couldFold = false;
                    return null;
                }

            case BuiltIn.MathMax:
                {
                    var allDoubles = arguments.All(arg => arg is double);

                    if (allDoubles && arguments.Length > 0)
                    {
                        return arguments.Cast<double>().Max();
                    }

                    couldFold = false;
                    return null;
                }

            case BuiltIn.MathMin:
                {
                    var allDoubles = arguments.All(arg => arg is double);

                    if (allDoubles && arguments.Length > 0)
                    {
                        return arguments.Cast<double>().Min();
                    }

                    couldFold = false;
                    return null;
                }

            case BuiltIn.MathModf:
                {
                    if (arguments.Length > 0 && arguments[0] is not double)
                    {
                        couldFold = false;
                        return null;
                    }

                    var d = (double)arguments[0]!;
                    var integerPart = Math.Ceiling(d);
                    var fractionalPart = d - integerPart;

                    return (integerPart, fractionalPart);
                }

            case BuiltIn.MathPow:
                {
                    if (arguments.Length > 0 && arguments[0] is double x && arguments[1] is double y)
                    {
                        return Math.Pow(x, y);
                    }

                    couldFold = false;
                    return null;
                }

            case BuiltIn.MathRad:
                {
                    if (arguments.Length > 0 && arguments[0] is double d)
                    {
                        return d * (Math.PI / 180.0);
                    }

                    couldFold = false;
                    return null;
                }

            case BuiltIn.MathSinh:
                {
                    if (arguments.Length > 0 && arguments[0] is double d)
                    {
                        return Math.Sinh(d);
                    }

                    couldFold = false;
                    return null;
                }

            case BuiltIn.MathSin:
                {
                    if (arguments.Length > 0 && arguments[0] is double d)
                    {
                        return Math.Sin(d);
                    }

                    couldFold = false;
                    return null;
                }

            case BuiltIn.MathSqrt:
                {
                    if (arguments.Length > 0 && arguments[0] is double d)
                    {
                        return Math.Sqrt(d);
                    }

                    couldFold = false;
                    return null;
                }

            case BuiltIn.MathTanh:
                {
                    if (arguments.Length > 0 && arguments[0] is double d)
                    {
                        return Math.Tanh(d);
                    }

                    couldFold = false;
                    return null;
                }

            case BuiltIn.MathTan:
                {
                    if (arguments.Length > 0 && arguments[0] is double d)
                    {
                        return Math.Tan(d);
                    }

                    couldFold = false;
                    return null;
                }

            case BuiltIn.Bit32Arshift:
                {
                    if (!TryGetUnsigned(arguments, 0, out uint x) || !TryGetDisplacement(arguments, 1, out int disp))
                    {
                        couldFold = false;
                        return null;
                    }

                    if (disp < 0 || (x & 0x80000000) == 0)
                    {
                        return (double)Shift(x, -(long)disp);
                    }

                    // arithmetic shift of a 'negative' number : replicate the sign bit
                    return disp >= 32
                        ? (double)0xFFFFFFFFu
                        : (double)((x >> disp) | ~(0xFFFFFFFFu >> disp));
                }

            case BuiltIn.Bit32Band:
                {
                    if (!TryConjunction(arguments, out uint conjunction))
                    {
                        couldFold = false;
                        return null;
                    }

                    return (double)conjunction;
                }

            case BuiltIn.Bit32Bnot:
                {
                    if (!TryGetUnsigned(arguments, 0, out uint x))
                    {
                        couldFold = false;
                        return null;
                    }

                    return (double)~x;
                }

            case BuiltIn.Bit32Bor:
                {
                    uint disjunction = 0;

                    foreach (var argument in arguments)
                    {
                        if (!TryToUnsigned(argument, out uint operand))
                        {
                            couldFold = false;
                            return null;
                        }

                        disjunction |= operand;
                    }

                    return (double)disjunction;
                }

            case BuiltIn.Bit32Bxor:
                {
                    uint difference = 0;

                    foreach (var argument in arguments)
                    {
                        if (!TryToUnsigned(argument, out uint operand))
                        {
                            couldFold = false;
                            return null;
                        }

                        difference ^= operand;
                    }

                    return (double)difference;
                }

            case BuiltIn.Type:
            case BuiltIn.Typeof:
                if (arguments.Length == 0)
                {
                    couldFold = false;
                    return null;
                }

                switch (arguments[0])
                {
                    case null:
                        return "nil";

                    case double:
                        return "number";

                    case long:
                        return "integer";

                    case string:
                        return "string";

                    case bool:
                        return "boolean";

                    default:
                        couldFold = false;
                        return null;
                }

            case BuiltIn.Bit32Btest:
                {
                    if (!TryConjunction(arguments, out uint conjunction))
                    {
                        couldFold = false;
                        return null;
                    }

                    return conjunction != 0;
                }

            case BuiltIn.Bit32Lshift:
                {
                    if (!TryGetUnsigned(arguments, 0, out uint x) || !TryGetDisplacement(arguments, 1, out int disp))
                    {
                        couldFold = false;
                        return null;
                    }

                    return (double)Shift(x, disp);
                }

            case BuiltIn.Bit32Rshift:
                {
                    if (!TryGetUnsigned(arguments, 0, out uint x) || !TryGetDisplacement(arguments, 1, out int disp))
                    {
                        couldFold = false;
                        return null;
                    }

                    return (double)Shift(x, -(long)disp);
                }

            case BuiltIn.Bit32Lrotate:
                {
                    if (!TryGetUnsigned(arguments, 0, out uint x) || !TryGetDisplacement(arguments, 1, out int disp))
                    {
                        couldFold = false;
                        return null;
                    }

                    return (double)Rotate(x, disp);
                }

            case BuiltIn.Bit32Rrotate:
                {
                    if (!TryGetUnsigned(arguments, 0, out uint x) || !TryGetDisplacement(arguments, 1, out int disp))
                    {
                        couldFold = false;
                        return null;
                    }

                    return (double)Rotate(x, -(long)disp);
                }

            case BuiltIn.Bit32Extract:
                {
                    if (
                        !TryGetUnsigned(arguments, 0, out uint n)
                        || !TryGetField(arguments, 1, out int field, out int width)
                    )
                    {
                        couldFold = false;
                        return null;
                    }

                    return (double)((n >> field) & Mask(width));
                }

            case BuiltIn.Bit32Replace:
                {
                    if (
                        !TryGetUnsigned(arguments, 0, out uint n)
                        || !TryGetUnsigned(arguments, 1, out uint v)
                        || !TryGetField(arguments, 2, out int field, out int width)
                    )
                    {
                        couldFold = false;
                        return null;
                    }

                    uint mask = Mask(width);
                    n &= ~(mask << field);
                    n |= (v & mask) << field;
                    return (double)n;
                }

            case BuiltIn.Bit32CountLZ:
                {
                    if (!TryGetUnsigned(arguments, 0, out uint x))
                    {
                        couldFold = false;
                        return null;
                    }

                    return (double)System.Numerics.BitOperations.LeadingZeroCount(x);
                }

            case BuiltIn.Bit32CountRZ:
                {
                    if (!TryGetUnsigned(arguments, 0, out uint x))
                    {
                        couldFold = false;
                        return null;
                    }

                    return (double)System.Numerics.BitOperations.TrailingZeroCount(x);
                }

            case BuiltIn.ToNumber:
                {
                    if (arguments.Length < 1 || arguments[0] is not string s)
                    {
                        couldFold = false;
                        return null;
                    }

                    // Luau parses a decimal literal itself, so neither the host culture nor its
                    // thousands separator may decide what the folded value is.
                    if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double result))
                    {
                        return result;
                    }

                    couldFold = false;
                    return null;
                }

            case BuiltIn.ToString:
                {
                    if (arguments.Length < 1 || arguments[0] is not double d)
                    {
                        couldFold = false;
                        return null;
                    }

                    return LuauNumberText.FromDouble(d);
                }

            case BuiltIn.Bit32ByteSwap:
                {
                    if (!TryGetUnsigned(arguments, 0, out uint x))
                    {
                        couldFold = false;
                        return null;
                    }

                    return (double)((x >> 24) | ((x >> 8) & 0xFF00) | ((x << 8) & 0xFF0000) | (x << 24));
                }

            case BuiltIn.MathClamp:
                {
                    if (arguments.Length < 3
                        || arguments[0] is not double x
                        || arguments[1] is not double min
                        || arguments[2] is not double max)
                    {
                        couldFold = false;
                        return null;
                    }

                    return Math.Clamp(x, min, max);
                }

            case BuiltIn.MathSign:
                {
                    if (arguments.Length < 1 || arguments[0] is not double d)
                    {
                        couldFold = false;
                        return null;
                    }

                    return (double)Math.Sign(d);
                }

            case BuiltIn.MathRound:
                {
                    if (arguments.Length < 1 || arguments[0] is not double d)
                    {
                        couldFold = false;
                        return null;
                    }

                    return Math.Round(d);
                }

            case BuiltIn.MathFrexp: // this function dude
                {
                    if (arguments.Length < 1 || arguments[0] is not double d)
                    {
                        couldFold = false;
                        return null;
                    }

                    if (double.IsInfinity(d) || double.IsNaN(d) || d == 0)
                    {
                        return (d, 0.0);
                    }

                    int exponent = (int)Math.Floor(Math.Log(Math.Abs(d), 2)) + 1;
                    double mantissa = d / Math.Pow(2, exponent);

                    return (mantissa, (double)exponent);
                }

            case BuiltIn.MathLdexp:
                {
                    if (arguments.Length < 2 || arguments[0] is not double m || arguments[1] is not double e)
                    {
                        couldFold = false;
                        return null;
                    }

                    return m * Math.Pow(2, e);
                }

            case BuiltIn.StringLen:
                {
                    if (arguments.Length < 1 || arguments[0] is not string s)
                    {
                        couldFold = false;
                        return null;
                    }

                    return (double)s.Length;
                }

            case BuiltIn.StringSub:
                {
                    if (arguments.Length < 2 || arguments[0] is not string s || arguments[1] is not double di)
                    {
                        couldFold = false;
                        return null;
                    }

                    int i = (int)di;
                    int j = arguments.Length > 2 && arguments[2] is double dj ? (int)dj : -1;

                    if (i < 0)
                    {
                        i = s.Length + i + 1;
                    }

                    if (j < 0)
                    {
                        j = s.Length + j + 1;
                    }

                    if (i < 1)
                    {
                        i = 1;
                    }

                    if (j > s.Length)
                    {
                        j = s.Length;
                    }

                    return i > j ? "" : s.Substring(i - 1, j - i + 1);
                }

            case BuiltIn.StringChar:
                {
                    var chars = new char[arguments.Length];

                    for (var i = 0; i < arguments.Length; i++)
                    {
                        if (arguments[i] is double d && d >= 0 && d <= 255)
                        {
                            chars[i] = (char)(int)d;
                        }
                        else
                        {
                            couldFold = false;
                            return null;
                        }
                    }

                    return new string(chars);
                }

            case BuiltIn.StringByte:
                {
                    if (arguments.Length < 1 || arguments[0] is not string s)
                    {
                        couldFold = false;
                        return null;
                    }

                    int i = arguments.Length > 1 && arguments[1] is double di ? (int)di : 1;
                    int j = arguments.Length > 2 && arguments[2] is double dj ? (int)dj : i;

                    if (i < 0)
                    {
                        i = s.Length + i + 1;
                    }

                    if (j < 0)
                    {
                        j = s.Length + j + 1;
                    }

                    if (i < 1)
                    {
                        i = 1;
                    }

                    if (j > s.Length)
                    {
                        j = s.Length;
                    }

                    if (i > j)
                    {
                        return null;
                    }

                    if (i == j && i >= 1 && i <= s.Length)
                    {
                        return (double)s[i - 1];
                    }

                    couldFold = false;
                    return null;
                }

            case BuiltIn.MathLerp:
                {
                    if (arguments.Length < 3
                        || arguments[0] is not double a
                        || arguments[1] is not double b
                        || arguments[2] is not double t)
                    {
                        couldFold = false;
                        return null;
                    }

                    return a + (b - a) * t;
                }

            default:
                couldFold = false;
                return null;
        }
    }

    /// <summary>
    /// Converts an operand the way Luau's <c>luaL_checkunsigned</c> does :
    /// truncate towards zero, then keep the low 32 bits.
    /// Operands that do not fit a 64-bit signed integer, NaN and the infinities included,
    /// reach the VM's conversion out of range and yield the 'integer indefinite' value,
    /// whose low 32 bits are all zeroes.
    /// </summary>
    private static bool TryToUnsigned(object? argument, out uint value)
    {
        value = 0;

        if (argument is not double number)
        {
            return false;
        }

        var truncated = Math.Truncate(number);

        if (double.IsNaN(truncated) || truncated is < -9223372036854775808.0 or >= 9223372036854775808.0)
        {
            return true;
        }

        value = unchecked((uint)(long)truncated);
        return true;
    }

    /// <summary>
    /// Converts an operand the way Luau's <c>luaL_checkinteger</c> does, used for shift
    /// and rotate displacements as well as fields and widths. Out-of-range operands
    /// yield the 32-bit 'integer indefinite' value, as they do in the VM.
    /// </summary>
    private static bool TryToInteger(object? argument, out int value)
    {
        value = 0;

        if (argument is not double number)
        {
            return false;
        }

        var truncated = Math.Truncate(number);

        if (double.IsNaN(truncated) || truncated is < int.MinValue or > int.MaxValue)
        {
            value = int.MinValue;
            return true;
        }

        value = (int)truncated;
        return true;
    }

    private static bool TryGetUnsigned(object?[] arguments, int index, out uint value)
    {
        value = 0;
        return index < arguments.Length && TryToUnsigned(arguments[index], out value);
    }

    private static bool TryGetDisplacement(object?[] arguments, int index, out int value)
    {
        value = 0;
        return index < arguments.Length && TryToInteger(arguments[index], out value);
    }

    /// <summary>
    /// Reads the <c>field</c> and optional <c>width</c> pair of
    /// <c>bit32.extract</c> / <c>bit32.replace</c>, mirroring Luau's <c>fieldargs</c>.
    /// Out-of-range pairs make Luau raise, so they cannot be folded.
    /// </summary>
    private static bool TryGetField(object?[] arguments, int index, out int field, out int width)
    {
        width = 1;

        if (!TryGetDisplacement(arguments, index, out field))
        {
            return false;
        }

        // the width is optional and defaults to 1, including when it is passed as nil
        return (index + 1 >= arguments.Length
                || arguments[index + 1] is null
                || TryToInteger(arguments[index + 1], out width))
            && field >= 0 && width > 0 && field + width <= 32;
    }

    private static uint Mask(int width)
    {
        return width == 32 ? 0xFFFFFFFF : (1u << width) - 1;
    }

    /// <summary>
    /// Shifts left by <paramref name="displacement" />, or right when it is negative,
    /// yielding zero once the displacement shifts every bit out.
    /// </summary>
    private static uint Shift(uint value, long displacement)
    {
        if (displacement < 0)
        {
            var magnitude = -displacement;

            return magnitude >= 32 ? 0 : value >> (int)magnitude;
        }

        return displacement >= 32 ? 0 : value << (int)displacement;
    }

    private static uint Rotate(uint value, long displacement)
    {
        var magnitude = (int)(displacement & 31);

        return magnitude == 0 ? value : (value << magnitude) | (value >> (32 - magnitude));
    }

    private static bool TryConjunction(object?[] arguments, out uint conjunction)
    {
        conjunction = 0xFFFFFFFF;

        foreach (var argument in arguments)
        {
            if (!TryToUnsigned(argument, out uint operand))
            {
                return false;
            }

            conjunction &= operand;
        }

        return true;
    }
}