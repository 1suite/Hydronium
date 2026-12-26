namespace Hydronium.Core.Analysis;

// Ordered from cheapest to most expensive. The bands are absolute, so a grade
// means the same thing in every program and consumers can compare grades across
// closures without knowing the scale they were computed on.
/// <summary>
/// Graded execution cost, from cheapest to most expensive.
/// </summary>
public enum CostGrade
{
    /// <summary>
    /// Rarely executed: entry-level code outside any loop.
    /// </summary>
    Cold,

    /// <summary>
    /// Executed a handful of times, such as a loop body of a small loop.
    /// </summary>
    Cool,

    /// <summary>
    /// Executed often enough that its size matters, such as a body nested one level deep.
    /// </summary>
    Warm,

    /// <summary>
    /// Executed many times, such as a body nested in two loops.
    /// </summary>
    Hot,

    /// <summary>
    /// Executed very many times, such as a body nested in three or more loops.
    /// </summary>
    Critical
}