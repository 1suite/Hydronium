using System.Diagnostics;
using System.Linq;

using Hydronium.Core.Instructions;

namespace Hydronium.Core.Optimization.Passes;

/// <summary>
/// Removes instructions whose results are unused and that have no side effects.
/// </summary>
public class DeadCodeEliminationPass : IMutationPass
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

            foreach (var block in closure.Blocks.ToList())
            {
                if (block.Terminator is not JumpIfInstruction jumpIfInstruction)
                {
                    continue;
                }

                // If both targets are the same block, condition is irrelevant.
                if (jumpIfInstruction.TruthyTarget == jumpIfInstruction.FalsyTarget)
                {
                    var target = jumpIfInstruction.TruthyTarget;

                    block.Instructions.Remove(jumpIfInstruction);
                    block.ClearTerminator();

                    jumpIfInstruction.Condition.RemoveReadLocation(jumpIfInstruction);

                    var jump = new JumpInstruction(target, block);
                    block.Instructions.Add(jump);
                    block.Terminate(jump);

                    changed = true;
                    anyChanged = true;
                    continue;
                }

                var isTruthy = jumpIfInstruction.Condition.IsTruthy(out var successfullyEvaluated);

                if (!successfullyEvaluated)
                {
                    continue;
                }

                var knownBlock = isTruthy
                    ? jumpIfInstruction.TruthyTarget
                    : jumpIfInstruction.FalsyTarget;

                var deadBlock = isTruthy
                    ? jumpIfInstruction.FalsyTarget
                    : jumpIfInstruction.TruthyTarget;

                // Pruning a block drops the instructions that define its variables, so a branch
                // may only go when nothing that survives the pruning reads what it defines. A phi
                // candidate keyed to another edge is such a read: the edge it describes still
                // exists, and its value would be left undefined.
                if (DefinesVariablesReadOnOtherEdges(deadBlock))
                {
                    continue;
                }

                // Returns false when the known block was kept as a separate block
                var merged = EliminateDeadBranch(block, jumpIfInstruction, knownBlock, deadBlock);

                if (!merged)
                {
                    changed = true;
                    anyChanged = true;
                    continue;
                }

                switch (block.Terminator)
                {
                    case JumpInstruction jumpTerminator:
                        FixPhiNodes(jumpTerminator.Target, knownBlock, block);
                        break;

                    case JumpIfInstruction jumpIfTerminator:
                        FixPhiNodes(jumpIfTerminator.FalsyTarget, knownBlock, block);
                        FixPhiNodes(jumpIfTerminator.TruthyTarget, knownBlock, block);
                        break;

                    // Required
                    case GenericForLoopInstruction genericForLoopTerminator:
                        FixPhiNodes(genericForLoopTerminator.Body, knownBlock, block);
                        FixPhiNodes(genericForLoopTerminator.Exit, knownBlock, block);
                        break;

                    case NumericForLoopInstruction numericForLoopTerminator:
                        FixPhiNodes(numericForLoopTerminator.Body, knownBlock, block);
                        FixPhiNodes(numericForLoopTerminator.Exit, knownBlock, block);
                        break;

                    case ReturnInstruction:
                        break;

                    default:
                        throw new UnreachableException(
                            $"Unexpected terminator of type '{block.Terminator.GetType().Name}'");
                }

                changed = true;
                anyChanged = true;
            }
        }
        while (anyChanged);

        if (changed)
        {
            closure.PruneStalePhiCandidates();
        }

        return changed;
    }

    private static bool EliminateDeadBranch(
        BasicBlock currentBlock,
        JumpIfInstruction jumpIfInstruction,
        BasicBlock knownBlock,
        BasicBlock deadBlock
    )
    {
        var deadBlockHasOtherPredecessors = deadBlock.Predecessors.Any(p => p != currentBlock);

        // Remove the JumpIf from instructions and clear terminator
        currentBlock.Instructions.Remove((Instruction)jumpIfInstruction);
        currentBlock.ClearTerminator();
        jumpIfInstruction.Condition.RemoveReadLocation(jumpIfInstruction);

        // Disconnect the dead branch
        currentBlock.RemoveSuccessor(deadBlock);

        if (deadBlockHasOtherPredecessors)
        {
            foreach (var phi in deadBlock.Instructions.OfType<PhiInstruction>().ToList())
            {
                phi.RemoveCandidatesFrom(currentBlock);
            }
        }
        else
        {
            deadBlock.Prune();
        }

        // A block that starts with phi nodes cannot be spliced: its phis are keyed by its own
        // predecessors, which no longer match the merged block. Neither can a block another
        // block still jumps to, since the splice puts its instructions after the current
        // block's own. Both keep the edge they already have and a jump replaces the branch,
        // which leaves every edge and phi candidate of the kept block untouched.
        if (knownBlock.Instructions.Any(instruction => instruction is PhiInstruction)
            || knownBlock.Predecessors.Any(predecessor => predecessor != currentBlock))
        {
            var jump = new JumpInstruction(knownBlock, currentBlock);
            currentBlock.Instructions.Add(jump);
            currentBlock.Terminate(jump);

            return false;
        }

        // Now inline knownBlock into currentBlock
        currentBlock.RemoveSuccessor(knownBlock);
        knownBlock.SpliceInstructions(currentBlock);


        if (currentBlock.Terminator is not null)
        {
            currentBlock.AddSuccessorsFromTerminator(currentBlock.Terminator);
        }

        // Retarget any phi candidates in knownBlock's successors that pointed to knownBlock.
        foreach (var successor in currentBlock.Successors)
        {
            successor.RetargetPhiCandidates(knownBlock, [currentBlock]);
        }

        knownBlock.Prune();

        return true;
    }

    // A phi candidate keyed to `deadBlock` disappears with the edge, but one keyed to any other
    // predecessor stays, and the variable it names has to keep its definition.
    private static bool DefinesVariablesReadOnOtherEdges(BasicBlock deadBlock)
    {
        foreach (var instruction in deadBlock.Instructions.OfType<IAssignationInstruction>())
        {
            foreach (var read in instruction.Destination.GetReadLocations())
            {
                if (read is not PhiInstruction phi)
                {
                    // A read inside the branch goes away with it.
                    if (read.Parent != deadBlock)
                    {
                        return true;
                    }

                    continue;
                }

                if (phi.Candidates.Any(
                    candidate => ReferenceEquals(candidate.Value, instruction.Destination) && candidate.Predecessor != deadBlock))
                {
                    return true;
                }
            }
        }

        return false;
    }

    // The edge the merge turned into `mergedInto -> targetBlock` came from `knownBlock`,
    // so its candidates move to the merged block. The dead branch keeps its own edges to
    // the target: the only edge this pass removed is `mergedInto -> deadBlock`, and the
    // candidates keyed by it were dropped with it, in `RemoveSuccessor`.
    private static void FixPhiNodes(BasicBlock targetBlock, BasicBlock knownBlock, BasicBlock mergedInto)
    {
        foreach (var phiNode in targetBlock.Instructions.OfType<PhiInstruction>().ToList())
        {
            phiNode.RetargetPredecessor(knownBlock, mergedInto);
        }
    }
}