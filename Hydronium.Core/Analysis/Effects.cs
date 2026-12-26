namespace Hydronium.Core.Analysis;

/// <summary>
/// Possible effects, including those of implicitly invoked code. The general memory bits
/// include globals, captured cells and buffers; the corresponding specific bits refine them.
/// </summary>
[Flags]
public enum Effects
{
    /// <summary>
    /// No modeled effect.
    /// </summary>
    None = 0,

    /// <summary>
    /// Reads mutable memory, including table contents or metadata.
    /// </summary>
    ReadMemory = 1 << 0,

    /// <summary>
    /// Modifies mutable memory.
    /// </summary>
    WriteMemory = 1 << 1,

    /// <summary>
    /// Reads a global binding.
    /// </summary>
    ReadGlobal = 1 << 2,

    /// <summary>
    /// Writes a global binding.
    /// </summary>
    WriteGlobal = 1 << 3,

    /// <summary>
    /// Reads a captured cell.
    /// </summary>
    ReadCell = 1 << 4,

    /// <summary>
    /// Writes a captured cell.
    /// </summary>
    WriteCell = 1 << 5,

    /// <summary>
    /// Reads bytes from a buffer.
    /// </summary>
    ReadBuffer = 1 << 6,

    /// <summary>
    /// Writes bytes into a buffer.
    /// </summary>
    WriteBuffer = 1 << 7,

    /// <summary>
    /// Creates a heap value, including a dynamically constructed string.
    /// </summary>
    Allocate = 1 << 8,

    /// <summary>
    /// Performs a call, even to a known builtin.
    /// </summary>
    Call = 1 << 9,

    /// <summary>
    /// Can perform an unmodeled external operation.
    /// </summary>
    UnknownExternal = 1 << 10,

    /// <summary>
    /// Can dispatch through a metamethod.
    /// </summary>
    Metamethod = 1 << 11,

    /// <summary>
    /// Can raise a Luau error, excluding resource exhaustion.
    /// </summary>
    Throw = 1 << 12,

    /// <summary>
    /// Can suspend the running coroutine.
    /// </summary>
    Yield = 1 << 13,

    /// <summary>
    /// Can produce a result that varies even with the same inputs and memory.
    /// </summary>
    Nondeterministic = 1 << 14,

    /// <summary>
    /// Can inspect runtime or host state beyond ordinary program memory.
    /// </summary>
    ObserveRuntime = 1 << 15,

    /// <summary>
    /// Can invoke arbitrary user code, explicitly or implicitly.
    /// </summary>
    InvokeUserCode = 1 << 16,

    /// <summary>
    /// Nothing is ruled out.
    /// </summary>
    All = ReadMemory | WriteMemory | ReadGlobal | WriteGlobal | ReadCell | WriteCell | ReadBuffer | WriteBuffer
        | Allocate | Call | UnknownExternal | Metamethod | Throw | Yield | Nondeterministic | ObserveRuntime | InvokeUserCode
}