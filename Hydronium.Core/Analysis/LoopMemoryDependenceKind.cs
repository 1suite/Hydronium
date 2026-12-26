namespace Hydronium.Core.Analysis;

/// <summary>
/// Possible conflicting accesses, in order from an earlier to a later iteration.
/// </summary>
public enum LoopMemoryDependenceKind
{
    /// <summary>
    /// A write may supply a later read (flow).
    /// </summary>
    WriteRead,

    /// <summary>
    /// A read may observe storage before a later write (anti-dependence).
    /// </summary>
    ReadWrite,

    /// <summary>
    /// Two writes may modify overlapping storage (output).
    /// </summary>
    WriteWrite
}