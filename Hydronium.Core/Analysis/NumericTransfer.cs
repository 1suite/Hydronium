using static Hydronium.Core.Analysis.NumericRange;

namespace Hydronium.Core.Analysis;

// Arithmetic here is binary64 only. In particular, a successful operator on unknown
// operands could be a metamethod, and even a numeric result would have arbitrary bounds.
internal static class NumericTransfer
{
    internal static NumericRange Binary(Operator op, NumericRange x, NumericRange y)
    {
        if (x.IsUnreachable || y.IsUnreachable)
        {
            return Unreachable;
        }

        if (op == Operator.Pow)
        {
            return Power(x, y);
        }

        if (!x.HasOrderedValues || !y.HasOrderedValues)
        {
            return Constant(double.NaN);
        }

        if (op == Operator.Mod)
        {
            return Modulo(x, y);
        }

        if (x.TryGetConstant(out var a) && y.TryGetConstant(out var b))
        {
            var value = Evaluate(op, a, b);

            return Constant(value, Exact(op, x, y));
        }

        if (op is Operator.Divide or Operator.FloorDivide && y.Lower <= 0 && y.Upper >= 0)
        {
            var invalid = x.MayBeNaN || y.MayBeNaN || x.MayBeInfinity && y.MayBeInfinity
                || x.MayBeNegativeZero || x.MayBePositiveZero;

            return Interval(double.NegativeInfinity, double.PositiveInfinity, op == Operator.Divide, false, invalid);
        }

        // The rounded operations are monotone on each sign quadrant. With a fixed
        // divisor sign their extrema occur at corners; floor is monotone too. Do not
        // replace these operations with real-number identities or multiply by 1/y.
        if (x.MayBeInfinity || y.MayBeInfinity)
        {
            return Unknown;
        }

        var ll = Evaluate(op, x.Lower, y.Lower);
        var lu = Evaluate(op, x.Lower, y.Upper);
        var ul = Evaluate(op, x.Upper, y.Lower);
        var uu = Evaluate(op, x.Upper, y.Upper);
        var lower = Math.Min(Math.Min(ll, lu), Math.Min(ul, uu));
        var upper = Math.Max(Math.Max(ll, lu), Math.Max(ul, uu));
        var exact = Exact(op, x, y);
        var fractional = op != Operator.FloorDivide
            && !exact
            && (op == Operator.Divide || x.MayBeFractional || y.MayBeFractional);

        return Interval(lower, upper, fractional, exact, x.MayBeNaN || y.MayBeNaN);
    }

    private static double Evaluate(Operator op, double x, double y)
    {
        return op switch
        {
            Operator.Plus => x + y,
            Operator.Minus => x - y,
            Operator.Multiply => x * y,
            Operator.Divide => x / y,
            Operator.FloorDivide => Math.Floor(x / y),
            _ => throw new ArgumentOutOfRangeException(nameof(op)),
        };
    }

    // Two 54-bit signed inputs and their product fit in Int128. Testing the exact
    // endpoints avoids certifying e.g. (2^53 + 1) just because it rounds to 2^53.
    private static bool Exact(Operator op, NumericRange x, NumericRange y)
    {
        if (!x.IsExactInteger || !y.IsExactInteger)
        {
            return false;
        }

        var a = (Int128)x.Lower;
        var b = (Int128)x.Upper;
        var c = (Int128)y.Lower;
        var d = (Int128)y.Upper;
        var limit = (Int128)ExactLimit;

        return op switch
        {
            Operator.Plus => a + c >= -limit && b + d <= limit,
            Operator.Minus => a - d >= -limit && b - c <= limit,
            Operator.Multiply => Int128.Max(-a, b) * Int128.Max(-c, d) <= limit,
            Operator.Divide or Operator.FloorDivide =>
                c == d && c != 0 && (Int128.Abs(c) == 1 || a == b && a % c == 0),
            _ => false,
        };
    }

    private static NumericRange Modulo(NumericRange x, NumericRange y)
    {
        if (y.Lower == 0 && y.Upper == 0)
        {
            return Constant(double.NaN);
        }

        // A nonintegral constant can still have an exact floor remainder. Enclose
        // both separately rounded and contracted multiply-subtract, as well as a
        // sign-adjusted fmod implementation. Never infer the sign of a zero here.
        if (x.TryGetConstant(out var a)
            && y.TryGetConstant(out var b)
            && double.IsFinite(a)
            && double.IsFinite(b))
        {
            var quotient = Math.Floor(a / b);
            var remainder = a % b;

            if (remainder != 0 && double.IsNegative(remainder) != double.IsNegative(b))
            {
                remainder += b;
            }

            var separate = a - quotient * b;
            var fused = Math.FusedMultiplyAdd(-quotient, b, a);
            var exact = x.IsExactInteger
                && y.IsExactInteger
                && Math.Abs(a) <= ExactLimit / 2
                && Math.Abs(b) <= ExactLimit / 2;
            var result = Constant(separate, exact)
                .Join(Constant(fused, exact))
                .Join(Constant(remainder, exact));

            return result.Lower == 0 || result.Upper == 0
                ? result.Join(Interval(0, 0, false, exact))
                : result;
        }

        // Luau uses floor remainder, not C# %. For small integer operands division
        // cannot round across the next integer: the gap is at least 1/|y| and the
        // rounding error is <= |x/y| * 2^-53. The product is <= |x|+|y|, also exact.
        // Outside this proof even a finite input can overflow x/y or the product;
        // the usual mathematical bound by |y| is then unsafe.
        var magnitude = Math.Max(-y.Lower, y.Upper);

        if (!x.IsIntegral
            || !y.IsIntegral
            || Math.Max(-x.Lower, x.Upper) > ExactLimit / 2
            || magnitude > ExactLimit / 2)
        {
            return Unknown;
        }

        var zero = y.MayBeNegativeZero || y.MayBePositiveZero;

        return Interval(
            Math.Min(0, y.Lower + 1),
            Math.Max(0, y.Upper - 1),
            false,
            x.IsExactInteger && y.IsExactInteger,
            zero);
    }

    private static NumericRange Power(NumericRange x, NumericRange y)
    {
        // No general libm accuracy assumption. Keep identities, squares and small
        // nonnegative integer powers only where every product is exact.
        if (!y.TryGetConstant(out var exponent))
        {
            return Unknown;
        }

        if (exponent == 0 || exponent == 1)
        {
            return exponent == 0 ? Constant(1, true) : x;
        }

        if (exponent == 2)
        {
            var magnitude = x.Absolute();

            return Binary(Operator.Multiply, magnitude, magnitude);
        }

        if (!x.IsExactInteger || !y.IsExactInteger || exponent is < 3 or > 53 || !x.TryGetConstant(out var number))
        {
            return Unknown;
        }

        var result = Constant(1, true);

        for (var i = 0; i < exponent; i++)
        {
            result = Binary(Operator.Multiply, result, Constant(number, true));

            if (!result.IsExactInteger)
            {
                return Unknown;
            }
        }

        return result;
    }

    internal static NumericRange Select(NumericRange x, NumericRange y, bool min)
    {
        // NaN handling differs by operand order. The result is still one of the inputs.
        if (x.MayBeNaN || y.MayBeNaN)
        {
            return x.Join(y);
        }

        var lower = min ? Math.Min(x.Lower, y.Lower) : Math.Max(x.Lower, y.Lower);
        var upper = min ? Math.Min(x.Upper, y.Upper) : Math.Max(x.Upper, y.Upper);

        return Interval(lower, upper, x.MayBeFractional || y.MayBeFractional, x.IsExactInteger && y.IsExactInteger);
    }

    internal static NumericRange Clamp(NumericRange x, NumericRange min, NumericRange max)
    {
        if (min.MayBeNaN || max.MayBeNaN || min.Lower > max.Upper)
        {
            return Unknown;
        }

        // A NaN input can survive both comparisons; only ordered values are bounded.
        return Interval(min.Lower, max.Upper, x.MayBeFractional || min.MayBeFractional || max.MayBeFractional,
            x.IsExactInteger && min.IsExactInteger && max.IsExactInteger, x.MayBeNaN);
    }

    internal static NumericRange Round(NumericRange value, Func<double, double> operation)
    {
        return value.IsUnreachable
            ? Unreachable
            : value.TryGetConstant(out var number)
            ? Constant(operation(number), value.IsExactInteger)
            : Interval(operation(value.Lower), operation(value.Upper), false, value.IsExactInteger, value.MayBeNaN);
    }

    // A null result means both edges are possible. Even an otherwise proven true
    // ordered comparison must still admit its false edge if either operand can be NaN.
    internal static bool? Compare(Operator op, NumericRange x, NumericRange y)
    {
        var nan = x.MayBeNaN || y.MayBeNaN;
        var ordered = x.HasOrderedValues && y.HasOrderedValues;

        return op switch
        {
            Operator.GreaterThan => Compare(Operator.LessThan, y, x),
            Operator.GreaterThanOrEqual => Compare(Operator.LessThanOrEqual, y, x),
            Operator.NotEqual => !Compare(Operator.EqualEqual, x, y),
            Operator.EqualEqual when !ordered || x.Upper < y.Lower || y.Upper < x.Lower => false,
            Operator.EqualEqual when !nan && x.Lower == x.Upper && y.Lower == y.Upper => true,
            Operator.LessThan when !ordered || x.Lower >= y.Upper => false,
            Operator.LessThan when !nan && x.Upper < y.Lower => true,
            Operator.LessThanOrEqual when !ordered || x.Lower > y.Upper => false,
            Operator.LessThanOrEqual when !nan && x.Upper <= y.Lower => true,
            _ => null,
        };
    }
}