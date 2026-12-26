using Hydronium.Core.Instructions;

namespace Hydronium.Core.Ssa;

/// <summary>
/// Exits SSA form by replacing phis with copies on predecessor edges.
/// </summary>
public static class SsaDestructor
{
    /// <summary>
    /// Destructs SSA form in every closure of <paramref name="ir"/>.
    /// </summary>
    /// <param name="ir">The IR whose closures are destructed.</param>
    public static void Destruct(LuauIR ir)
    {
        foreach (var closure in ir.GetAllClosures())
        {
            DestructClosure(closure);
        }
    }


    /// <summary>
    /// Destructs <paramref name="closure"/>; returns the phi variables destroyed per block.
    /// </summary>
    /// <param name="closure">The closure to destruct.</param>
    /// <returns>The phi variables destroyed, per block.</returns>
    public static Dictionary<BasicBlock, List<Variable>> DestructClosure(Closure closure)
    {
        var destroyedByBlock = new Dictionary<BasicBlock, List<Variable>>();
        var phiBlocks = CollectPhiBlocks(closure);

        if (phiBlocks.Count == 0)
        {
            return destroyedByBlock;
        }

        foreach (var (block, _) in phiBlocks)
        {
            foreach (var predecessor in block.Predecessors.ToList())
            {
                if (predecessor.Successors.Count > 1)
                {
                    SplitEdge(closure, predecessor, block);
                }
            }
        }

        foreach (var (block, phis) in phiBlocks)
        {
            var livePhis = phis.Where(p => p.Destination.GetReadLocations().Count > 0).ToList();

            if (livePhis.Count > 0)
            {
                destroyedByBlock[block] = [.. livePhis.Select(p => p.Destination)];
            }

            foreach (var predecessor in block.Predecessors)
            {
                var copies = new List<(Variable Dst, Variable Src)>(livePhis.Count);

                foreach (var phi in livePhis)
                {
                    var candidate = phi.Candidates.Single(c => c.Predecessor == predecessor);
                    copies.Add((phi.Destination, candidate.Value));
                }

                SequentializeParallelCopies(
                    copies,
                    predecessor.InstructionEmitter,
                    () => new Variable($"temp_SSADestructor_{Guid.NewGuid():B}"));
            }

            foreach (var phi in phis)
            {
                block.RemoveInstruction(phi);
            }
        }

        return destroyedByBlock;
    }

    private static void SplitEdge(Closure closure, BasicBlock predecessor, BasicBlock successor)
    {
        var splitBlock = new BasicBlock(closure, null);

        successor.RetargetPhiCandidates(predecessor, [splitBlock]);
        predecessor.RedirectInstruction((Instruction)predecessor.Terminator!, successor, splitBlock);

        splitBlock.InstructionEmitter.Jump(successor);
        splitBlock.AddSuccessor(successor);
    }

    private static void SequentializeParallelCopies(
        List<(Variable Dst, Variable Src)> copies,
        InstructionEmitter emitter,
        Func<Variable> createTemp)
    {
        var srcOf = new Dictionary<Variable, Variable>();

        foreach (var (dst, src) in copies)
        {
            srcOf[dst] = src;
        }

        var useCount = new Dictionary<Variable, int>();

        foreach (var src in srcOf.Values)
        {
            useCount[src] = useCount.GetValueOrDefault(src) + 1;
        }

        var pending = new HashSet<Variable>(srcOf.Keys);
        var holder = new Dictionary<Variable, Variable>();

        Variable Holder(Variable v)
        {
            return holder.TryGetValue(v, out var h) ? h : v;
        }

        var ready = new Queue<Variable>(srcOf.Keys.Where(d => useCount.GetValueOrDefault(d, 0) == 0));

        while (pending.Count > 0)
        {
            while (ready.TryDequeue(out var dst))
            {
                if (!pending.Remove(dst))
                {
                    continue;
                }

                var src = srcOf[dst];
                emitter.RawCopyInstruction(Holder(src), dst);

                if (useCount.TryGetValue(src, out var count))
                {
                    useCount[src] = --count;

                    if (count == 0 && pending.Contains(src))
                    {
                        ready.Enqueue(src);
                    }
                }
            }

            if (pending.Count == 0)
            {
                break;
            }

            var b = pending.First();
            var temp = createTemp();

            emitter.RawCopyInstruction(Holder(b), temp);
            holder[b] = temp;
            ready.Enqueue(b);
        }
    }

    private static List<(BasicBlock Block, List<PhiInstruction> Phis)> CollectPhiBlocks(Closure closure)
    {
        var result = new List<(BasicBlock, List<PhiInstruction>)>();

        foreach (var block in closure.Blocks)
        {
            var phis = block.Instructions.OfType<PhiInstruction>().ToList();

            if (phis.Count > 0)
            {
                result.Add((block, phis));
            }
        }

        return result;
    }
}