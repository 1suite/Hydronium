namespace Hydronium.Core.Analysis;

// Unresolved sites keep their reason: they can reach any closure whose address
// escaped, which is what the cost model spreads indirect heat over.
/// <summary>
/// A call instruction, the closure and block it belongs to, and what is known about its target.
/// </summary>
/// <param name="Caller">Closure containing the call.</param>
/// <param name="Block">Block containing the call.</param>
/// <param name="Instruction">The call instruction.</param>
/// <param name="Kind">Kind of target the call has.</param>
/// <param name="Callee">Target closure for direct calls.</param>
/// <param name="Reason">Why the target could not be resolved.</param>
/// <param name="IsCrossClosure">Whether the target is read from another closure's scope.</param>
public sealed record CallSite(
    Closure Caller,
    BasicBlock Block,
    Instruction Instruction,
    CallSiteKind Kind,
    Closure? Callee,
    UnresolvedCalleeReason Reason,
    bool IsCrossClosure)
{
    /// <summary>
    /// Whether this call names a target closure.
    /// </summary>
    public bool IsResolved => Kind is CallSiteKind.Direct && Callee is not null;
}