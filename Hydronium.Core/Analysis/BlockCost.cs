namespace Hydronium.Core.Analysis;

// One block's contribution to a closure's cost: `Value` is `Frequency` times `Cost`.
/// <summary>
/// The estimated execution cost of one block.
/// </summary>
/// <param name="Version">Cost formula version.</param>
/// <param name="Grade">Graded cost of <see cref="Value"/>.</param>
/// <param name="Frequency">Expected runs per closure entry.</param>
/// <param name="Cost">Plain instruction cost.</param>
/// <param name="NestingDepth">Loops enclosing the block.</param>
/// <param name="AlwaysExecuted">Whether every entry-to-exit path runs the block.</param>
public sealed record BlockCost(
    int Version,
    CostGrade Grade,
    double Frequency,
    double Cost,
    int NestingDepth,
    bool AlwaysExecuted)
{
    /// <summary>
    /// The block's weighted cost: <see cref="Frequency"/> times <see cref="Cost"/>.
    /// </summary>
    public double Value => Frequency * Cost;
}