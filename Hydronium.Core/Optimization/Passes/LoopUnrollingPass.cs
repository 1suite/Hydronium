using Hydronium.Core.Analysis;
using Hydronium.Core.Instructions;

namespace Hydronium.Core.Optimization.Passes;

/// <summary>
/// Fully unrolls numeric-for loops whose trip count is a compile-time constant small
/// enough to duplicate the body. The header, body and latch blocks are replaced by
/// one straight-line copy of the body per iteration, with the counter folded to a
/// constant in each copy.
/// </summary>
public class LoopUnrollingPass : IMutationPass
{
    /// <summary>
    /// The highest trip count the pass will unroll.
    /// </summary>
    public const int MaxTripCount = 16;

    /// <summary>
    /// The largest loop body, in instructions, the pass will duplicate.
    /// </summary>
    public const int MaxBodyInstructions = 64;

    /// <summary>
    /// Runs the pass on <paramref name="closure"/>; returns true when the IR changed.
    /// </summary>
    /// <param name="closure">The closure to optimize.</param>
    /// <returns>True when the pass changed the IR.</returns>
    public bool Run(Closure closure)
    {
        var changed = false;

        foreach (var block in closure.Blocks.ToList())
        {
            if (!closure.Blocks.Contains(block))
            {
                continue;
            }

            if (block.Terminator is NumericForLoopInstruction forLoop && TryUnroll(closure, block, forLoop))
            {
                changed = true;
            }
        }

        if (changed)
        {
            closure.PruneStalePhiCandidates();
        }

        return changed;
    }

    // A loop is unrollable when it has the simple shape the frontend produces:
    // preheader -> header -> { body, exit }, body -> latch -> header, with nothing
    // else inside the loop, and a counter phi fed by the preheader and the latch.
    private static bool TryUnroll(Closure closure, BasicBlock header, NumericForLoopInstruction forLoop)
    {
        var body = forLoop.Body;
        var exit = forLoop.Exit;

        if (header == closure.AssociatedBlock || body == closure.AssociatedBlock || exit == closure.AssociatedBlock)
        {
            return false;
        }

        if (body == header || body == exit || exit == header)
        {
            return false;
        }

        if (header.Predecessors.Count != 2 || !header.Successors.SetEquals([body, exit]))
        {
            return false;
        }

        var preheader = header.Predecessors.FirstOrDefault(
            p => p.Terminator is JumpInstruction jump && jump.Target == header);

        if (preheader is null || preheader == exit)
        {
            return false;
        }

        var latch = header.Predecessors.Single(p => p != preheader);

        if (latch.Terminator is not JumpInstruction latchJump || latchJump.Target != header)
        {
            return false;
        }

        if (!body.Predecessors.SetEquals([header]) || !body.Successors.SetEquals([latch]))
        {
            return false;
        }

        if (body.Terminator is not JumpInstruction bodyJump || bodyJump.Target != latch)
        {
            return false;
        }

        if (!latch.Predecessors.SetEquals([body]) || !latch.Successors.SetEquals([header]))
        {
            return false;
        }

        // The header must hold nothing but phis and the loop terminator.
        var headerPhis = header.Instructions.OfType<PhiInstruction>().ToList();

        if (headerPhis.Count + 1 != header.Instructions.Count)
        {
            return false;
        }

        var counterPhi = headerPhis.FirstOrDefault(p => p.Destination == forLoop.Counter);

        if (counterPhi is null || counterPhi.Candidates.Count != 2)
        {
            return false;
        }

        var initCandidate = counterPhi.Candidates.FirstOrDefault(c => c.Predecessor == preheader);
        var latchCandidate = counterPhi.Candidates.FirstOrDefault(c => c.Predecessor == latch);

        if (initCandidate is null || latchCandidate is null)
        {
            return false;
        }

        if (!LoopTripCount.TryGetConstant(initCandidate.Value, out var start)
            || !LoopTripCount.TryGetConstant(forLoop.Limit, out var limit)
            || !LoopTripCount.TryGetConstant(forLoop.Step, out var step))
        {
            return false;
        }

        var tripCount = LoopTripCount.FromBounds(start, limit, step);

        if (tripCount < 0 || tripCount > MaxTripCount)
        {
            return false;
        }

        // A body without branches holds no phis; anything else (break, continue,
        // nested loops, closures) keeps the loop as it is.
        var bodyInstructions = body.Instructions.Where(i => !ReferenceEquals(i, body.Terminator)).ToList();

        if (bodyInstructions.Count > MaxBodyInstructions
            || bodyInstructions.Any(i => i is PhiInstruction or LoadClosureInstruction))
        {
            return false;
        }

        // Every loop-carried phi needs its preheader value and the value the body
        // hands to the latch, so iteration i can be fed from iteration i - 1.
        var carried = new List<(PhiInstruction HeaderPhi, Variable PreheaderValue, Variable BodyValue)>();

        foreach (var phi in headerPhis.Where(p => p != counterPhi))
        {
            var pre = phi.Candidates.FirstOrDefault(c => c.Predecessor == preheader);
            var lat = phi.Candidates.FirstOrDefault(c => c.Predecessor == latch);

            if (pre is null || lat is null)
            {
                return false;
            }

            var latchPhi = latch.Instructions
                .OfType<PhiInstruction>()
                .FirstOrDefault(p => p.Destination == lat.Value);
            var bodyCandidate = latchPhi?.Candidates.FirstOrDefault(c => c.Predecessor == body);

            if (bodyCandidate is null)
            {
                return false;
            }

            carried.Add((phi, pre.Value, bodyCandidate.Value));
        }

        if (tripCount == 0)
        {
            UnrollZeroTrip(preheader, header, body, latch, exit, headerPhis);
            return true;
        }

        Unroll(
            closure,
            preheader,
            header,
            body,
            latch,
            exit,
            forLoop,
            headerPhis,
            start,
            step,
            tripCount,
            carried,
            bodyInstructions);
        return true;
    }

    // Clones the body once per iteration into a straight-line chain the preheader
    // jumps into, and the last copy jumps to the exit.
    private static void Unroll(
        Closure closure,
        BasicBlock preheader,
        BasicBlock header,
        BasicBlock body,
        BasicBlock latch,
        BasicBlock exit,
        NumericForLoopInstruction forLoop,
        List<PhiInstruction> headerPhis,
        double start,
        double step,
        long tripCount,
        List<(PhiInstruction HeaderPhi, Variable PreheaderValue, Variable BodyValue)> carried,
        List<Instruction> bodyInstructions)
    {
        var bodyDefs = bodyInstructions
            .SelectMany(i => InstructionOperands.Of(i)?.Defs ?? (IReadOnlyList<Variable>)[])
            .Distinct()
            .ToList();

        var bodies = new List<BasicBlock>();
        Dictionary<Variable, Variable>? previousMap = null;

        for (var i = 0; i < tripCount; i++)
        {
            var newBody = new BasicBlock(closure, null);
            var map = new Dictionary<Variable, Variable>();
            var blockMap = new Dictionary<BasicBlock, BasicBlock> { [body] = newBody };

            foreach (var def in bodyDefs)
            {
                map[def] = new Variable($"{def.Name}_unroll{i}");
            }

            // The counter is a constant in every iteration.
            var counterVariable = new Variable($"{forLoop.Counter.Name}_unroll{i}");
            map[forLoop.Counter] = counterVariable;
            EmitConstant(newBody, start + i * step, counterVariable);

            // Carried values enter iteration 0 from the preheader and later
            // iterations from the previous copy of the body.
            foreach (var (headerPhi, preheaderValue, bodyValue) in carried)
            {
                var incoming = i == 0
                    ? preheaderValue
                    : previousMap!.TryGetValue(bodyValue, out var mapped) ? mapped : bodyValue;

                map[headerPhi.Destination] = incoming;
            }

            foreach (var instruction in bodyInstructions)
            {
                var cloned = instruction.Clone(map, blockMap, newBody)!;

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

                newBody.Instructions.Add(cloned);
            }

            bodies.Add(newBody);
            previousMap = map;
        }

        // The value a carried variable holds after the loop is the one the last body
        // copy produced, not the one that entered it.
        var exitValues = new Dictionary<PhiInstruction, Variable>();

        foreach (var (headerPhi, _, bodyValue) in carried)
        {
            exitValues[headerPhi] = bodyValue;
        }

        foreach (var phi in headerPhis)
        {
            exitValues.TryAdd(phi, phi.Destination);
        }

        Variable MapExitValue(Variable value)
        {
            return headerPhis.FirstOrDefault(p => p.Destination == value) is { } headerPhi
                ? previousMap![exitValues[headerPhi]]
                : previousMap!.TryGetValue(value, out var mapped) ? mapped : value;
        }

        Rewire(preheader, header, bodies[0]);

        for (var i = 0; i < bodies.Count; i++)
        {
            var next = i + 1 < bodies.Count ? bodies[i + 1] : exit;
            bodies[i].InstructionEmitter.Jump(next);
            bodies[i].AddSuccessor(next);
            next.AddPredecessor(bodies[i]);
        }

        // The header's exit edge becomes the last body copy's edge.
        foreach (var phi in exit.Instructions.OfType<PhiInstruction>().ToList())
        {
            var candidate = phi.Candidates.FirstOrDefault(c => c.Predecessor == header);

            if (candidate is null)
            {
                continue;
            }

            var value = MapExitValue(candidate.Value);
            phi.RemoveCandidate(candidate);
            phi.AddCandidate(value, bodies[^1]);
        }

        // Values the header phis merged are read after the loop too (the exit block
        // and beyond), so point those reads at the last iteration's incoming value.
        PatchExitReads(header, body, latch, headerPhis, phi => previousMap![exitValues[phi]]);

        Teardown(header, body, latch);
    }

    // A loop that never runs becomes a plain jump to the exit, carrying the
    // pre-loop values along the header's exit edge.
    private static void UnrollZeroTrip(
        BasicBlock preheader,
        BasicBlock header,
        BasicBlock body,
        BasicBlock latch,
        BasicBlock exit,
        List<PhiInstruction> headerPhis)
    {
        Rewire(preheader, header, exit);

        foreach (var phi in exit.Instructions.OfType<PhiInstruction>().ToList())
        {
            var candidate = phi.Candidates.FirstOrDefault(c => c.Predecessor == header);

            if (candidate is null)
            {
                continue;
            }

            var value = candidate.Value;
            var headerPhi = headerPhis.FirstOrDefault(p => p.Destination == candidate.Value);

            if (headerPhi is not null)
            {
                value = headerPhi.Candidates.Single(c => c.Predecessor == preheader).Value;
            }

            phi.RemoveCandidate(candidate);
            phi.AddCandidate(value, preheader);
        }

        PatchExitReads(
            header,
            body,
            latch,
            headerPhis,
            phi => phi.Candidates.Single(c => c.Predecessor == preheader).Value);

        Teardown(header, body, latch);
    }

    // Points the preheader at `first` instead of the header. When `first` is the
    // exit itself the loop body never runs and the preheader jumps straight out.
    private static void Rewire(BasicBlock preheader, BasicBlock header, BasicBlock first)
    {
        var oldJump = (JumpInstruction)preheader.Terminator!;
        preheader.RemoveInstruction(oldJump);
        preheader.ClearTerminator();
        preheader.Successors.Remove(header);
        preheader.InstructionEmitter.Jump(first);
        preheader.AddSuccessor(first);
        first.AddPredecessor(preheader);
    }

    // Redirects every read of a header phi outside the loop to the value the loop
    // exits with. Reads inside the loop die with the loop blocks.
    private static void PatchExitReads(
        BasicBlock header,
        BasicBlock body,
        BasicBlock latch,
        List<PhiInstruction> headerPhis,
        Func<PhiInstruction, Variable> exitValue)
    {
        foreach (var phi in headerPhis)
        {
            var replacement = exitValue(phi);

            foreach (var read in phi.Destination.GetReadLocations().ToArray())
            {
                if (read.Parent == header || read.Parent == body || read.Parent == latch)
                {
                    continue;
                }

                read.PatchOperands(phi.Destination, replacement);
            }
        }
    }

    private static void Teardown(BasicBlock header, BasicBlock body, BasicBlock latch)
    {
        latch.Disconnect();
        body.Disconnect();
        header.Disconnect();

        latch.Prune();
        body.Prune();
        header.Prune();
    }

    private static void EmitConstant(BasicBlock block, double value, Variable destination)
    {
        if (value == Math.Floor(value) && Math.Abs(value) <= long.MaxValue)
        {
            block.InstructionEmitter.LoadInteger((long)value, destination);
        }
        else
        {
            block.InstructionEmitter.LoadNumber(value, destination);
        }
    }

}