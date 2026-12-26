namespace Hydronium.Core.Analysis;

/// <summary>
/// Possible routes by which a reference becomes visible outside its defining invocation.
/// </summary>
[Flags]
public enum EscapeReason
{
    /// <summary>
    /// No known route out of the invocation.
    /// </summary>
    None = 0,

    /// <summary>
    /// Returned to the caller.
    /// </summary>
    Return = 1 << 0,

    /// <summary>
    /// Passed to another function, including an implicit receiver or iterator argument.
    /// </summary>
    Argument = 1 << 1,

    /// <summary>
    /// Published to the global environment.
    /// </summary>
    Global = 1 << 2,

    /// <summary>
    /// Shared through a captured cell.
    /// </summary>
    Capture = 1 << 3,

    /// <summary>
    /// Reachable through an exposed table or a load of its contents.
    /// </summary>
    Aggregate = 1 << 4,

    /// <summary>
    /// Exposed to a call without a non-retention guarantee.
    /// </summary>
    UnknownCall = 1 << 5,

    /// <summary>
    /// Potentially passed to user code through implicit dispatch.
    /// </summary>
    Metamethod = 1 << 6,

    /// <summary>
    /// Already external or of unknown provenance, including implicit variadic values.
    /// </summary>
    External = 1 << 7,

    /// <summary>
    /// Read by an instruction without known escape semantics.
    /// </summary>
    Unknown = 1 << 8
}