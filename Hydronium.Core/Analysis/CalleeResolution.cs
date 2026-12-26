using Hydronium.Core.Instructions;

namespace Hydronium.Core.Analysis;

// One place that names the target of a call, shared by the inliner and the call graph.
/// <summary>
/// Resolves the closure a call targets, and explains why when it cannot.
/// </summary>
public static class CalleeResolution
{
    /// <summary>
    /// The closure <paramref name="call"/> targets when it is directly inlinable from <paramref name="caller"/>.
    /// </summary>
    /// <param name="caller">The closure containing the call.</param>
    /// <param name="call">The call to resolve.</param>
    /// <returns>The target closure, or null when the call is not a local, non-variadic call to a closure loaded in <paramref name="caller"/>.</returns>
    public static Closure? ResolveLocal(Closure caller, CallInstruction call)
    {
        return !call.UsesVariadic
            && !call.SetsVariadic
            && call.Callee.IsFinalized
            && call.Callee.GetRootWriteLocation() is LoadClosureInstruction loadClosure
            && loadClosure.Parent.AssociatedClosure == caller
                ? loadClosure.Value
                : null;
    }

    // Wider than ResolveLocal: follows upvalues and single-assignment cells.
    /// <summary>
    /// The closure <paramref name="call"/> targets, following upvalues and single-assignment cells.
    /// </summary>
    /// <param name="caller">The closure containing the call.</param>
    /// <param name="call">The call to resolve.</param>
    /// <returns>The resolved target, or the reason it could not be resolved.</returns>
    public static ResolvedCallee Resolve(Closure caller, CallInstruction call)
    {
        var resolved = ResolveTarget(caller, call);

        // A call that forwards variadic values still has a nameable target — the
        // edge is real — but it cannot be inlined, so the site says so.
        return resolved.IsResolved && (call.UsesVariadic || call.SetsVariadic)
            ? resolved with { Reason = UnresolvedCalleeReason.CalleeIsVariadic }
            : resolved;
    }

    private static ResolvedCallee ResolveTarget(Closure caller, CallInstruction call)
    {
        if (!call.Callee.IsFinalized)
        {
            return ResolvedCallee.Unresolved(UnresolvedCalleeReason.NotFinalized);
        }

        var writeLocation = call.Callee.GetRootWriteLocation();

        if (writeLocation is null || writeLocation.IsDead)
        {
            return ResolvedCallee.Unresolved(UnresolvedCalleeReason.Dead);
        }

        switch (writeLocation)
        {
            case LoadClosureInstruction loadClosure:
                if (loadClosure.Value.IsTornDown)
                {
                    return ResolvedCallee.Unresolved(UnresolvedCalleeReason.CalleeTornDown);
                }

                return new ResolvedCallee(
                    loadClosure.Value,
                    UnresolvedCalleeReason.None,
                    loadClosure.Parent.AssociatedClosure != caller);

            case LoadCellInstruction loadCell:
                return ResolveCell(loadCell);

            case LoadArgumentInstruction:
                return ResolvedCallee.Unresolved(UnresolvedCalleeReason.CalleeIsParameter);

            case PhiInstruction:
                return ResolvedCallee.Unresolved(UnresolvedCalleeReason.CalleeIsPhi);

            case GetGlobalInstruction:
                return ResolvedCallee.Unresolved(UnresolvedCalleeReason.CalleeIsGlobal);

            default:
                return ResolvedCallee.Unresolved(UnresolvedCalleeReason.CalleeIsOther);
        }
    }

    // A cell that only ever receives one closure holds that closure for the whole
    // run. A nil store alongside it is how a recursive local is pre-initialised
    // before its definition; calling that nil would fail, so the closure is still
    // the only target such a call can reach. Any other store means the cell can
    // hold a value the analysis cannot name.
    private static ResolvedCallee ResolveCell(LoadCellInstruction loadCell)
    {
        LoadClosureInstruction? stored = null;

        foreach (var store in loadCell.Cell.GetReferences().OfType<SetCellInstruction>())
        {
            switch (store.Value.GetRootWriteLocation())
            {
                case LoadNilInstruction:
                    continue;

                case LoadClosureInstruction closure when stored is null:
                    stored = closure;
                    continue;

                default:
                    return ResolvedCallee.Unresolved(UnresolvedCalleeReason.CalleeIsCell);
            }
        }

        return stored is null || stored.Value.IsTornDown
            ? ResolvedCallee.Unresolved(UnresolvedCalleeReason.CalleeIsCell)
            : new ResolvedCallee(stored.Value, UnresolvedCalleeReason.None, true);
    }
}