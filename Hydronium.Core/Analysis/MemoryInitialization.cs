namespace Hydronium.Core.Analysis;

/// <summary>
/// State of a raw table field immediately before a read, not the result of __index.
/// </summary>
public enum MemoryInitialization
{
    /// <summary>
    /// No proof, including mixed or externally clobbered paths.
    /// </summary>
    Unknown,

    /// <summary>
    /// Absent on all paths (including deletion by a nil store).
    /// </summary>
    Absent,

    /// <summary>
    /// Contains a non-nil value on all paths.
    /// </summary>
    Present
}