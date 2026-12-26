namespace Hydronium.Core.Analysis;

/// <summary>
/// A raw storage region, not its contents or the effects of accessing it through Luau
/// metamethods. Use <see cref="AliasAnalysis.Compare(MemoryLocation, MemoryLocation)"/>
/// instead of structural equality to test overlap.
/// </summary>
public abstract record MemoryLocation
{
    private MemoryLocation()
    {
    }

    private sealed record Unspecified : MemoryLocation;

    internal sealed record Field(Variable Owner, Variable Key) : MemoryLocation;

    internal sealed record Bytes(Variable Owner, long Start, long End) : MemoryLocation;

    internal sealed record Slot(Cell Cell) : MemoryLocation;

    internal sealed record Binding(string Name) : MemoryLocation;

    /// <summary>
    /// A region that could overlap any location.
    /// </summary>
    public static MemoryLocation Unknown { get; } = new Unspecified();

    /// <summary>
    /// A single raw field, before any __index or __newindex dispatch.
    /// </summary>
    public static MemoryLocation Table(Variable table, Variable key)
    {
        return new Field(table, key);
    }

    /// <summary>
    /// A nonempty half-open byte range. Negative offsets, nonpositive lengths and
    /// unrepresentable exclusive ends give <see cref="Unknown"/> rather than wrapping.
    /// </summary>
    public static MemoryLocation Buffer(Variable buffer, long offset, int length)
    {
        return offset < 0 || length <= 0 || offset > long.MaxValue - length
            ? Unknown
            : new Bytes(buffer, offset, offset + length);
    }

    /// <summary>
    /// The captured slot itself, not the object currently stored in it.
    /// </summary>
    public static MemoryLocation Captured(Cell cell)
    {
        return new Slot(cell);
    }

    /// <summary>
    /// A binding by name in the current global environment.
    /// </summary>
    public static MemoryLocation Global(string name)
    {
        return new Binding(name);
    }
}