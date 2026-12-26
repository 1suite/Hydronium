namespace Hydronium.Core.Analysis;

/// <summary>
/// Possible runtime tags for a Luau value. A union describes alternatives, not conversions.
/// </summary>
[Flags]
public enum RuntimeTypes
{
    /// <summary>
    /// No values; the initial state of a dataflow join.
    /// </summary>
    None = 0,

    /// <summary>
    /// The nil value.
    /// </summary>
    Nil = 1 << 0,

    /// <summary>
    /// True or false.
    /// </summary>
    Boolean = 1 << 1,

    /// <summary>
    /// A double-precision Luau number.
    /// </summary>
    Number = 1 << 2,

    /// <summary>
    /// A byte string.
    /// </summary>
    String = 1 << 3,

    /// <summary>
    /// A table, possibly with a metatable.
    /// </summary>
    Table = 1 << 4,

    /// <summary>
    /// A function or closure.
    /// </summary>
    Function = 1 << 5,

    /// <summary>
    /// A coroutine.
    /// </summary>
    Thread = 1 << 6,

    /// <summary>
    /// Host userdata.
    /// </summary>
    Userdata = 1 << 7,

    /// <summary>
    /// A mutable buffer.
    /// </summary>
    Buffer = 1 << 8,

    /// <summary>
    /// A native vector.
    /// </summary>
    Vector = 1 << 9,

    /// <summary>
    /// An integer literal with the distinct <c>integer</c> library tag, not a double.
    /// </summary>
    Integer = 1 << 10,

    /// <summary>
    /// Any runtime value.
    /// </summary>
    Unknown = Nil | Boolean | Number | String | Table | Function | Thread | Userdata | Buffer | Vector | Integer
}