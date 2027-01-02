using Hydronium.Core;
using Hydronium.Core.Analysis;
using Hydronium.Core.ControlFlow.Nodes;
using Hydronium.Core.Instructions;

/// <summary>
/// Recovers a structured control-flow tree (if/loops/break/continue) from a closure's CFG.
/// </summary>
public class ControlFlowBuilder
{
    private readonly Closure _closure;
    private readonly DominatorAnalysis _dominators;
    private readonly NaturalLoopAnalysis _naturalLoops;
    private readonly Dictionary<BasicBlock, int> _rpoIndex = [];
    private readonly Dictionary<BasicBlock, BasicBlock?> _loopJoins = [];
    private readonly Dictionary<BasicBlock, HashSet<BasicBlock>> _afterLoops = [];
    private readonly Dictionary<BasicBlock, HashSet<BasicBlock>> _blocksLeavingLoop = [];
    private readonly Dictionary<BasicBlock, HashSet<BasicBlock>> _blocksRestartingLoop = [];
    private readonly Dictionary<(BasicBlock Start, BasicBlock Dominator), HashSet<BasicBlock>> _reachableWithin = [];
    private readonly Dictionary<(BasicBlock Start, BasicBlock Header), bool> _reachesLoopHeader = [];
    private readonly HashSet<BasicBlock> _activeLoops = [];
    private readonly HashSet<BasicBlock> _activeBranches = [];
    private LoopExitScope? _loopExit;
    private bool _cutByLoopBoundary;
    private BasicBlock? _cutBlock;

    // The loop a `break` can leave. `Skipped` is set when the body jumps past the
    // loop's exit chain, which the emitted `break` cannot do: `break` lands after
    // the loop statement, where that chain sits.
    private sealed class LoopExitScope(BasicBlock header)
    {
        public BasicBlock Header = header;
        public Variable Flag = new("__exit");
        public bool Skipped;
        public BasicBlock? CutBlock;
    }

    /// <summary>
    /// Prepares structuring of <paramref name="closure"/>'s control flow.
    /// </summary>
    /// <param name="closure">The closure whose CFG is structured.</param>
    public ControlFlowBuilder(Closure closure)
    {
        _closure = closure;
        _dominators = new DominatorAnalysis(closure);
        _naturalLoops = new NaturalLoopAnalysis(closure, _dominators);

        var rpo = ComputeReversePostOrder(closure);

        for (int i = 0; i < rpo.Count; i++)
        {
            _rpoIndex[rpo[i]] = i;
        }

    }

    /// <summary>
    /// Structures the whole closure into a single <see cref="StructuredNode"/> tree.
    /// </summary>
    /// <returns>The structured tree covering the whole closure.</returns>
    public StructuredNode Structure()
    {
        return StructureRegion(_closure.AssociatedBlock, exitBlock: null, currentLoopHeader: null);
    }

    private SequenceNode StructureRegion(
        BasicBlock? start,
        BasicBlock? exitBlock,
        BasicBlock? currentLoopHeader,
        BasicBlock? loopToLeave = null,
        LoopExitScope? loopExit = null)
    {
        var nodes = new List<StructuredNode>();
        var current = start;
        var visited = new HashSet<BasicBlock>(); // guards against a structuring bug looping forever

        // The blocks the code after the loop is made of. An arm that leaves the loop
        // owns only the blocks before the join: once it reaches one of these it is
        // structuring the code the loop's own exit chain already covers.
        var afterLoop = loopToLeave is not null && exitBlock is not null
            ? ReachableFrom(exitBlock)
            : null;

        var outerLoopExit = _loopExit;
        _loopExit = loopExit ?? outerLoopExit;

        try
        {

            // A block that dominates the header of the loop being left stands before that
            // loop, so an arm that reaches one has left the loop by its own jump: the
            // region ends and the caller adds the `break`.
            while (current is not null
                && current != exitBlock
                && (loopToLeave is null
                    || (!_dominators.Dominates(current, loopToLeave)
                        && (afterLoop is null || !afterLoop.Contains(current)))))
            {
                // Reaching the header of the loop being structured is the back edge:
                // the body starts over, which is what a trailing `continue` says. A node
                // that already leaves the body on every path says it too, and keeping it
                // last is what lets the arms of a tail `if` drop their own `continue`.
                if (nodes.Count > 0 && current == currentLoopHeader)
                {
                    if (!EndsInJump(nodes[^1]))
                    {
                        nodes.Add(new ContinueNode());
                    }

                    current = null;
                    continue;
                }

                if (!visited.Add(current))
                {
                    throw new InvalidOperationException(
                        $"Structuring revisited a block without a loop header: CFG may be irreducible.");
                }

                if (_naturalLoops.IsHeader(current)
                    && current != currentLoopHeader
                    && (current.Terminator is not (NumericForLoopInstruction or GenericForLoopInstruction)
                        || IsRepeatedFor(current)))
                {
                    var scope = new LoopExitScope(current);
                    var loop = StructureLoop(current, scope);
                    current = LoopExit(current);

                    bool continues = current is not null && current == currentLoopHeader;

                    if (scope.Skipped)
                    {
                        var guarded = GuardedExit(current, exitBlock, scope);
                        nodes.Add(new FlaggedLoopNode(
                            scope.Flag,
                            loop,
                            AfterLoop(current, guarded, currentLoopHeader, continues, loopToLeave)));

                        // The region carries on where the `break` landed: that block
                        // runs whether or not the loop was left through it.
                        current = continues ? null : guarded;
                        continue;
                    }

                    nodes.Add(loop);

                    if (continues)
                    {
                        nodes.Add(new ContinueNode());
                        current = null;
                    }

                    continue;
                }

                nodes.Add(new BasicBlockNode(current));

                switch (current.Terminator)
                {
                    case ReturnInstruction:
                        current = null;
                        break;

                    case JumpInstruction jump:
                        if (currentLoopHeader is not null && jump.Target == currentLoopHeader)
                        {
                            nodes.Add(new ContinueNode());
                            current = null;
                        }
                        else
                        {
                            current = jump.Target;
                        }

                        break;

                    case JumpIfInstruction jumpIf:
                        current = StructureIf(jumpIf, currentLoopHeader, exitBlock, nodes, loopToLeave);
                        break;

                    case NumericForLoopInstruction numFor:
                        current = StructureFor(numFor.Exit, current, exitBlock, currentLoopHeader, loopToLeave, nodes, scope => new NumericForNode(
                            numFor.Counter, numFor.Limit, numFor.Step,
                            StructureRegion(
                                numFor.Body,
                                exitBlock: numFor.Exit,
                                currentLoopHeader: current,
                                loopExit: scope),
                            numFor.Body, numFor.Exit));
                        break;

                    case GenericForLoopInstruction genFor:
                        current = StructureFor(genFor.Exit, current, exitBlock, currentLoopHeader, loopToLeave, nodes, scope => new GenericForNode(
                            genFor.Iterator, genFor.State, genFor.Control, genFor.LoopVariables,
                            StructureRegion(
                                genFor.Body,
                                exitBlock: genFor.Exit,
                                currentLoopHeader: current,
                                loopExit: scope),
                            genFor.Body, genFor.Exit));
                        break;

                    case null:
                        throw new InvalidOperationException($"Block has no terminator during structuring.");

                    default:
                        throw new NotSupportedException(
                            $"Unhandled terminator '{current.Terminator.GetType().Name}' during structuring.");
                }
            }

            // Whether the region stopped because it left the loop rather than because
            // it reached the join the loop's exit chain ends at, and where it stopped.
            _cutByLoopBoundary = loopToLeave is not null
                && exitBlock is not null
                && current is not null
                && current != exitBlock;
            _cutBlock = _cutByLoopBoundary ? current : null;

            return new SequenceNode(nodes);
        }
        finally
        {
            _loopExit = outerLoopExit;
        }
    }

    private LoopNode StructureLoop(BasicBlock header, LoopExitScope scope)
    {
        if (!_activeLoops.Add(header))
        {
            throw new InvalidOperationException("Structuring re-entered an active loop header: CFG may be irreducible.");
        }

        try
        {
            var inner = StructureRegion(
                header,
                exitBlock: null,
                currentLoopHeader: header,
                loopExit: scope);

            return new LoopNode(inner);
        }
        finally
        {
            _activeLoops.Remove(header);
        }
    }

    // Structures a `for` body. When a `break` in it skipped the loop's exit chain,
    // the loop is wrapped in the guarded form and the rest of the region becomes its
    // exit chain; the caller then ends the region there.
    private BasicBlock? StructureFor(
        BasicBlock exit,
        BasicBlock header,
        BasicBlock? exitBlock,
        BasicBlock? currentLoopHeader,
        BasicBlock? loopToLeave,
        List<StructuredNode> nodes,
        Func<LoopExitScope, StructuredNode> build)
    {

        var scope = new LoopExitScope(header);
        var loop = build(scope);

        if (!scope.Skipped)
        {
            nodes.Add(loop);
            return exit;
        }

        var guarded = GuardedExit(exit, exitBlock, scope);
        nodes.Add(new FlaggedLoopNode(
            scope.Flag,
            loop,
            AfterLoop(exit, guarded, currentLoopHeader, continues: exit == currentLoopHeader, loopToLeave)));

        // The region carries on where the `break` landed: that block runs whether or
        // not the loop was left through it.
        return exit == currentLoopHeader ? null : guarded;
    }

    // What follows a loop, once the loop itself owns the blocks up to its join: the
    // rest of the enclosing region, or a jump back to the loop enclosing this one.
    private SequenceNode AfterLoop(
        BasicBlock? exit,
        BasicBlock? exitBlock,
        BasicBlock? currentLoopHeader,
        bool continues,
        BasicBlock? loopToLeave = null)
    {
        return continues
            ? new SequenceNode([new ContinueNode()])
            : StructureRegion(exit, exitBlock, currentLoopHeader, loopToLeave);
    }

    // The code a `break` skips stops where the break landed: only that much of the
    // loop's exit chain may be guarded, or the region after the loop is swallowed.
    private BasicBlock? GuardedExit(BasicBlock? exit, BasicBlock? exitBlock, LoopExitScope scope)
    {
        return exit is not null && scope.CutBlock is { } cut && ReachableFrom(exit).Contains(cut)
            ? cut
            : exitBlock;
    }

    private BasicBlock? LoopExit(BasicBlock header)
    {
        return GetLoopJoin(header);
    }

    private SequenceNode StructureArm(
        BasicBlock target,
        BasicBlock? exitBlock,
        BasicBlock? loopHeader,
        BasicBlock? loopToLeave = null)
    {
        if (loopHeader is not null && target == loopHeader)
        {
            return new SequenceNode([new ContinueNode()]);
        }

        var region = StructureRegion(target, exitBlock, loopHeader, loopToLeave);

        if (loopToLeave is null || !_cutByLoopBoundary || EndsInJump(region))
        {
            return region;
        }

        var nodes = new List<StructuredNode>(region.Children);
        var join = GetLoopJoin(loopToLeave);

        if (join is not null
            && _cutBlock != join
            && _loopExit is { } scope
            && scope.Header == loopToLeave)
        {
            scope.Skipped = true;
            scope.CutBlock ??= _cutBlock;
            nodes.Add(new SetFlagNode(scope.Flag));
        }

        nodes.Add(new BreakNode());
        return new SequenceNode(nodes);
    }

    // The blocks an arm owns before the loop starts over, closed by the `continue` the
    // arm needs unless it already ends on a jump of its own.
    private SequenceNode RestartArm(BasicBlock target, BasicBlock header)
    {
        var region = StructureRegion(target, exitBlock: header, currentLoopHeader: header);

        if (EndsInJump(region))
        {
            return region;
        }

        var nodes = new List<StructuredNode>(region.Children)
        {
            new ContinueNode(),
        };

        return new SequenceNode(nodes);
    }

    private SequenceNode StructureExitArm(BasicBlock target, BasicBlock? join, BasicBlock loopHeader)
    {

        if (target == join)
        {
            return new SequenceNode([new BreakNode()]);
        }

        var region = StructureRegion(
            target,
            exitBlock: join,
            currentLoopHeader: null,
            loopToLeave: loopHeader);
        bool skipped = _cutByLoopBoundary;

        if (EndsInJump(region))
        {
            return region;
        }

        var nodes = new List<StructuredNode>(region.Children);

        // The arm jumped past the loop's exit chain instead of running into it: the
        // emitted `break` would land on that chain, so it has to know.
        if (skipped && _loopExit is { } scope && scope.Header == loopHeader)
        {
            scope.Skipped = true;
            scope.CutBlock ??= _cutBlock;
            nodes.Add(new SetFlagNode(scope.Flag));
        }

        nodes.Add(new BreakNode());
        return new SequenceNode(nodes);
    }

    private static bool EndsInJump(StructuredNode node)
    {
        return node switch
        {
            SequenceNode seq => seq.Children.Count > 0 && EndsInJump(seq.Children[^1]),
            BasicBlockNode block => block.Block.Terminator is ReturnInstruction,
            BreakNode or ContinueNode => true,
            IfNode ifNode => ifNode.Else is not null && EndsInJump(ifNode.Then) && EndsInJump(ifNode.Else),
            _ => false,
        };
    }

    private BasicBlock? GetLoopJoin(BasicBlock header)
    {
        if (!_loopJoins.TryGetValue(header, out var join))
        {
            join = ComputeLoopJoin(header);
            _loopJoins[header] = join;
        }

        return join;
    }

    // A `for` whose exit block is reached from its own body is run again by a loop
    // around it: `repeat for i = 1, 2 do end until c` runs the whole `for` each time.
    // Such a header belongs to the enclosing loop, not to the `for` statement.
    private bool IsRepeatedFor(BasicBlock header)
    {
        return header.Terminator switch
        {
            NumericForLoopInstruction numFor => _naturalLoops.GetBody(header).Contains(numFor.Exit),
            GenericForLoopInstruction genFor => _naturalLoops.GetBody(header).Contains(genFor.Exit),
            _ => false,
        };
    }

    private BasicBlock? ComputeLoopJoin(BasicBlock header)
    {
        if (!IsRepeatedFor(header))
        {
            switch (header.Terminator)
            {
                case NumericForLoopInstruction numFor:
                    return numFor.Exit;

                case GenericForLoopInstruction genFor:
                    return genFor.Exit;
            }
        }

        var body = _naturalLoops.GetBody(header);
        var targets = new List<BasicBlock>();

        foreach (var block in body)
        {
            foreach (var successor in block.Successors)
            {
                if (!body.Contains(successor) && !targets.Contains(successor))
                {
                    targets.Add(successor);
                }
            }
        }

        targets.RemoveAll(target => target.Terminator is ReturnInstruction);

        if (targets.Count == 0)
        {
            return null; // infinite loop, or every exit returns
        }

        if (targets.Count == 1)
        {
            return targets[0];
        }

        HashSet<BasicBlock>? common = null;

        foreach (var target in targets)
        {
            var reach = ForwardReachable(target);

            if (common is null)
            {
                common = reach;
            }
            else
            {
                common.IntersectWith(reach);
            }
        }

        BasicBlock? best = null;

        foreach (var candidate in common!)
        {
            if (best is null || _rpoIndex[candidate] < _rpoIndex[best])
            {
                best = candidate;
            }
        }

        return best;
    }

    private HashSet<BasicBlock> ReachableFrom(BasicBlock start)
    {
        if (_afterLoops.TryGetValue(start, out var cached))
        {
            return cached;
        }

        var seen = new HashSet<BasicBlock> { start };
        var stack = new Stack<BasicBlock>();
        stack.Push(start);

        while (stack.TryPop(out var block))
        {
            foreach (var successor in block.Successors)
            {
                if (seen.Add(successor))
                {
                    stack.Push(successor);
                }
            }
        }

        _afterLoops[start] = seen;
        return seen;
    }

    private HashSet<BasicBlock> ForwardReachable(BasicBlock start)
    {
        var seen = new HashSet<BasicBlock> { start };
        var stack = new Stack<BasicBlock>();
        stack.Push(start);

        while (stack.TryPop(out var block))
        {
            int blockIndex = _rpoIndex[block];

            foreach (var successor in block.Successors)
            {
                if (_rpoIndex[successor] > blockIndex && seen.Add(successor))
                {
                    stack.Push(successor);
                }
            }
        }

        return seen;
    }

    private BasicBlock? StructureIf(
        JumpIfInstruction jumpIf,
        BasicBlock? currentLoopHeader,
        BasicBlock? exitBlock,
        List<StructuredNode> nodes,
        BasicBlock? loopToLeave = null)
    {
        var branchBlock = jumpIf.Parent;
        var truthy = jumpIf.TruthyTarget;
        var falsy = jumpIf.FalsyTarget;

        if (!_activeBranches.Add(branchBlock))
        {
            throw new InvalidOperationException("Structuring re-entered an active branch block: CFG may be irreducible.");
        }

        try
        {

            if (currentLoopHeader is not null)
            {
                var loopBody = _naturalLoops.GetBody(currentLoopHeader);
                bool truthyLeaves = LeavesLoop(truthy, loopBody, currentLoopHeader);
                bool falsyLeaves = LeavesLoop(falsy, loopBody, currentLoopHeader);

                if (truthyLeaves || falsyLeaves)
                {
                    var join = GetLoopJoin(currentLoopHeader);

                    if (truthyLeaves && falsyLeaves)
                    {
                        nodes.Add(new IfNode(
                            jumpIf.Condition,
                            StructureExitArm(truthy, join, currentLoopHeader),
                            StructureExitArm(falsy, join, currentLoopHeader)));
                        return null;
                    }

                    if (truthyLeaves)
                    {
                        nodes.Add(new IfNode(
                            jumpIf.Condition,
                            StructureExitArm(truthy, join, currentLoopHeader),
                            null));

                        if (falsy == currentLoopHeader)
                        {
                            nodes.Add(new ContinueNode());
                            return null;
                        }

                        return falsy;
                    }

                    // Only the falsy arm leaves the loop, so the guard is written for it and
                    // the region carries on at the truthy target. Handing the rest of the body
                    // to the other arm instead would emit it inside the arm, once per enclosing
                    // branch: a region of nested branches then costs exponentially much to
                    // structure, and its blocks end up duplicated in the output.
                    nodes.Add(new IfNode(
                        jumpIf.Condition,
                        new SequenceNode([]),
                        StructureExitArm(falsy, join, currentLoopHeader)));

                    if (truthy == currentLoopHeader)
                    {
                        nodes.Add(new ContinueNode());
                        return null;
                    }

                    return truthy;
                }

                // One arm runs back to the header while the other keeps going: the arm that
                // restarts owns only the blocks up to the back edge, and its `continue` closes
                // it. Handing the rest of the body to the other arm instead would emit that
                // body inside the arm, once per enclosing branch.
                bool truthyRestarts = RestartsLoop(truthy, loopBody, currentLoopHeader);
                bool falsyRestarts = RestartsLoop(falsy, loopBody, currentLoopHeader);

                if (truthyRestarts != falsyRestarts)
                {
                    if (truthyRestarts)
                    {
                        nodes.Add(new IfNode(jumpIf.Condition, RestartArm(truthy, currentLoopHeader), null));
                        return falsy;
                    }

                    nodes.Add(new IfNode(jumpIf.Condition, new SequenceNode([]), RestartArm(falsy, currentLoopHeader)));
                    return truthy;
                }
            }

            var merge = FindMerge(branchBlock, truthy, falsy, currentLoopHeader);

            // An arm with no merge of its own still stops where the region it sits in ends: the region's
            // exit belongs to the enclosing structure. Without this an arm that flows on walks the rest
            // of the region, and everything the region covers is emitted once per nested branch.
            var boundary = merge ?? exitBlock;

            if (falsy == merge)
            {
                var then = StructureArm(truthy, boundary, currentLoopHeader, loopToLeave);
                nodes.Add(new IfNode(jumpIf.Condition, then, null));
            }
            else
            {
                var then = StructureArm(truthy, boundary, currentLoopHeader, loopToLeave);
                var @else = StructureArm(falsy, boundary, currentLoopHeader, loopToLeave);
                nodes.Add(new IfNode(jumpIf.Condition, then, @else));
            }

            return merge;
        }
        finally
        {
            _activeBranches.Remove(branchBlock);
        }
    }

    // Whether every path from `target` leaves the loop body. A block that breaks out
    // of the loop is not necessarily outside the body: `if c then done = true break
    // end` leaves through the block that sets the flag, and only the jump after it
    // crosses the edge. A path that reaches the header starts the loop again, so it
    // does not leave.
    private bool LeavesLoop(BasicBlock target, IReadOnlySet<BasicBlock> body, BasicBlock header)
    {
        if (!body.Contains(target))
        {
            return true;
        }

        // Which blocks leave depends on the loop alone, so it is answered once per header
        // rather than once per branch: a deep body is walked by every branch in it.
        if (!_blocksLeavingLoop.TryGetValue(header, out var leaves))
        {
            _blocksLeavingLoop[header] = leaves = ComputeBlocksLeavingLoop(body, header);
        }

        return leaves.Contains(target);
    }

    // Whether every path from `start` runs back to the header, which is what the body of a
    // loop does when an arm `continue`s: the arm owns the blocks up to the back edge and
    // nothing after it. A jump to the header counts as a restart, a path that leaves the
    // body does not.
    private bool RestartsLoop(BasicBlock start, IReadOnlySet<BasicBlock> body, BasicBlock header)
    {
        if (start == header)
        {
            return true;
        }

        if (!_blocksRestartingLoop.TryGetValue(header, out var restarts))
        {
            _blocksRestartingLoop[header] = restarts = ComputeBlocksRestartingLoop(body, header);
        }

        return restarts.Contains(start);
    }

    // The greatest set of blocks from which the header is unavoidable inside the body:
    // blocks with a successor outside it are dropped, then the predecessors of every block
    // dropped that way that no longer restart through all of their successors.
    private static HashSet<BasicBlock> ComputeBlocksRestartingLoop(
        IReadOnlySet<BasicBlock> body,
        BasicBlock header)
    {
        var restarts = new HashSet<BasicBlock>(body.Where(block => block != header));
        var pending = new Stack<BasicBlock>();

        foreach (var block in restarts)
        {
            if (block.Successors.Any(successor => !body.Contains(successor)))
            {
                pending.Push(block);
            }
        }

        while (pending.TryPop(out var broken))
        {
            if (!restarts.Remove(broken))
            {
                continue;
            }

            foreach (var predecessor in broken.Predecessors)
            {
                if (predecessor == header
                    || !body.Contains(predecessor)
                    || !restarts.Contains(predecessor))
                {
                    continue;
                }

                if (predecessor.Successors.Any(successor => successor != header
                    && (!body.Contains(successor) || !restarts.Contains(successor))))
                {
                    pending.Push(predecessor);
                }
            }
        }

        return restarts;
    }

    // Starts from the blocks with no successor inside the body, then walks back through the
    // predecessors of every block it accepts.
    private static HashSet<BasicBlock> ComputeBlocksLeavingLoop(
        IReadOnlySet<BasicBlock> body,
        BasicBlock header)
    {
        var leaves = new HashSet<BasicBlock>();
        var pending = new Stack<BasicBlock>();

        foreach (var block in body)
        {
            if (block != header && block.Successors.All(successor => !body.Contains(successor)))
            {
                leaves.Add(block);
                pending.Push(block);
            }
        }

        while (pending.TryPop(out var leaving))
        {
            foreach (var predecessor in leaving.Predecessors)
            {
                if (predecessor == header || !body.Contains(predecessor) || leaves.Contains(predecessor))
                {
                    continue;
                }

                if (predecessor.Successors.All(successor => !body.Contains(successor) || leaves.Contains(successor)))
                {
                    leaves.Add(predecessor);
                    pending.Push(predecessor);
                }
            }
        }

        return leaves;
    }

    private BasicBlock? FindMerge(
        BasicBlock branchBlock,
        BasicBlock truthy,
        BasicBlock falsy,
        BasicBlock? currentLoopHeader)
    {
        var reachableFromTruthy = ReachableWithin(truthy, branchBlock);
        var reachableFromFalsy = ReachableWithin(falsy, branchBlock);
        var loopBody = currentLoopHeader is null
            ? null
            : _naturalLoops.GetBody(currentLoopHeader);
        int branchIndex = _rpoIndex[branchBlock];

        BasicBlock? best = null;

        foreach (var candidate in reachableFromTruthy)
        {
            if (!reachableFromFalsy.Contains(candidate))
            {
                continue;
            }

            if (_rpoIndex[candidate] <= branchIndex)
            {
                continue;
            }

            if (loopBody is not null && !loopBody.Contains(candidate))
            {
                continue;
            }

            if (best is null || _rpoIndex[candidate] < _rpoIndex[best])
            {
                best = candidate;
            }
        }

        // Neither arm rejoins inside the body: both run back to the header, the only block
        // they share upstream of the branch. It sits before the branch in reverse post order,
        // so the search above cannot return it, and returning nothing leaves each arm to walk
        // the rest of the body, duplicating it, and doubling again at every branch nested in
        // that tail. The header is the back edge the region walk closes with a `continue`.
        return best is null
            && currentLoopHeader is not null
            && loopBody is not null
            && ReachesLoopHeader(truthy, loopBody, currentLoopHeader)
            && ReachesLoopHeader(falsy, loopBody, currentLoopHeader)
            ? currentLoopHeader
            : best;
    }

    // Whether a walk from `start` reaches the header without leaving the loop body.
    private bool ReachesLoopHeader(BasicBlock start, IReadOnlySet<BasicBlock> body, BasicBlock header)
    {
        if (_reachesLoopHeader.TryGetValue((start, header), out var reaches))
        {
            return reaches;
        }

        var seen = new HashSet<BasicBlock>();
        var pending = new Stack<BasicBlock>();
        pending.Push(start);

        var found = false;

        while (pending.TryPop(out var block))
        {
            if (block == header)
            {
                found = true;
                break;
            }

            if (!body.Contains(block) || !seen.Add(block))
            {
                continue;
            }

            foreach (var successor in block.Successors)
            {
                pending.Push(successor);
            }
        }

        _reachesLoopHeader[(start, header)] = found;
        return found;
    }

    private HashSet<BasicBlock> ReachableWithin(BasicBlock start, BasicBlock dominator)
    {
        // The branch holding this walk is structured again whenever a region containing it
        // is, so the walk itself runs once per pair.
        if (_reachableWithin.TryGetValue((start, dominator), out var cached))
        {
            return cached;
        }

        var seen = new HashSet<BasicBlock>();
        var queue = new Queue<BasicBlock>();
        queue.Enqueue(start);

        while (queue.TryDequeue(out var block))
        {
            if (!seen.Add(block))
            {
                continue;
            }

            foreach (var successor in block.Successors)
            {
                if (_dominators.Dominates(dominator, successor))
                {
                    queue.Enqueue(successor);
                }
                else
                {
                    seen.Add(successor);
                }
            }
        }

        _reachableWithin[(start, dominator)] = seen;
        return seen;
    }

    private static List<BasicBlock> ComputeReversePostOrder(Closure closure)
    {
        var visited = new HashSet<BasicBlock>();
        var postOrder = new List<BasicBlock>();
        var stack = new Stack<(BasicBlock Block, IEnumerator<BasicBlock> Successors)>();

        var entry = closure.AssociatedBlock;
        stack.Push((entry, entry.Successors.GetEnumerator()));
        visited.Add(entry);

        while (stack.Count > 0)
        {
            var (block, successors) = stack.Peek();

            if (successors.MoveNext())
            {
                if (visited.Add(successors.Current))
                {
                    stack.Push((successors.Current, successors.Current.Successors.GetEnumerator()));
                }
            }
            else
            {
                postOrder.Add(block);
                stack.Pop();
            }
        }

        postOrder.Reverse();
        return postOrder;
    }
}