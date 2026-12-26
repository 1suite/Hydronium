namespace Hydronium.Core.Analysis;

// The outcome of naming a call's target: a closure, or the reason it could not
// be named. `IsCrossClosure` marks targets read from another closure's scope.
/// <summary>
/// The resolved target of a call site, or the reason it could not be resolved.
/// </summary>
/// <param name="Callee">Target closure, when resolved.</param>
/// <param name="Reason">Why the target could not be resolved or inlined.</param>
/// <param name="IsCrossClosure">Whether the target is read from another closure's scope.</param>
public readonly record struct ResolvedCallee(
    Closure? Callee,
    UnresolvedCalleeReason Reason,
    bool IsCrossClosure)
{
    // A named target can still carry a `Reason`; resolved means a closure was named.
    /// <summary>
    /// Whether a target closure was named.
    /// </summary>
    public bool IsResolved => Callee is not null;

    /// <summary>
    /// An unresolved result carrying <paramref name="reason"/>.
    /// </summary>
    /// <param name="reason">Why the target could not be resolved.</param>
    /// <returns>The unresolved result.</returns>
    public static ResolvedCallee Unresolved(UnresolvedCalleeReason reason)
    {
        return new(null, reason, false);
    }
}