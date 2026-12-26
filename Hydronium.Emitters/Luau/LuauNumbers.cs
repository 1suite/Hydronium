using System.Globalization;

namespace Hydronium.Emitters.Luau;

internal static class LuauNumbers
{
    internal static string Double(double value)
    {
        if (!double.IsFinite(value))
        {
            return IWriter.Double(value);
        }

        double magnitude = Math.Abs(value);
        string text = Decimal(magnitude);

        // Loretta reads unsuffixed hex as signed, Luau as unsigned. The upper bound
        // is exclusive because converting long.MaxValue to double rounds up to 2^63.
        if (double.IsInteger(magnitude) && magnitude < (double)long.MaxValue)
        {
            text = ShorterInteger(text, (long)magnitude);
        }

        return double.IsNegative(value) ? $"-{text}" : text;
    }

    internal static string Integer(long value)
    {
        // Luau accepts a full 64-bit bit pattern in hex, but not 2^63 in decimal.
        if (value == long.MinValue)
        {
            return "0x8000000000000000i";
        }

        // Exponents are not valid before 'i'. Never round an integer through double.
        long magnitude = Math.Abs(value);
        string text = ShorterInteger(magnitude.ToString(CultureInfo.InvariantCulture), magnitude);

        return value < 0 ? $"-{text}i" : text + "i";
    }

    private static string ShorterInteger(string text, long magnitude)
    {
        // Below ten decimal digits the two-character prefix eats any saving.
        if (text.Length < 10)
        {
            return text;
        }

        string hex = "0x" + magnitude.ToString("x", CultureInfo.InvariantCulture);

        return hex.Length < text.Length ? hex : text;
    }

    private static string Decimal(double magnitude)
    {
        // R gives the shortest round-tripping digits. Shift the point in text, not
        // by scaling the value, which could round it again or underflow a subnormal.
        string text = magnitude.ToString("R", CultureInfo.InvariantCulture);
        int e = text.IndexOf('E');

        if (e < 0)
        {
            if (text.Length > 1 && text[0] == '0')
            {
                text = text[1..];
            }

            // An exponent needs at least 'e3' or 'e-4' in place of the zeros.
            if (!text.EndsWith("000", StringComparison.Ordinal) && !text.StartsWith(".000", StringComparison.Ordinal))
            {
                return text;
            }
        }

        int exponent = e < 0 ? 0 : int.Parse(text.AsSpan(e + 1), CultureInfo.InvariantCulture);
        string digits = e < 0 ? text : text[..e];
        int point = digits.IndexOf('.');

        if (point >= 0)
        {
            exponent -= digits.Length - point - 1;
            digits = digits.Remove(point, 1).TrimStart('0');
        }

        string significant = digits.TrimEnd('0');
        exponent += digits.Length - significant.Length;

        string compact = significant + "e" + exponent.ToString(CultureInfo.InvariantCulture);

        return e >= 0 || compact.Length < text.Length ? compact : text;
    }
}