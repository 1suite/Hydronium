namespace Hydronium.Core.Analysis;

// How a call site's target is known. Direct calls name a closure, builtins name
// a library function or a global, methods are looked up on a metatable, and
// anything else is unresolved: the last two may reach any closure whose address
// was taken by the program.
/// <summary>
/// What kind of target a call site has.
/// </summary>
public enum CallSiteKind
{
    /// <summary>
    /// A call whose callee is a closure the analysis could name.
    /// </summary>
    Direct,

    /// <summary>
    /// A call whose callee is a global or a builtin, not a closure of this program.
    /// </summary>
    Builtin,

    /// <summary>
    /// A method call (<c>userdata:method(...)</c>), whose target comes from a metatable.
    /// </summary>
    Method,

    /// <summary>
    /// A call whose callee could not be named, such as one through a phi, a parameter or a reassigned cell.
    /// </summary>
    Unresolved
}