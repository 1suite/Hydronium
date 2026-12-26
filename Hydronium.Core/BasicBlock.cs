using Hydronium.Core.Instructions;

using Loretta.CodeAnalysis.Lua;

namespace Hydronium.Core;

/// <summary>
/// One basic block of a closure: a straight-line instruction list ending in a terminator.
/// </summary>
public sealed class BasicBlock : IMappedToNode
{
    /// <summary>
    /// The closure this block belongs to.
    /// </summary>
    public Closure AssociatedClosure { get; }

    /// <summary>
    /// The fluent emitter that appends instructions to this block.
    /// </summary>
    public InstructionEmitter InstructionEmitter { get; }

    /// <summary>
    /// The variable scope of this block.
    /// </summary>
    public VariableEmitter VariableEmitter { get; }

    /// <summary>
    /// The blocks with an edge into this one.
    /// </summary>
    public HashSet<BasicBlock> Predecessors { get; }

    /// <summary>
    /// The blocks this block has an edge to.
    /// </summary>
    public HashSet<BasicBlock> Successors { get; }

    /// <summary>
    /// The block's terminator instruction, or null while the block is unterminated.
    /// </summary>
    public ITerminatorInstruction? Terminator;

    /// <inheritdoc/>
    public LuaSyntaxNode? Node { get; }

    // Annotations a consumer attaches to a block it injected. The emitters print them as comments
    // ahead of the block, so injected code stays identifiable in the source they produce.
    /// <summary>
    /// Source comments attached to this block, carried through to the emitter.
    /// </summary>
    public List<string> Comments { get; } = [];

    // Backing field is required for the lazy-compaction getter below; it is
    // not a trivial auto-property.
#pragma warning disable IDE0032 // Use auto property
    private readonly List<Instruction> _instructions = [];
#pragma warning restore IDE0032
    private bool _needsCompaction;

    // Analyses must not compact the backing list while other readers enumerate it.
    internal IEnumerable<Instruction> LiveInstructions =>
        _instructions.Where(static instruction => !instruction.IsDead);

    // Removals tombstone (Instruction.IsDead) instead of splicing; the next read
    // compacts them in one O(n) pass, keeping the contiguous List layout.
    /// <summary>
    /// The block's instructions, dead ones compacted away on read. The terminator is the last entry.
    /// </summary>
    public List<Instruction> Instructions
    {
        get
        {
            if (_needsCompaction)
            {
                _instructions.RemoveAll(static instruction => instruction.IsDead);
                _needsCompaction = false;
            }

            return _instructions;
        }
    }

    /// <summary>
    /// Creates a block owned by <paramref name="associatedClosure"/>, optionally sharing a variable scope.
    /// </summary>
    /// <param name="associatedClosure">The closure owning the block.</param>
    /// <param name="scope">An optional variable scope shared with another block.</param>
    /// <param name="register">Whether the block joins the closure's block set; analyses build scratch blocks that must not mutate the IR they read.</param>
    public BasicBlock(Closure associatedClosure, VariableEmitter? scope, bool register = true)
    {
        AssociatedClosure = associatedClosure;

        InstructionEmitter = new InstructionEmitter(this);
        VariableEmitter = scope ?? new VariableEmitter(associatedClosure);

        Predecessors = [];
        Successors = [];

        // The block is created while the construct it belongs to is being lowered.
        Node = associatedClosure.NodeCursor?.Node;

        if (register)
        {
            associatedClosure.RegisterBlock(this);
        }
    }

    // Forces any pending tombstoned instructions to be dropped now.
    // Reading Instructions already compacts lazily; this is exposed for
    // callers that want an explicit, predictable compaction point.
    /// <summary>
    /// Drops pending dead instructions immediately instead of on the next read.
    /// </summary>
    public void CompactInstructions()
    {
        _ = Instructions;
    }

    /// <summary>
    /// Creates a captured-local cell owned by this block's closure.
    /// </summary>
    /// <param name="name">The cell's source-level name.</param>
    /// <returns>The new cell.</returns>
    public Cell CreateCell(string name)
    {
        return VariableEmitter.CreateCell(name, AssociatedClosure);
    }

    /// <summary>
    /// Creates a variable with the given source name in this block's scope.
    /// </summary>
    /// <param name="name">The variable's source-level name.</param>
    /// <returns>The new variable.</returns>
    public Variable CreateVariable(string name)
    {
        return VariableEmitter.Create(name);
    }

    /// <summary>
    /// Tombstones <paramref name="instruction"/> and cleans up its data-flow bookkeeping.
    /// </summary>
    /// <param name="instruction">The instruction to tombstone.</param>
    public void RemoveInstruction(Instruction instruction)
    {
        if (instruction.Parent != this)
        {
            throw new ArgumentException("The instruction isn't present in this block.");
        }

        if (instruction.IsDead)
        {
            throw new ArgumentException("The instruction has already been removed.");
        }

        // Tombstone now; the instruction is physically dropped on the next
        // read of Instructions. Data-flow bookkeeping is still updated eagerly
        // so the IR graph stays consistent in the meantime.
        instruction.IsDead = true;
        _needsCompaction = true;

        instruction.RemoveAllReadLocations();

        // Clear write location if this is an assignment instruction
        // This prevents stale references to removed instructions
        if (instruction is IAssignationInstruction assignation
            && assignation.Destination.GetWriteLocation() == instruction)
        {
            assignation.Destination.ClearWriteLocation();
        }
    }

    /// <summary>
    /// Replaces <paramref name="oldInstruction"/> with a run of instructions at the same position.
    /// </summary>
    /// <param name="oldInstruction">The instruction to replace.</param>
    /// <param name="newInstructions">The replacement run, inserted at the same position.</param>
    public void PatchInstructionWithRange(Instruction oldInstruction, Instruction[] newInstructions)
    {
        if (oldInstruction.Parent != this)
        {
            throw new ArgumentException("The instruction to replace isn't present in this block.");
        }

        var index = Instructions.IndexOf(oldInstruction);

        if (index == -1)
        {
            throw new ArgumentException("Failed to find the instruction to replace for an unknown reason.");
        }

        if (newInstructions.Contains(null))
        {
            throw new ArgumentException("The new instruction list contains a null value.");
        }

        oldInstruction.RemoveAllReadLocations();
        Instructions.RemoveAt(index);
        Instructions.InsertRange(index, newInstructions);
    }

    /// <summary>
    /// Replaces <paramref name="oldInstruction"/> with <paramref name="newInstruction"/> in place.
    /// </summary>
    /// <param name="oldInstruction">The instruction to replace.</param>
    /// <param name="newInstruction">Its replacement.</param>
    public void PatchInstruction(Instruction oldInstruction, Instruction newInstruction)
    {
        if (oldInstruction.Parent != this)
        {
            throw new ArgumentException("The instruction to replace isn't present in this block.");
        }

        var index = Instructions.IndexOf(oldInstruction);

        if (index == -1)
        {
            throw new ArgumentException("Failed to find the instruction to replace for an unknown reason.");
        }

        oldInstruction.RemoveAllReadLocations();
        Instructions[index] = newInstruction;
    }

    /// <summary>
    /// Removes <paramref name="instruction"/> if it only produces an unread value; side-effecting instructions stay.
    /// </summary>
    /// <param name="instruction">The instruction to remove if its result is unread and it has no side effects.</param>
    public void RemoveInstructionIfUnused(Instruction instruction)
    {
        if (instruction.Parent != this)
        {
            throw new ArgumentException("The instruction isn't present in this block.");
        }

        // We're not gonna remove instructions with side effects
        if (instruction is not IAssignationInstruction assignationInstruction)
        {
            return;
        }

        if (assignationInstruction.Destination.GetReadLocations().Count > 0)
        {
            return;
        }

        RemoveInstruction(instruction);
    }

    /// <summary>
    /// Sets the block's terminator. Throws if already terminated.
    /// </summary>
    /// <param name="terminator">The terminator to set.</param>
    public void Terminate(ITerminatorInstruction terminator)
    {
        if (Terminator is not null)
        {
            throw new InvalidOperationException("This block is already terminated.");
        }

        Terminator = terminator;
    }

    /// <summary>
    /// Unsets the block's terminator.
    /// </summary>
    public void ClearTerminator()
    {
        Terminator = null;
    }

    /// <summary>
    /// Cuts all predecessor and successor edges of this block. Throws if unterminated.
    /// </summary>
    public void Disconnect()
    {
        if (Terminator is null)
        {
            throw new InvalidOperationException("The block isn't terminated yet.");
        }

        foreach (var predecessor in Predecessors.ToList())
        {
            predecessor.RemoveSuccessor(this);
        }

        foreach (var successor in Successors.ToList())
        {
            RemoveSuccessor(successor);
        }

        Predecessors.Clear();
        Successors.Clear();
    }

    // Tears the block down and unregisters it from its closure. The entry block
    // of a closure can never be pruned.
    /// <summary>
    /// Tears the block down and unregisters it from its closure. The entry block cannot be pruned.
    /// </summary>
    public void Prune()
    {
        if (this == AssociatedClosure.AssociatedBlock)
        {
            throw new InvalidOperationException("Cannot prune the entry block of a closure.");
        }

        foreach (var predecessor in Predecessors.ToList())
        {
            predecessor.RemoveSuccessor(this);
        }

        foreach (var successor in Successors.ToList())
        {
            RemoveSuccessor(successor);
        }

        foreach (var instruction in Instructions.ToList())
        {
            instruction.RemoveAllReadLocations();
        }

        Instructions.Clear();

        if (Terminator is not null)
        {
            ClearTerminator();
        }

        AssociatedClosure.UnregisterBlock(this);
    }

    /// <summary>
    /// Adds an outgoing edge to <paramref name="successor"/>, keeping predecessor sets symmetric.
    /// </summary>
    /// <param name="successor">The block to link to.</param>
    public void AddSuccessor(BasicBlock successor)
    {
        if (Successors.Add(successor))
        {
            successor.Predecessors.Add(this);
        }
    }

    /// <summary>
    /// Adds an incoming edge from <paramref name="predecessor"/>, keeping successor sets symmetric.
    /// </summary>
    /// <param name="predecessor">The block linking to this one.</param>
    public void AddPredecessor(BasicBlock predecessor)
    {
        if (Predecessors.Add(predecessor))
        {
            predecessor.Successors.Add(this);
        }
    }

    /// <summary>
    /// Removes the outgoing edge to <paramref name="successor"/> and its phi candidates on that edge.
    /// </summary>
    /// <param name="successor">The successor edge to cut.</param>
    public void RemoveSuccessor(BasicBlock successor)
    {
        if (Successors.Remove(successor))
        {
            successor.Predecessors.Remove(this);
            successor.RemovePhiCandidatesFrom(this);
        }
    }

    /// <summary>
    /// Removes the incoming edge from <paramref name="predecessor"/> and this block's phi candidates for it.
    /// </summary>
    /// <param name="predecessor">The predecessor edge to cut.</param>
    public void RemovePredecessor(BasicBlock predecessor)
    {
        if (Predecessors.Remove(predecessor))
        {
            predecessor.Successors.Remove(this);
            RemovePhiCandidatesFrom(predecessor);
        }
    }

    /// <summary>
    /// Every instruction reachable from this block through successor edges.
    /// </summary>
    /// <returns>Every instruction reachable through successor edges.</returns>
    public IEnumerable<Instruction> GetAllInstructions()
    {
        var visited = new HashSet<BasicBlock>();
        var queue = new Queue<BasicBlock>();
        queue.Enqueue(this);

        while (queue.Count > 0)
        {
            var block = queue.Dequeue();

            if (!visited.Add(block))
            {
                continue;
            }

            foreach (var instruction in block.Instructions)
            {
                yield return instruction;
            }

            foreach (var successor in block.Successors)
            {
                queue.Enqueue(successor);
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="target"/> is reachable from this block.
    /// </summary>
    /// <param name="target">The block to look for.</param>
    /// <returns>Whether <paramref name="target"/> is reachable from this block.</returns>
    public bool CanReach(BasicBlock target)
    {
        var visited = new HashSet<BasicBlock>();
        var queue = new Queue<BasicBlock>();
        queue.Enqueue(this);

        while (queue.Count > 0)
        {
            var block = queue.Dequeue();

            if (!visited.Add(block))
            {
                continue;
            }

            if (block == target)
            {
                return true;
            }

            foreach (var successor in block.Successors)
            {
                queue.Enqueue(successor);
            }
        }

        return false;
    }

    /// <summary>
    /// Moves all of this block's instructions and terminator into <paramref name="destination"/>, keeping phis grouped at its top.
    /// </summary>
    /// <param name="destination">The block to move this block's instructions into.</param>
    public void SpliceInstructions(BasicBlock destination)
    {
        // Phis have to stay grouped at the top of the block, so they are spliced
        // after the destination's own phis instead of being appended.
        var destinationInstructions = destination.Instructions;
        var insertionIndex = 0;

        while (insertionIndex < destinationInstructions.Count
            && destinationInstructions[insertionIndex] is PhiInstruction)
        {
            insertionIndex++;
        }

        foreach (var instruction in Instructions.ToList())
        {
            instruction.Parent = destination;

            if (instruction is PhiInstruction)
            {
                destinationInstructions.Insert(insertionIndex, instruction);
                insertionIndex++;
                continue;
            }

            destinationInstructions.Add(instruction);
        }

        Instructions.Clear();

        if (Terminator is not null)
        {
            ((Instruction)Terminator).Parent = destination;
            destination.Terminate(Terminator);
            ClearTerminator();
        }
    }

    /// <summary>
    /// Rekeys this block's phi candidates from edge <paramref name="destination"/> to each of <paramref name="replacementBlocks"/>.
    /// </summary>
    /// <param name="destination">The predecessor edge being rekeyed.</param>
    /// <param name="replacementBlocks">The blocks that edge now comes from.</param>
    public void RetargetPhiCandidates(BasicBlock destination, IReadOnlyList<BasicBlock> replacementBlocks)
    {
        foreach (var instruction in Instructions)
        {
            if (instruction is not PhiInstruction phiInstruction)
            {
                continue;
            }

            var staleCandidates = phiInstruction.Candidates
                .Where(candidate => candidate.Predecessor == destination)
                .ToList();

            if (staleCandidates.Count == 0)
            {
                continue;
            }

            foreach (var stale in staleCandidates)
            {
                phiInstruction.RemoveCandidate(stale);

                foreach (var replacement in replacementBlocks)
                {
                    if (phiInstruction.Candidates.Any(c => c.Predecessor == replacement))
                    {
                        continue; // candidate for that edge already exists
                    }

                    phiInstruction.AddCandidate(stale.Value, replacement);
                    stale.Value.AddReadLocation(phiInstruction);
                }
            }
        }
    }

    /// <summary>
    /// Drops every phi candidate in this block that came from <paramref name="predecessor"/>.
    /// </summary>
    /// <param name="predecessor">The predecessor whose phi candidates are dropped.</param>
    public void RemovePhiCandidatesFrom(BasicBlock predecessor)
    {
        foreach (var phi in Instructions.OfType<PhiInstruction>().ToList())
        {
            phi.RemoveCandidatesFrom(predecessor);
        }
    }

    /// <summary>
    /// Drops phi candidates whose predecessor is no longer a predecessor of this block.
    /// </summary>
    public void PruneStalePhiCandidates()
    {
        foreach (var phi in Instructions.OfType<PhiInstruction>().ToList())
        {
            foreach (var stale in phi.Candidates.Where(c => !Predecessors.Contains(c.Predecessor)).ToList())
            {
                phi.RemoveCandidate(stale);
            }
        }
    }

    /// <summary>
    /// Retargets the block references inside <paramref name="instruction"/> from <paramref name="old"/> to <paramref name="destination"/>.
    /// </summary>
    /// <param name="instruction">The instruction whose block references are rewritten.</param>
    /// <param name="old">The block reference to replace.</param>
    /// <param name="destination">Its replacement.</param>
    public void RedirectInstruction(Instruction instruction, BasicBlock old, BasicBlock destination)
    {
        switch (instruction)
        {
            case JumpIfInstruction jumpIf:
                if (jumpIf.TruthyTarget == old)
                {
                    jumpIf.TruthyTarget = destination;
                    RemoveSuccessor(old);
                    AddSuccessor(destination);
                }

                if (jumpIf.FalsyTarget == old)
                {
                    jumpIf.FalsyTarget = destination;
                    RemoveSuccessor(old);
                    AddSuccessor(destination);
                }

                break;

            case JumpInstruction jump:
                if (jump.Target == old)
                {
                    jump.Target = destination;
                    RemoveSuccessor(old);
                    AddSuccessor(destination);
                }

                break;

            case GenericForLoopInstruction genericFor:
                if (genericFor.Body == old)
                {
                    genericFor.Body = destination;
                    RemoveSuccessor(old);
                    AddSuccessor(destination);
                }

                if (genericFor.Exit == old)
                {
                    genericFor.Exit = destination;
                    RemoveSuccessor(old);
                    AddSuccessor(destination);
                }

                break;

            case NumericForLoopInstruction numericFor:
                if (numericFor.Body == old)
                {
                    numericFor.Body = destination;
                    RemoveSuccessor(old);
                    AddSuccessor(destination);
                }

                if (numericFor.Exit == old)
                {
                    numericFor.Exit = destination;
                    RemoveSuccessor(old);
                    AddSuccessor(destination);
                }

                break;
        }
    }

    /// <summary>
    /// Adds the successor edges implied by <paramref name="terminator"/>'s targets.
    /// </summary>
    /// <param name="terminator">The terminator whose targets are linked as successors.</param>
    public void AddSuccessorsFromTerminator(ITerminatorInstruction terminator)
    {
        switch (terminator)
        {
            case JumpInstruction jump:
                AddSuccessor(jump.Target);
                break;

            case JumpIfInstruction jumpIf:
                AddSuccessor(jumpIf.TruthyTarget);
                AddSuccessor(jumpIf.FalsyTarget);
                break;

            case GenericForLoopInstruction genericFor:
                AddSuccessor(genericFor.Body);
                AddSuccessor(genericFor.Exit);
                break;

            case NumericForLoopInstruction numericFor:
                AddSuccessor(numericFor.Body);
                AddSuccessor(numericFor.Exit);
                break;

            case ReturnInstruction:
                break;
        }
    }
}