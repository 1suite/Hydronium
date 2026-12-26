using System.Collections.ObjectModel;

namespace Hydronium.Core.Instructions;

/// <summary>
/// One incoming value of a phi, tied to a predecessor block.
/// </summary>
public sealed class PhiCandidate(Variable value, BasicBlock predecessor)
{
    /// <summary>
    /// The value coming from the predecessor.
    /// </summary>
    public Variable Value { get; set; } = value;

    /// <summary>
    /// The predecessor block this value comes from.
    /// </summary>
    public BasicBlock Predecessor { get; set; } = predecessor;
}

// TODO: Add a AddCandidate method that adds a candidate and also adds this instruction to the read locations of the variable.
/// <summary>
/// Merges values from different predecessors into one destination (SSA phi).
/// </summary>
public sealed class PhiInstruction(
    List<PhiCandidate> candidates,
    Variable destination,
    BasicBlock block) : Instruction(block), IAssignationInstruction
{
    // Snapshot to keep this instruction immutable against caller-side list mutations.
    /// <summary>
    /// The incoming (predecessor, value) candidates.
    /// </summary>
    public List<PhiCandidate> Candidates = [.. candidates];

    /// <summary>
    /// The variable receiving the merged value.
    /// </summary>
    public Variable Destination { get; set; } = destination;

    /// <inheritdoc/>
    public override int Cost => 3;

    /// <inheritdoc/>
    protected override PhiInstruction CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        var clonedCandidates = Candidates
            .Select(c => new PhiCandidate(MapVariable(variables, c.Value), MapBlock(blocks, c.Predecessor)))
            .ToList();

        return new PhiInstruction(clonedCandidates, MapVariable(variables, Destination), parent);
    }

    /// <inheritdoc/>
    public override void PatchOperands(Variable old, Variable @new)
    {
        foreach (var candidate in Candidates)
        {
            if (candidate.Value == old)
            {
                candidate.Value = @new;
                @new.AddReadLocation(this);
                old.RemoveReadLocation(this);
            }
        }
    }

    /// <inheritdoc/>
    public override void RemoveAllReadLocations()
    {
        foreach (var candidate in Candidates)
        {
            candidate.Value.RemoveReadLocation(this);
        }
    }

    /// <summary>
    /// Adds an incoming <paramref name="value"/> from <paramref name="predecessor"/>.
    /// </summary>
    /// <param name="value">The incoming value.</param>
    /// <param name="predecessor">The predecessor block it comes from.</param>
    public void AddCandidate(Variable value, BasicBlock predecessor)
    {
        if (Candidates.Any(c => c.Predecessor == predecessor))
        {
            throw new InvalidOperationException($"Phi already has a candidate for {predecessor}.");
        }

        Candidates.Add(new PhiCandidate(value, predecessor));
        value.AddReadLocation(this);
    }

    /// <summary>
    /// Removes <paramref name="candidate"/> from this phi.
    /// </summary>
    /// <param name="candidate">The candidate to remove.</param>
    public void RemoveCandidate(PhiCandidate candidate)
    {
        if (!Candidates.Remove(candidate))
        {
            return;
        }

        // Read locations are a set: only unregister if no other candidate
        // still reads the same value.
        if (Candidates.All(c => c.Value != candidate.Value))
        {
            candidate.Value.RemoveReadLocation(this);
        }
    }

    /// <summary>
    /// Removes all candidates coming from <paramref name="predecessor"/>.
    /// </summary>
    /// <param name="predecessor">The predecessor whose candidates are removed.</param>
    public void RemoveCandidatesFrom(BasicBlock predecessor)
    {
        foreach (var candidate in Candidates.Where(c => c.Predecessor == predecessor).ToList())
        {
            RemoveCandidate(candidate);
        }
    }

    /// <summary>
    /// Rekeys every candidate from <paramref name="oldPredecessor"/> to <paramref name="newPredecessor"/>.
    /// </summary>
    /// <param name="oldPredecessor">The predecessor to replace.</param>
    /// <param name="newPredecessor">Its replacement.</param>
    public void RetargetPredecessor(BasicBlock oldPredecessor, BasicBlock newPredecessor)
    {
        foreach (var candidate in Candidates)
        {
            if (candidate.Predecessor == oldPredecessor)
            {
                candidate.Predecessor = newPredecessor;
            }
        }
    }
}