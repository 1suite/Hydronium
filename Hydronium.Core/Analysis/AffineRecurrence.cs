namespace Hydronium.Core.Analysis;

/// <summary>
/// Exact integer value Start + k * Step on zero-based body iteration k, when evaluated.
/// Bounds cover the body, not the failed exit test. Zero signs are not distinguished.
/// </summary>
public readonly record struct AffineRecurrence(long Start, long Step, long Minimum, long Maximum);