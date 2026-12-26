using Hydronium.Core.Analysis;
using Hydronium.Core.Exceptions;
using Hydronium.Core.Instructions;

namespace Hydronium.Core.Ssa;

// Allows us to check the integrity of SSA after each optimization pass
// ai-generated, but works well.
/// <summary>
/// Checks that a closure's IR still satisfies SSA invariants.
/// </summary>
public static class SsaVerifier
{
    private sealed record Ops(Variable[] Defs, Variable[] Uses);

    /// <summary>
    /// Throws <see cref="SsaVerificationException"/> if <paramref name="closure"/> violates SSA at <paramref name="stage"/>.
    /// </summary>
    /// <param name="closure">The closure to check.</param>
    /// <param name="stage">The pipeline stage label, used in the exception message.</param>
    /// <param name="checkReadLocations">Whether to also verify read-location bookkeeping.</param>
    public static void Verify(Closure closure, string stage, bool checkReadLocations = true)
    {
        var errors = Check(closure, checkReadLocations);

        if (errors.Count > 0)
        {
            throw new SsaVerificationException($"{stage} [closure with {closure.ArgumentCount} arg(s)]", errors);
        }
    }

    /// <summary>
    /// Returns the list of SSA violations in <paramref name="closure"/> (empty when valid).
    /// </summary>
    /// <param name="closure">The closure to check.</param>
    /// <param name="checkReadLocations">Whether to also verify read-location bookkeeping.</param>
    /// <returns>The list of SSA violations; empty when the closure is valid.</returns>
    public static List<string> Check(Closure closure, bool checkReadLocations = true)
    {
        var errors = new List<string>();

        var blocks = OrderBlocks(closure);
        var ids = new Dictionary<BasicBlock, int>();

        for (int i = 0; i < blocks.Count; i++)
        {
            ids[blocks[i]] = i;
        }

        string B(BasicBlock block)
        {
            return ids.TryGetValue(block, out int id) ? $"B{id}" : "B?(outside closure)";
        }

        var blockSet = new HashSet<BasicBlock>(blocks);

        var reachable = new HashSet<BasicBlock>();
        var work = new Stack<BasicBlock>();
        work.Push(closure.AssociatedBlock);

        while (work.TryPop(out var current))
        {
            if (!reachable.Add(current))
            {
                continue;
            }

            foreach (var successor in current.Successors)
            {
                work.Push(successor);
            }
        }

        foreach (var block in blocks)
        {
            var instructions = block.Instructions;

            if (block.Terminator is not Instruction terminator)
            {
                errors.Add($"{B(block)}: block has no terminator");
            }
            else
            {
                if (instructions.Count == 0 || !ReferenceEquals(instructions[^1], terminator))
                {
                    errors.Add($"{B(block)}: terminator ({Describe(terminator)}) is not the last instruction");
                }

                var actual = block.Successors.ToHashSet();
                var expected = Targets(terminator).ToHashSet();

                foreach (var missing in expected.Except(actual))
                {
                    errors.Add($"{B(block)}: terminator targets {B(missing)}, but it is missing from Successors");
                }

                foreach (var extra in actual.Except(expected))
                {
                    errors.Add($"{B(block)}: Successors contains {B(extra)}, but the terminator never targets it");
                }
            }

            foreach (var successor in block.Successors)
            {
                if (!blockSet.Contains(successor))
                {
                    errors.Add($"{B(block)}: successor {B(successor)} is not part of the closure");
                }
                else if (!successor.Predecessors.Contains(block))
                {
                    errors.Add(
                        $"{B(block)}: is a successor-source of {B(successor)}, which doesn't list it as a predecessor");
                }
            }

            foreach (var predecessor in block.Predecessors)
            {
                if (!predecessor.Successors.Contains(block))
                {
                    errors.Add(
                        $"{B(block)}: lists {B(predecessor)} as predecessor, which doesn't list it as a successor");
                }
            }

            var preds = block.Predecessors.ToList();
            bool seenNonPhi = false;

            for (int i = 0; i < instructions.Count; i++)
            {
                if (instructions[i] is not PhiInstruction phi)
                {
                    seenNonPhi = true;
                    continue;
                }

                if (seenNonPhi)
                {
                    errors.Add($"{B(block)} #{i}: phi '{phi.Destination.Name}' appears after a non-phi instruction");
                }

                var candidatePreds = phi.Candidates.Select(c => c.Predecessor).ToList();

                foreach (var p in preds.Except(candidatePreds))
                {
                    errors.Add(
                        $"{B(block)} #{i}: phi '{phi.Destination.Name}' has no candidate for predecessor {B(p)}");
                }

                foreach (var p in candidatePreds.Distinct().Except(preds))
                {
                    errors.Add(
                        $"{B(block)} #{i}: phi '{phi.Destination.Name}' has a candidate from {B(p)}, which is not a predecessor");
                }

                foreach (var group in candidatePreds.GroupBy(p => p).Where(g => g.Count() > 1))
                {
                    errors.Add(
                        $"{B(block)} #{i}: phi '{phi.Destination.Name}' has {group.Count()} candidates for {B(group.Key)}");
                }
            }
        }

        if (errors.Count > 0)
        {
            return errors;
        }

        // Single definition
        var defs = new Dictionary<Variable, (BasicBlock Block, int Index)>();
        var unknownTypes = new HashSet<Type>();

        foreach (var block in blocks)
        {
            var instructions = block.Instructions;

            for (int i = 0; i < instructions.Count; i++)
            {
                var instruction = instructions[i];
                var ops = Operands(instruction);

                if (ops is null)
                {
                    if (unknownTypes.Add(instruction.GetType()))
                    {
                        errors.Add(
                            $"verifier doesn't know instruction '{instruction.GetType().Name}' (add it to Operands)");
                    }

                    continue;
                }

                foreach (var def in ops.Defs)
                {
                    if (!defs.TryAdd(def, (block, i)))
                    {
                        errors.Add(
                            $"'{def.Name}' is defined more than once (again at {B(block)} #{i}: {Describe(instruction)})");
                    }
                    else if (def.IsFinalized && !ReferenceEquals(def.GetWriteLocation(), instruction))
                    {
                        errors.Add(
                            $"'{def.Name}' has a stale write location (defined by {Describe(instruction)} at {B(block)} #{i})");
                    }
                }
            }
        }

        // Every use is defined, registered, and dominated by its definition
        var dominators = new DominatorAnalysis(closure);

        void CheckUse(
            Variable variable,
            Instruction user,
            BasicBlock userBlock,
            int userIndex,
            BasicBlock atBlock,
            int atIndex,
            string what)
        {
            string where = $"{B(userBlock)} #{userIndex}: {Describe(user)}";

            if (checkReadLocations && !variable.GetReadLocations().Contains(user))
            {
                errors.Add(
                    $"{where}: {what} '{variable.Name}' is not registered in its read locations (DCE may delete its definition)");
            }

            if (!defs.TryGetValue(variable, out var def))
            {
                errors.Add($"{where}: {what} '{variable.Name}' has no definition in this closure");
                return;
            }

            bool ok;

            if (def.Block == atBlock)
            {
                ok = def.Index < atIndex;
            }
            else if (!reachable.Contains(atBlock))
            {
                return;
            }
            else
            {
                ok = reachable.Contains(def.Block) && dominators.Dominates(def.Block, atBlock);
            }

            if (!ok)
            {
                errors.Add(
                    $"{where}: {what} '{variable.Name}' is defined at {B(def.Block)} #{def.Index}, which does not dominate the use");
            }
        }

        foreach (var block in blocks)
        {
            if (!reachable.Contains(block))
            {
                continue;
            }

            var instructions = block.Instructions;

            for (int i = 0; i < instructions.Count; i++)
            {
                var instruction = instructions[i];

                if (instruction is PhiInstruction phi)
                {
                    // A phi operand is "used" at the end of its predecessor block.
                    foreach (var candidate in phi.Candidates)
                    {
                        CheckUse(candidate.Value, phi, block, i, candidate.Predecessor, int.MaxValue,
                            $"phi candidate from {B(candidate.Predecessor)}:");
                    }

                    continue;
                }

                var ops = Operands(instruction);

                if (ops is null)
                {
                    continue;
                }

                foreach (var use in ops.Uses)
                {
                    CheckUse(use, instruction, block, i, block, i, "operand");
                }
            }
        }

        return errors;
    }

    private static BasicBlock[] Targets(Instruction? terminator)
    {
        return terminator switch
        {
            JumpInstruction j => [j.Target],
            JumpIfInstruction j => [j.TruthyTarget, j.FalsyTarget],
            NumericForLoopInstruction n => [n.Body, n.Exit],
            GenericForLoopInstruction g => [g.Body, g.Exit],
            _ => [],
        };
    }

    private static Ops? Operands(Instruction instruction)
    {
        return InstructionOperands.Of(instruction) is { } operands
            ? new Ops([.. operands.Defs], [.. operands.Uses])
            : null;
    }

    private static string Describe(Instruction instruction)
    {
        var name = instruction.GetType().Name.Replace("Instruction", "");
        var ops = Operands(instruction);

        return ops is { Defs.Length: > 0 } ? $"{name} -> {ops.Defs[0].Name}" : name;
    }

    private static List<BasicBlock> OrderBlocks(Closure closure)
    {
        var members = new HashSet<BasicBlock>(closure.Blocks);
        var seen = new HashSet<BasicBlock>();
        var order = new List<BasicBlock>();
        var queue = new Queue<BasicBlock>();
        queue.Enqueue(closure.AssociatedBlock);

        while (queue.TryDequeue(out var block))
        {
            if (!members.Contains(block) || !seen.Add(block))
            {
                continue;
            }

            order.Add(block);

            foreach (var successor in block.Successors)
            {
                queue.Enqueue(successor);
            }
        }

        foreach (var block in closure.Blocks)
        {
            if (seen.Add(block))
            {
                order.Add(block);
            }
        }

        return order;
    }
}