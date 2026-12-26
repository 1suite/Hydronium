using System.Diagnostics;

using Hydronium.Core.Instructions;

namespace Hydronium.Core.Optimization.Passes;

/// <summary>
/// Merges a block into its successor when the successor has a single predecessor.
/// </summary>
public class BlockFoldingPass : IMutationPass
{
    /// <summary>
    /// Runs the pass on <paramref name="closure"/>; returns true when the IR changed.
    /// </summary>
    /// <param name="closure">The closure to optimize.</param>
    /// <returns>True when the pass changed the IR.</returns>
    public bool Run(Closure closure)
    {
        var changed = false;
        bool anyChanged;

        do
        {
            anyChanged = false;
            var blocks = closure.Blocks;

            foreach (var block in blocks)
            {
                // If the only instruction is a terminator, we can fold it.
                if (
                    block.Terminator is JumpInstruction jumpTerminator
                    && block != closure.AssociatedBlock
                    && block.Instructions.All(inst => inst is PhiInstruction || inst == jumpTerminator)
                   )
                {
                    if (CollapseBlock(block, jumpTerminator))
                    {
                        anyChanged = true;
                        changed = true;
                        break; // restart with fresh block list
                    }

                    continue;
                }

                if (block.Predecessors.Count == 1 && block != closure.AssociatedBlock)
                {
                    var predecessor = block.Predecessors.Single();

                    if (predecessor.Terminator is JumpInstruction predecessorTerminator
                        && predecessorTerminator.Target == block)
                    {
                        if (InlineBlock(closure, block, predecessorTerminator, predecessor))
                        {
                            anyChanged = true;
                            changed = true;
                            break; // restart with fresh block list
                        }
                    }
                }
            }
        } while (anyChanged);

        if (changed)
        {
            closure.PruneStalePhiCandidates();
        }

        return changed;
    }

    private static bool InlineBlock(
        Closure closure,
        BasicBlock block,
        JumpInstruction jumpInstruction,
        BasicBlock predecessor)
    {
        if (block == predecessor)
        {
            return false;
        }

        // If block's successors include predecessor, inlining would create a self-loop
        foreach (var successor in block.Successors)
        {
            // If it targets the predecessor, that's just a valid loop backedge.
            if (successor == predecessor)
            {
                continue;
            }

            if (successor.Predecessors.Contains(predecessor) && successor != block)
            {
                return false;
            }
        }


        // Resolve any phis living in the block being inlined, and retarget them to the predecessor.
        var phiInstructions = block.Instructions.OfType<PhiInstruction>().ToList();

        foreach (var phi in phiInstructions)
        {
            if (phi.Candidates.Count > 0
                && phi.Candidates.Select(c => c.Value.GetCanonicalVariable()).Distinct().Count() > 1)
            {
                return false;
            }
        }

        foreach (var phi in phiInstructions)
        {
            if (phi.Candidates.Count == 0)
            {
                var loadNilInstruction = new LoadNilInstruction(phi.Destination, block);
                phi.Destination.ReplaceWriteLocation(loadNilInstruction);

                block.PatchInstruction(phi, loadNilInstruction);
                continue;
            }

            var replacement = phi.Candidates[0].Value;

            foreach (var read in phi.Destination.GetReadLocations().ToArray())
            {
                read.PatchOperands(phi.Destination, replacement);
            }

            phi.RemoveAllReadLocations();
            block.Instructions.Remove(phi);
        }

        predecessor.Instructions.Remove(jumpInstruction);
        predecessor.ClearTerminator();
        block.SpliceInstructions(predecessor);

        predecessor.Successors.Remove(block);

        foreach (var successor in block.Successors)
        {
            successor.Predecessors.Remove(block);
            successor.Predecessors.Add(predecessor);
            predecessor.Successors.Add(successor);

            successor.RetargetPhiCandidates(block, [predecessor]);
        }

        block.Predecessors.Clear();
        block.Successors.Clear();

        closure.RedirectBlockReferences(block, predecessor);
        block.Prune();

        return true;
    }

    private static bool CollapseBlock(BasicBlock block, JumpInstruction terminator)
    {
        var target = terminator.Target;

        if (block == target)
        {
            return false;
        }

        var predecessors = block.Predecessors.ToList();

        // If any predecessor is the target, folding would create a self-loop.
        if (predecessors.Any(p => p == target) || target.Successors.Contains(block))
        {
            return false;
        }

        var trampolinePhis = block.Instructions.OfType<PhiInstruction>().ToDictionary(p => p.Destination);
        var targetPhis = target.Instructions.OfType<PhiInstruction>().ToList();

        // Each trampoline phi needs a value for every predecessor, and must not
        // read another phi of the same block (that chain would need resolving).
        foreach (var phi in trampolinePhis.Values)
        {
            if (predecessors.Any(p => phi.Candidates.All(c => c.Predecessor != p))
                || phi.Candidates.Any(c => trampolinePhis.ContainsKey(c.Value)))
            {
                return false;
            }
        }

        // A trampoline phi read by anything other than target phis (along this
        // edge) has to live on in `target`. That is only valid when the
        // trampoline is target's sole predecessor.
        var escaping = trampolinePhis.Values
            .Where(p => IsUsedOutsideTargetPhis(p, block, target))
            .ToHashSet();

        if (escaping.Count > 0 && target.Predecessors.Any(p => p != block))
        {
            return false;
        }

        // A predecessor that already jumps straight to `target` would end up with
        // two candidates for the same edge. Only fine if both carry the same value.
        foreach (var predecessor in predecessors.Where(p => p.Successors.Contains(target)))
        {
            foreach (var phi in targetPhis)
            {
                var viaBlock = phi.Candidates.FirstOrDefault(c => c.Predecessor == block);
                var direct = phi.Candidates.FirstOrDefault(c => c.Predecessor == predecessor);

                if (viaBlock is not null && direct is not null
                    && ValueAlongEdge(trampolinePhis, viaBlock.Value, predecessor) != direct.Value)
                {
                    return false;
                }
            }
        }

        // Forward target's phi operands: the candidate keyed to `block` becomes
        // one candidate per predecessor, reading the trampoline phi's value for
        // that edge when the operand was one of the trampoline's phis.
        foreach (var phi in targetPhis)
        {
            var viaBlock = phi.Candidates.FirstOrDefault(c => c.Predecessor == block);

            if (viaBlock is null)
            {
                continue;
            }

            var oldValue = viaBlock.Value;
            phi.Candidates.Remove(viaBlock);

            foreach (var predecessor in predecessors)
            {
                if (phi.Candidates.Any(c => c.Predecessor == predecessor))
                {
                    continue; // direct edge already present, values verified equal above
                }

                var value = ValueAlongEdge(trampolinePhis, oldValue, predecessor);
                phi.AddCandidate(value, predecessor);
                value.AddReadLocation(phi);
            }

            if (phi.Candidates.All(c => c.Value != oldValue))
            {
                oldValue.RemoveReadLocation(phi);
            }
        }

        // Trampoline phis are now dead, unless something else still reads them.
        foreach (var phi in trampolinePhis.Values)
        {
            if (escaping.Contains(phi))
            {
                block.Instructions.Remove(phi);
                target.InstructionEmitter.EmitFirst().Emit(phi);
                phi.Parent = target;
            }
            else
            {
                block.RemoveInstruction(phi);
            }
        }

        // Deliberately not RedirectInstruction: its RemoveSuccessor also strips
        // phi candidates on `block`, which the moved phis above still need.
        foreach (var predecessor in predecessors)
        {
            predecessor.Successors.Remove(block);
            predecessor.Successors.Add(target);
            target.Predecessors.Add(predecessor);

            if (predecessor.Terminator is JumpInstruction j && j.Target == block)
            {
                j.Target = target;
            }
            else if (predecessor.Terminator is JumpIfInstruction ji)
            {
                if (ji.TruthyTarget == block) { ji.TruthyTarget = target; }

                if (ji.FalsyTarget == block) { ji.FalsyTarget = target; }
            }
            else if (predecessor.Terminator is GenericForLoopInstruction gf)
            {
                if (gf.Body == block) { gf.Body = target; }

                if (gf.Exit == block) { gf.Exit = target; }
            }
            else if (predecessor.Terminator is NumericForLoopInstruction nf)
            {
                if (nf.Body == block) { nf.Body = target; }

                if (nf.Exit == block) { nf.Exit = target; }
            }
        }

        target.Predecessors.Remove(block);
        block.Prune();

        return true;
    }

    private static Variable ValueAlongEdge(
        Dictionary<Variable, PhiInstruction> trampolinePhis,
        Variable value,
        BasicBlock predecessor)
    {
        return trampolinePhis.TryGetValue(value, out var phi)
            ? phi.Candidates.First(c => c.Predecessor == predecessor).Value
            : value;
    }

    private static bool IsUsedOutsideTargetPhis(
        PhiInstruction trampolinePhi,
        BasicBlock block,
        BasicBlock target)
    {
        var destination = trampolinePhi.Destination;

        foreach (var read in destination.GetReadLocations())
        {
            if (read is PhiInstruction reader
                && reader.Parent == target
                && reader.Candidates.All(c => c.Value != destination || c.Predecessor == block))
            {
                continue;
            }

            return true;
        }

        return false;
    }
}