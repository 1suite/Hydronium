using Hydronium.Core.Analysis;
using Hydronium.Core.Instructions;

namespace Hydronium.Core.Optimization.Passes;

// Inlines calls to locally-defined functions: a call whose callee resolves to
// a LoadClosureInstruction living in the same closure.
/// <summary>
/// Inlines small local function calls at their call sites, per the inline cost model.
/// </summary>
public class LocalFunctionInliningPass : IMutationPass
{
    /// <summary>
    /// Runs the pass on <paramref name="closure"/>; returns true when the IR changed.
    /// </summary>
    /// <param name="closure">The closure to optimize.</param>
    /// <returns>True when the pass changed the IR.</returns>
    public bool Run(Closure closure)
    {
        var changed = false;

        // Snapshot: inlining mutates blocks, so never iterate the live lists.
        var calls = closure.Blocks
            .SelectMany(block => block.Instructions)
            .OfType<CallInstruction>()
            .Where(call => !call.IsDead && call.Parent.Terminator is not null)
            .ToList();

        // Group call sites by callee so the cost model sees the real site count.
        var sitesByCallee = new Dictionary<Closure, List<CallInstruction>>();

        foreach (var call in calls)
        {
            var callee = CalleeResolution.ResolveLocal(closure, call);

            if (callee is null)
            {
                continue;
            }

            if (!sitesByCallee.TryGetValue(callee, out var sites))
            {
                sitesByCallee[callee] = sites = [];
            }

            sites.Add(call);
        }

        var costCache = new Dictionary<Closure, long>();

        foreach (var (callee, sites) in sitesByCallee)
        {
            if (!IsEligible(callee))
            {
                continue;
            }

            if (!costCache.TryGetValue(callee, out var cost))
            {
                costCache[callee] = cost = InlineCostModel.GetClosureCost(callee);
            }

            if (!InlineCostModel.ShouldInline(callee, sites.Count, cost))
            {
                continue;
            }

            foreach (var call in sites)
            {
                if (call.IsDead || call.Parent.Terminator is null)
                {
                    continue;
                }

                InlineCallSite(closure, call, callee);
                changed = true;
            }
        }

        return changed;
    }

    private static bool IsEligible(Closure callee)
    {
        if (callee.IsTornDown)
        {
            return false;
        }

        // Direct self-reference (recursion through the closure value itself).
        if (callee.GetReadLocations().Any(read => read.Parent.AssociatedClosure == callee))
        {
            return false;
        }

        var reachable = ReachableBlocks(callee);
        var sawReturn = false;

        foreach (var block in reachable)
        {
            foreach (var instruction in block.Instructions)
            {
                switch (instruction)
                {
                    // A nested closure would be stranded if the callee is torn
                    // down as orphaned while the clone still reads it.
                    case LoadClosureInstruction:
                    // '...' cannot be bound from a non-variadic call site.
                    case LoadVariadicInstruction:
                    case AppendListVariadicInstruction:
                    case ReturnInstruction { UsesVariadic: true }:
                        return false;

                    case ReturnInstruction:
                        sawReturn = true;
                        break;

                    case IVariadicInstruction variadic when variadic.UsesVariadic:
                        return false;
                }

                // Unknown (extension) instructions cannot be cloned safely.
                if (InstructionOperands.Of(instruction) is null)
                {
                    return false;
                }
            }
        }

        return sawReturn;
    }

    private static void InlineCallSite(Closure caller, CallInstruction call, Closure callee)
    {
        foreach (var destination in call.Destinations)
        {
            if (destination.IsFinalized && destination.GetWriteLocation() == call)
            {
                destination.ClearWriteLocation();
            }
        }

        var frame = new InlineFrame(callee);
        CloneCalleeBody(caller, call, frame);

        var continuation = new BasicBlock(caller, null);
        frame.Continuation = continuation;
        ReplaceReturnsWithJumps(call, frame, continuation);
        SplitCallBlock(call, frame, continuation);
    }

    private static void CloneCalleeBody(Closure caller, CallInstruction call, InlineFrame frame)
    {
        var callee = frame.Closure;
        var reachable = ReachableBlocks(callee);

        // Unreachable blocks are skipped: their phis have no live predecessors.
        foreach (var block in callee.Blocks)
        {
            if (reachable.Contains(block))
            {
                frame.BlockMap[block] = new BasicBlock(caller, null);
            }
        }

        // Fresh variable per callee-defined variable; parameters are bound to
        // the call's operands instead.
        foreach (var block in callee.Blocks)
        {
            if (!reachable.Contains(block))
            {
                continue;
            }

            foreach (var instruction in block.Instructions)
            {
                if (instruction is LoadArgumentInstruction)
                {
                    continue;
                }

                if (InstructionOperands.Of(instruction) is not { } operands)
                {
                    continue;
                }

                foreach (var def in operands.Defs)
                {
                    frame.VariableMap[def] = new Variable($"{def.Name}_inl{frame.NextTemp()}");
                }
            }
        }

        foreach (var origBlock in callee.Blocks)
        {
            if (!frame.BlockMap.TryGetValue(origBlock, out var newBlock))
            {
                continue;
            }

            foreach (var instruction in origBlock.Instructions)
            {
                if (instruction is LoadArgumentInstruction loadArgument)
                {
                    BindArgument(frame, call, loadArgument, newBlock);
                    continue;
                }

                var cloned = instruction.Clone(frame.VariableMap, frame.BlockMap, newBlock)!;

                // Clone maps operands without re-registering them.
                if (InstructionOperands.Of(cloned) is { } operands)
                {
                    foreach (var use in operands.Uses)
                    {
                        use.AddReadLocation(cloned);
                    }

                    foreach (var def in operands.Defs)
                    {
                        def.Finalize(cloned);
                    }
                }

                // Phi candidates are not operands; register them explicitly.
                if (cloned is PhiInstruction clonedPhi)
                {
                    foreach (var candidate in clonedPhi.Candidates)
                    {
                        candidate.Value.AddReadLocation(clonedPhi);
                    }
                }

                if (cloned is LoadCellInstruction loadCell)
                {
                    loadCell.Cell.AddReference(loadCell);
                }
                else if (cloned is SetCellInstruction setCell)
                {
                    setCell.Cell.AddReference(setCell);
                }

                newBlock.Instructions.Add(cloned);

                if (cloned is ITerminatorInstruction terminator)
                {
                    newBlock.Terminate(terminator);
                    newBlock.AddSuccessorsFromTerminator(terminator);

                    if (cloned is ReturnInstruction returnInstruction)
                    {
                        frame.ReturnSites.Add((returnInstruction, newBlock));
                    }
                }
            }
        }

        // Missing arguments read as nil; loads go after the phis to dominate uses.
        foreach (var (nilVariable, block) in frame.PendingNilLoads)
        {
            var list = block.Instructions;
            var insertAt = 0;

            while (insertAt < list.Count && list[insertAt] is PhiInstruction)
            {
                insertAt++;
            }

            var loadNil = new LoadNilInstruction(nilVariable, block);
            list.Insert(insertAt, loadNil);
            nilVariable.Finalize(loadNil);
        }

        // The caller now reads the callee's upvalue cells directly.
        foreach (var cell in callee.Upvalues)
        {
            if (cell.DeclaringClosure != caller)
            {
                caller.Upvalues.Add(cell);
            }
        }
    }

    private static void BindArgument(
        InlineFrame frame,
        CallInstruction call,
        LoadArgumentInstruction loadArgument,
        BasicBlock newBlock)
    {
        if (loadArgument.Index < call.Arguments.Count)
        {
            frame.VariableMap[loadArgument.Destination] = call.Arguments[loadArgument.Index];
            return;
        }

        var nilVariable = new Variable($"arg{loadArgument.Index}_nil_{frame.NextTemp()}");
        frame.VariableMap[loadArgument.Destination] = nilVariable;
        frame.PendingNilLoads.Add((nilVariable, newBlock));
    }

    private static void ReplaceReturnsWithJumps(
        CallInstruction call,
        InlineFrame frame,
        BasicBlock continuation)
    {
        var destinations = call.Destinations;
        var results = Enumerable.Range(0, destinations.Count)
            .Select(_ => new List<(Variable Value, BasicBlock From)>())
            .ToList();

        foreach (var (returnInstruction, returnBlock) in frame.ReturnSites)
        {
            returnBlock.RemoveInstruction(returnInstruction);
            var arguments = returnInstruction.Arguments;

            var list = returnBlock.Instructions; // compacts the tombstoned return

            for (var i = 0; i < destinations.Count; i++)
            {
                Variable value;

                if (i < arguments.Count)
                {
                    value = arguments[i];
                }
                else
                {
                    // Lua semantics: a missing return value is nil.
                    value = new Variable($"ret_nil_{frame.NextTemp()}");
                    var loadNil = new LoadNilInstruction(value, returnBlock);
                    list.Add(loadNil);
                    value.Finalize(loadNil);
                }

                results[i].Add((value, returnBlock));
            }

            returnBlock.ClearTerminator();

            var jump = new JumpInstruction(continuation, returnBlock);
            list.Add(jump);
            returnBlock.Terminate(jump);
            returnBlock.AddSuccessor(continuation);
        }

        if (frame.ReturnSites.Count == 1)
        {
            var returnBlock = frame.ReturnSites[0].Block;
            var list = returnBlock.Instructions;

            for (var i = 0; i < destinations.Count; i++)
            {
                var (value, _) = results[i][0];
                var setLocal = new SetLocalInstruction(value, destinations[i], returnBlock);
                list.Insert(list.Count - 1, setLocal); // before the jump
                value.AddReadLocation(setLocal);
                destinations[i].Finalize(setLocal);
            }
        }
        else
        {
            for (var i = 0; i < destinations.Count; i++)
            {
                var candidates = results[i].Select(r => new PhiCandidate(r.Value, r.From)).ToList();
                var phi = new PhiInstruction(candidates, destinations[i], continuation);
                continuation.Instructions.Add(phi); // phis must lead the block

                foreach (var candidate in candidates)
                {
                    candidate.Value.AddReadLocation(phi);
                }

                destinations[i].Finalize(phi);
            }
        }
    }

    private static void SplitCallBlock(CallInstruction call, InlineFrame frame, BasicBlock continuation)
    {
        var callBlock = call.Parent;
        var inlinedEntry = frame.BlockMap[frame.Closure.AssociatedBlock];

        var list = callBlock.Instructions;
        var callIndex = list.IndexOf(call);
        var tail = list.Skip(callIndex + 1).ToList();
        var oldTerminator = callBlock.Terminator;
        var oldSuccessors = callBlock.Successors.ToList();

        callBlock.RemoveInstruction(call);
        list = callBlock.Instructions; // compacted: the tail now starts at callIndex
        list.RemoveRange(callIndex, tail.Count);

        foreach (var instruction in tail)
        {
            instruction.Parent = continuation;
            continuation.Instructions.Add(instruction);
        }

        if (oldTerminator is not null)
        {
            continuation.Terminate(oldTerminator);
        }

        callBlock.ClearTerminator();

        foreach (var successor in oldSuccessors)
        {
            callBlock.Successors.Remove(successor);
            successor.Predecessors.Remove(callBlock);
            continuation.Successors.Add(successor);
            successor.Predecessors.Add(continuation);
            successor.RetargetPhiCandidates(callBlock, [continuation]);
        }

        var jump = new JumpInstruction(inlinedEntry, callBlock);
        callBlock.Instructions.Add(jump);
        callBlock.Terminate(jump);
        callBlock.AddSuccessor(inlinedEntry);
    }

    private static HashSet<BasicBlock> ReachableBlocks(Closure closure)
    {
        var reachable = new HashSet<BasicBlock>();
        var work = new Stack<BasicBlock>();
        work.Push(closure.AssociatedBlock);

        while (work.Count > 0)
        {
            var block = work.Pop();

            if (!reachable.Add(block))
            {
                continue;
            }

            foreach (var successor in block.Successors)
            {
                work.Push(successor);
            }
        }

        return reachable;
    }
}