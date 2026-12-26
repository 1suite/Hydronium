using Hydronium.Core;
using Hydronium.Core.Instructions;

namespace Hydronium.Emitters.Luau;

// A key that is already the text of an identifier reads better with the dot form:
// `t.x` over `t["x"]`. Everything here answers whether a key may be printed that
// way, which both the planner (table literals) and the writer (index writes) ask.
internal static class LuauFieldNames
{
    // Words that cannot be printed as a field name or a plain identifier.
    private static readonly HashSet<string> Keywords =
    [
        "and", "break", "continue", "do", "else", "elseif", "end", "export", "false",
        "for", "function", "if", "in", "local", "nil", "not", "or", "repeat",
        "return", "then", "true", "type", "typeof", "until", "while",
    ];

    // Whether the text is a word the output cannot use as an identifier at all, so a
    // generated local name never reads as one.
    public static bool IsKeyword(string value)
    {
        return Keywords.Contains(value);
    }

    public static bool IsIdentifierStart(char character)
    {
        return character is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or '_';
    }

    public static bool IsIdentifierPart(char character)
    {
        return IsIdentifierStart(character) || character is >= '0' and <= '9';
    }

    public static bool IsFieldName(string value)
    {
        return value.Length != 0
            && !Keywords.Contains(value)
            && IsIdentifierStart(value[0])
            && value.Skip(1).All(IsIdentifierPart);
    }

    // The name the value reads as when it is a string literal fit for a field, so
    // `key.GetFieldName()` style accessors stay in one place.
    public static string? Of(Variable key)
    {
        return key.IsFinalized
            && key.GetWriteLocation() is LoadStringInstruction loadString
            && IsFieldName(loadString.Value)
                ? loadString.Value
                : null;
    }

    // The same question asked of text that is already rendered: a folded key only
    // reaches the writer as the quoted literal it prints, never as the instruction
    // that loaded it.
    public static string? FromText(string text)
    {
        return text.Length >= 2 && text[0] == '"' && text[^1] == '"' && IsFieldName(text[1..^1])
            ? text[1..^1]
            : null;
    }
}