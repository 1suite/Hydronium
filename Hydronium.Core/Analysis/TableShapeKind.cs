namespace Hydronium.Core.Analysis;

/// <summary>
/// Raw key-set classifications, not VM layout, iteration order or length results.
/// </summary>
public enum TableShapeKind
{
    /// <summary>
    /// No proof of a particular shape, including uncertain field presence.
    /// </summary>
    Unknown,

    /// <summary>
    /// No keys are present.
    /// </summary>
    Empty,

    /// <summary>
    /// The keys are exactly the numbers 1 through N for some positive N.
    /// </summary>
    DenseArray,

    /// <summary>
    /// Only number keys, but with gaps or keys outside the one-based sequence.
    /// </summary>
    SparseArray,

    /// <summary>
    /// A nonempty fixed set of string keys.
    /// </summary>
    FixedRecord,

    /// <summary>
    /// Both number and string keys are present.
    /// </summary>
    Mixed,

    /// <summary>
    /// A write with an unresolved key left the key set open, possibly even empty.
    /// </summary>
    DynamicDictionary
}