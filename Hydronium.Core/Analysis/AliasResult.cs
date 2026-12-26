namespace Hydronium.Core.Analysis;

/// <summary>
/// Relationship between two values or two raw memory locations.
/// </summary>
public enum AliasResult
{
    /// <summary>
    /// Identity is uncertain, or the regions can overlap without being identical.
    /// </summary>
    MayAlias,

    /// <summary>
    /// The values are distinct or the regions are disjoint.
    /// </summary>
    NoAlias,

    /// <summary>
    /// The values are identical or the regions coincide exactly.
    /// </summary>
    MustAlias
}