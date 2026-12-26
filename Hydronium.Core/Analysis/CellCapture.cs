using Hydronium.Core.Instructions;

namespace Hydronium.Core.Analysis;

/// <summary>
/// Live uses of a logical upvalue across the program. The stores describe possible
/// contents, not a reaching definition or a snapshot taken at closure creation.
/// </summary>
public sealed class CellCapture
{
    internal CellCapture(
        Cell cell,
        List<LoadCellInstruction> reads,
        List<SetCellInstruction> writes,
        List<Closure> closures,
        bool mayEscape,
        bool perIteration,
        bool repeatedActivation)
    {
        Cell = cell;
        Reads = reads.AsReadOnly();
        Writes = writes.AsReadOnly();
        CapturingClosures = closures.AsReadOnly();
        MayEscape = mayEscape;
        MayBePerIteration = perIteration;
        MayHaveMultipleInstances = perIteration || repeatedActivation;
        MayBeReassigned = writes.Count > 1
            || writes.Count == 1
                && (perIteration || !ReferenceEquals(writes[0].Parent.AssociatedClosure, cell.DeclaringClosure));
    }

    /// <summary>
    /// The logical slot, not a particular runtime box.
    /// </summary>
    public Cell Cell { get; }

    /// <summary>
    /// Direct reads, including those in the declaring closure.
    /// </summary>
    public IReadOnlyList<LoadCellInstruction> Reads { get; }

    /// <summary>
    /// All writes, including initialization and writes by nested closures.
    /// </summary>
    public IReadOnlyList<SetCellInstruction> Writes { get; }

    /// <summary>
    /// Closures that directly access or transitively carry the slot, excluding its owner.
    /// </summary>
    public IReadOnlyList<Closure> CapturingClosures { get; }

    /// <summary>
    /// Whether a capturing closure may escape its creator. This is not escape of the stored value.
    /// </summary>
    public bool MayEscape { get; }

    /// <summary>
    /// Multiple or potentially repeated writes. A single initialization in a loop can also
    /// set this flag; a false result says nothing about mutation of the stored object.
    /// </summary>
    public bool MayBeReassigned { get; }

    /// <summary>
    /// Whether successive loop iterations may capture distinct boxes in one invocation.
    /// </summary>
    public bool MayBePerIteration { get; }

    /// <summary>
    /// Whether instances may differ across iterations or invocations within one program run.
    /// </summary>
    public bool MayHaveMultipleInstances { get; }
}