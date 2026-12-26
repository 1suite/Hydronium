namespace Hydronium.Core.Analysis;

/// <summary>
/// A closed binary64 interval plus NaN, zero signs and integer proofs. The default value is
/// unreachable. This describes Luau numbers, not the separate <c>integer</c> library type.
/// </summary>
public readonly record struct NumericRange
{
    // All integers in this closed interval are representable, but adding one at the
    // positive endpoint can round back to it. Never test a rounded result alone.
    internal const double ExactLimit = 9007199254740992d;

    private NumericRange(
        double lower,
        double upper,
        bool fractional,
        bool exact,
        bool nan,
        bool negativeZero,
        bool positiveZero)
    {
        Lower = lower;
        Upper = upper;
        HasOrderedValues = lower <= upper;
        MayBeNaN = nan;
        MayBeFractional = HasOrderedValues
            && fractional
            && (lower != upper || double.IsFinite(lower) && !double.IsInteger(lower));
        MayBeNegativeZero = lower <= 0 && upper >= 0 && negativeZero;
        MayBePositiveZero = lower <= 0 && upper >= 0 && positiveZero;
        IsExactInteger = exact && IsIntegral && lower >= -ExactLimit && upper <= ExactLimit;
    }

    /// <summary>
    /// No execution has reached this definition.
    /// </summary>
    public static NumericRange Unreachable => default;

    /// <summary>
    /// No numeric proof, including for non-number or foreign variables.
    /// </summary>
    public static NumericRange Unknown =>
        Interval(double.NegativeInfinity, double.PositiveInfinity, true, false, true);

    /// <summary>
    /// Inclusive minimum, meaningful only when <see cref="HasOrderedValues"/>.
    /// </summary>
    public double Lower { get; }

    /// <summary>
    /// Inclusive maximum, meaningful only when <see cref="HasOrderedValues"/>.
    /// </summary>
    public double Upper { get; }

    /// <summary>
    /// At least one non-NaN result is possible, including infinities.
    /// </summary>
    public bool HasOrderedValues { get; }

    /// <summary>
    /// Whether this is the empty set, distinct from a NaN-only result.
    /// </summary>
    public bool IsUnreachable => !HasOrderedValues && !MayBeNaN;

    /// <summary>
    /// NaN may occur, with no restriction on sign or payload.
    /// </summary>
    public bool MayBeNaN { get; }

    /// <summary>
    /// Either infinity may occur.
    /// </summary>
    public bool MayBeInfinity => HasOrderedValues && (double.IsInfinity(Lower) || double.IsInfinity(Upper));

    /// <summary>
    /// A finite, noninteger value may occur.
    /// </summary>
    public bool MayBeFractional { get; }

    /// <summary>
    /// The result may include IEEE negative zero.
    /// </summary>
    public bool MayBeNegativeZero { get; }

    /// <summary>
    /// The result may include IEEE positive zero.
    /// </summary>
    public bool MayBePositiveZero { get; }

    /// <summary>
    /// All possible values are finite.
    /// </summary>
    public bool IsFinite => HasOrderedValues && !MayBeInfinity && !MayBeNaN;

    /// <summary>
    /// All values are finite integers, possibly rounded or outside the consecutive integer range.
    /// </summary>
    public bool IsIntegral => IsFinite && !MayBeFractional;

    /// <summary>
    /// A stronger proof for literals, bounded integer sources, and exact integer operations
    /// in [-2^53, 2^53]. This is not a guarantee that a subsequent operation is exact.
    /// </summary>
    public bool IsExactInteger { get; }

    /// <summary>
    /// A single ordered value, including its zero sign; not a proof of arithmetic exactness.
    /// </summary>
    public bool IsSingleton =>
        HasOrderedValues && !MayBeNaN && Lower == Upper && !(MayBeNegativeZero && MayBePositiveZero);

    /// <summary>
    /// Returns a single known binary64 value when its sign and value are unambiguous.
    /// </summary>
    public bool TryGetConstant(out double value)
    {
        value = MayBeNegativeZero ? -0d : MayBePositiveZero ? 0d : Lower;
        return IsSingleton;
    }

    /// <summary>
    /// Tests membership including NaN, signed zeros and the finite integrality constraint.
    /// </summary>
    public bool Contains(double value)
    {
        return value switch
        {
            double.NaN => MayBeNaN,
            0 => double.IsNegative(value) ? MayBeNegativeZero : MayBePositiveZero,
            _ => HasOrderedValues && value >= Lower && value <= Upper
                && (MayBeFractional || !double.IsFinite(value) || double.IsInteger(value)),
        };
    }

    internal static NumericRange Constant(double value, bool exact = false)
    {
        return new(
            value,
            value,
            !double.IsInteger(value),
            exact,
            double.IsNaN(value),
            double.IsNegative(value),
            !double.IsNegative(value));
    }

    internal static NumericRange Interval(
        double lower,
        double upper,
        bool fractional,
        bool exact,
        bool nan = false)
    {
        return new(lower, upper, fractional, exact, nan, true, true);
    }

    internal static NumericRange Integers(double lower, double upper)
    {
        return new(lower, upper, false, true, false, false, true);
    }

    internal NumericRange Join(NumericRange other)
    {
        if (IsUnreachable || other.IsUnreachable)
        {
            return IsUnreachable ? other : this;
        }

        var lower = !HasOrderedValues
            ? other.Lower
            : !other.HasOrderedValues ? Lower : Math.Min(Lower, other.Lower);

        var upper = !HasOrderedValues
            ? other.Upper
            : !other.HasOrderedValues ? Upper : Math.Max(Upper, other.Upper);

        var crossesZero = lower < 0 && upper > 0;

        return new(
            lower,
            upper,
            MayBeFractional || other.MayBeFractional,
            IsExactInteger && other.IsExactInteger,
            MayBeNaN || other.MayBeNaN,
            crossesZero || MayBeNegativeZero || other.MayBeNegativeZero,
            crossesZero || MayBePositiveZero || other.MayBePositiveZero);
    }

    internal NumericRange Restrict(double min, double max)
    {
        var lower = Math.Max(Lower, min);
        var upper = Math.Min(Upper, max);

        return HasOrderedValues && lower <= upper
            ? new(lower, upper, MayBeFractional, IsExactInteger, false, MayBeNegativeZero, MayBePositiveZero)
            : Unreachable;
    }

    internal NumericRange Negate()
    {
        return new(-Upper, -Lower, MayBeFractional, IsExactInteger, MayBeNaN, MayBePositiveZero, MayBeNegativeZero);
    }

    internal NumericRange Absolute()
    {
        return new(
            Lower <= 0 && Upper >= 0 ? 0 : Math.Min(Math.Abs(Lower), Math.Abs(Upper)),
            Math.Max(Math.Abs(Lower), Math.Abs(Upper)),
            MayBeFractional,
            IsExactInteger,
            MayBeNaN,
            false,
            true);
    }
}