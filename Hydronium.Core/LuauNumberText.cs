using System.Globalization;

namespace Hydronium.Core;

/// <summary>
/// Renders a number as the text a Luau program sees when it turns that number into a string.
/// </summary>
/// <remarks>
/// Every place that folds a number into program text goes through here, so the shape of the text
/// is decided once. A folded constant becomes part of the emitted Luau, which means it may not
/// depend on the culture of the machine that compiled it: with a comma-decimal culture,
/// <c>2.5 .. "!"</c> and <c>tostring(2.5)</c> used to fold to "2,5!" and "2,5".
/// </remarks>
internal static class LuauNumberText
{
    /// <summary>
    /// Formats <paramref name="value"/> as Luau would print it.
    /// </summary>
    /// <param name="value">The number to format.</param>
    /// <returns>The text of the number.</returns>
    public static string FromDouble(double value)
    {
        return value.ToString("R", CultureInfo.InvariantCulture);
    }
}