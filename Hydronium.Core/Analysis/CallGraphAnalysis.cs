using Hydronium.Core.Instructions;

namespace Hydronium.Core.Analysis;

// Program-wide call graph from the root closure down, so callbacks passed to an
// enclosing function still show up as callers; unresolved sites keep their reason
// for indirect heat. Closures outside the root's tree are invisible, so building
// from a nested closure under-reports callers.
/// <summary>
/// Which closures call which, per call site, from the root closure down.
/// </summary>
public sealed class CallGraphAnalysis
{
    private readonly List<Closure> _closures = [];
    private readonly List<CallSite> _callSites = [];
    private readonly Dictionary<Closure, List<CallSite>> _sitesByCaller = [];
    private readonly Dictionary<Closure, List<CallSite>> _sitesByCallee = [];
    private readonly Dictionary<Closure, List<Closure>> _callersByCallee = [];
    private readonly HashSet<Closure> _addressTaken = [];

    /// <summary>
    /// Builds the call graph of the program <paramref name="root"/> belongs to.
    /// </summary>
    /// <param name="root">The root closure of the program.</param>
    public CallGraphAnalysis(Closure root)
    {
        var visited = new HashSet<Closure>();
        var queue = new Queue<Closure>();
        queue.Enqueue(root);

        while (queue.Count > 0)
        {
            var closure = queue.Dequeue();

            if (!visited.Add(closure))
            {
                continue;
            }

            _closures.Add(closure);

            foreach (var nested in closure.NestedClosures)
            {
                queue.Enqueue(nested);
            }
        }

        foreach (var closure in _closures)
        {
            _sitesByCaller[closure] = [];
            _sitesByCallee[closure] = [];
            _callersByCallee[closure] = [];

            foreach (var block in closure.Blocks)
            {
                foreach (var instruction in block.LiveInstructions)
                {
                    var site = CreateSite(closure, block, instruction);

                    if (site is not null)
                    {
                        _callSites.Add(site);
                        _sitesByCaller[closure].Add(site);
                    }
                }
            }
        }

        foreach (var site in _callSites.Where(site => site.IsResolved))
        {
            var callee = site.Callee!;

            // A target outside the root's nesting tree (an orphaned closure, a
            // chunk root) has no entry of its own: the edge is still direct, it
            // just cannot be attributed to a closure this graph knows about.
            if (!_sitesByCallee.TryGetValue(callee, out var sites))
            {
                continue;
            }

            sites.Add(site);

            if (!_callersByCallee[callee].Contains(site.Caller))
            {
                _callersByCallee[callee].Add(site.Caller);
            }
        }

        foreach (var closure in _closures)
        {
            if (closure.IsOrphaned)
            {
                continue;
            }

            if (closure.GetReadLocations().Any(read => !read.IsDead && Escapes(read)))
            {
                _addressTaken.Add(closure);
            }
        }
    }

    /// <summary>
    /// Every closure reachable from the root, root first.
    /// </summary>
    public IReadOnlyList<Closure> Closures => _closures;

    /// <summary>
    /// Every live call site in the program.
    /// </summary>
    public IReadOnlyList<CallSite> CallSites => _callSites;

    /// <summary>
    /// Every call site whose target could not be named.
    /// </summary>
    public IReadOnlyList<CallSite> UnresolvedSites => [.. _callSites.Where(site => !site.IsResolved)];

    /// <summary>
    /// Every closure whose address is used for more than being called, so it may be reachable by an unresolved call.
    /// </summary>
    public IReadOnlyList<Closure> AddressTakenClosures => [.. _closures.Where(_addressTaken.Contains)];

    /// <summary>
    /// The call sites inside <paramref name="caller"/>.
    /// </summary>
    /// <param name="caller">The calling closure.</param>
    /// <returns>The call sites inside <paramref name="caller"/>.</returns>
    public IReadOnlyList<CallSite> GetCallSites(Closure caller)
    {
        return _sitesByCaller.TryGetValue(caller, out var sites) ? sites : [];
    }

    /// <summary>
    /// The distinct closures called from <paramref name="caller"/>.
    /// </summary>
    /// <param name="caller">The calling closure.</param>
    /// <returns>The distinct closures <paramref name="caller"/> calls directly.</returns>
    public IReadOnlyList<Closure> GetCallees(Closure caller)
    {
        return [.. GetCallSites(caller).Where(site => site.IsResolved).Select(site => site.Callee!).Distinct()];
    }

    /// <summary>
    /// The distinct closures calling <paramref name="callee"/>.
    /// </summary>
    /// <param name="callee">The called closure.</param>
    /// <returns>The distinct closures calling <paramref name="callee"/>.</returns>
    public IReadOnlyList<Closure> GetCallers(Closure callee)
    {
        return _callersByCallee.TryGetValue(callee, out var callers) ? callers : [];
    }

    /// <summary>
    /// How many resolved call sites target <paramref name="callee"/> across the program.
    /// </summary>
    /// <param name="callee">The called closure.</param>
    /// <returns>The number of resolved call sites targeting <paramref name="callee"/>.</returns>
    public int GetFanIn(Closure callee)
    {
        return _sitesByCallee.TryGetValue(callee, out var sites) ? sites.Count : 0;
    }

    /// <summary>
    /// How many distinct closures call <paramref name="callee"/>.
    /// </summary>
    /// <param name="callee">The called closure.</param>
    /// <returns>The number of distinct closures calling <paramref name="callee"/>.</returns>
    public int GetCallerCount(Closure callee)
    {
        return GetCallers(callee).Count;
    }

    /// <summary>
    /// How many call sites inside <paramref name="caller"/> have no named target.
    /// </summary>
    /// <param name="caller">The closure to query.</param>
    /// <returns>The number of unresolved call sites inside <paramref name="caller"/>.</returns>
    public int GetUnresolvedSiteCount(Closure caller)
    {
        return GetCallSites(caller).Count(site => !site.IsResolved);
    }

    /// <summary>
    /// Whether <paramref name="closure"/> is used as a value, not only as the target of a call.
    /// </summary>
    /// <param name="closure">The closure to query.</param>
    /// <returns>True when the closure's address reaches code the analysis cannot name.</returns>
    public bool IsAddressTaken(Closure closure)
    {
        return _addressTaken.Contains(closure);
    }

    /// <summary>
    /// Whether <paramref name="closure"/> calls itself.
    /// </summary>
    /// <param name="closure">The closure to query.</param>
    /// <returns>True when a call site inside <paramref name="closure"/> targets <paramref name="closure"/>.</returns>
    public bool HasRecursiveEdge(Closure closure)
    {
        return _sitesByCallee.TryGetValue(closure, out var sites)
            && sites.Any(site => site.Caller == closure);
    }

    private static CallSite? CreateSite(Closure closure, BasicBlock block, Instruction instruction)
    {
        switch (instruction)
        {
            case FastCallInstruction:
                return new CallSite(
                    closure,
                    block,
                    instruction,
                    CallSiteKind.Builtin,
                    null,
                    UnresolvedCalleeReason.None,
                    false);

            case NameCallInstruction:
                return new CallSite(
                    closure,
                    block,
                    instruction,
                    CallSiteKind.Method,
                    null,
                    UnresolvedCalleeReason.CalleeIsMethod,
                    false);

            case CallInstruction call:
                var resolved = CalleeResolution.Resolve(closure, call);

                if (resolved.IsResolved)
                {
                    return new CallSite(
                        closure,
                        block,
                        instruction,
                        CallSiteKind.Direct,
                        resolved.Callee,
                        resolved.Reason,
                        resolved.IsCrossClosure);
                }

                var kind = resolved.Reason is UnresolvedCalleeReason.CalleeIsGlobal
                    ? CallSiteKind.Builtin
                    : CallSiteKind.Unresolved;

                return new CallSite(closure, block, instruction, kind, null, resolved.Reason, false);

            default:
                return null;
        }
    }

    // A closure load escapes when its value reaches anything other than a call's
    // callee slot. Copies and single-assignment cells are followed so that the
    // common `local f = function() end` and `cell = function() end` shapes are
    // not mistaken for escapes.
    private static bool Escapes(Instruction read)
    {
        return read is not LoadClosureInstruction load
            || !IsOnlyUsedAsCallee(load.Destination, [], []);
    }

    private static bool IsOnlyUsedAsCallee(
        Variable value,
        HashSet<Variable> visitedVariables,
        HashSet<Cell> visitedCells)
    {
        if (!visitedVariables.Add(value))
        {
            return true;
        }

        foreach (var read in value.GetReadLocations())
        {
            switch (read)
            {
                case CallInstruction call when ReferenceEquals(call.Callee, value):
                    continue;

                case SetLocalInstruction copy when ReferenceEquals(copy.Source, value):
                    if (!IsOnlyUsedAsCallee(copy.Destination, visitedVariables, visitedCells))
                    {
                        return false;
                    }

                    continue;

                case SetCellInstruction store when ReferenceEquals(store.Value, value):
                    if (!IsTrackedCell(store.Cell, visitedVariables, visitedCells))
                    {
                        return false;
                    }

                    continue;

                default:
                    return false;
            }
        }

        return true;
    }

    // A cell is tracked when the only closure ever stored into it is a single one
    // (nil stores aside, which is how recursive locals start out) and every read
    // of it is used as a call target: then it holds that closure forever.
    private static bool IsTrackedCell(Cell cell, HashSet<Variable> visitedVariables, HashSet<Cell> visitedCells)
    {
        if (!visitedCells.Add(cell))
        {
            return true;
        }

        LoadClosureInstruction? stored = null;

        foreach (var store in cell.GetReferences().OfType<SetCellInstruction>())
        {
            switch (store.Value.GetRootWriteLocation())
            {
                case LoadNilInstruction:
                    continue;

                case LoadClosureInstruction closure when stored is null:
                    stored = closure;
                    continue;

                default:
                    return false;
            }
        }

        if (stored is null)
        {
            return false;
        }

        foreach (var reference in cell.GetReferences())
        {
            switch (reference)
            {
                case SetCellInstruction:
                    continue;

                case LoadCellInstruction load:
                    if (!IsOnlyUsedAsCallee(load.Destination, visitedVariables, visitedCells))
                    {
                        return false;
                    }

                    continue;

                default:
                    return false;
            }
        }

        return true;
    }
}