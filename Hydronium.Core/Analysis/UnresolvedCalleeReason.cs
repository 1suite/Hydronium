namespace Hydronium.Core.Analysis;

// Why a call target could not be named statically. Consumers that need to stay
// conservative (heat propagation, inlining) can branch on the reason instead of
// treating every unknown callee alike, and none of them are silently dropped.
/// <summary>
/// Why the target of a call site could not be resolved to a closure.
/// </summary>
public enum UnresolvedCalleeReason
{
    /// <summary>
    /// The target was resolved; this is the value used for a resolved call site.
    /// </summary>
    None,

    /// <summary>
    /// The callee variable has no write location, so nothing is known about it.
    /// </summary>
    NotFinalized,

    /// <summary>
    /// The callee is written by an instruction that has been removed from the IR.
    /// </summary>
    Dead,

    /// <summary>
    /// The callee is a cell load whose cell has no single closure value stored in it.
    /// </summary>
    CalleeIsCell,

    /// <summary>
    /// The callee is a parameter of the enclosing closure.
    /// </summary>
    CalleeIsParameter,

    /// <summary>
    /// The callee is a global, such as a library function or an unknown external.
    /// </summary>
    CalleeIsGlobal,

    /// <summary>
    /// The call is a method call, so the target comes from the userdata's metatable.
    /// </summary>
    CalleeIsMethod,

    /// <summary>
    /// The callee merges several values through a phi.
    /// </summary>
    CalleeIsPhi,

    /// <summary>
    /// The call forwards variadic values, so its target cannot be inlined even when it can be named.
    /// </summary>
    CalleeIsVariadic,

    /// <summary>
    /// The target closure has been torn down, leaving no body to follow.
    /// </summary>
    CalleeTornDown,

    /// <summary>
    /// The callee is written by some other kind of instruction, such as a table read.
    /// </summary>
    CalleeIsOther
}