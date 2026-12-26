using System.Text;

namespace Hydronium.Core.Exceptions;

/// <summary>
/// SSA invariants were violated; carries the stage and the list of errors.
/// </summary>
public sealed class SsaVerificationException(string stage, IReadOnlyList<string> errors)
    : Exception(Format(stage, errors))
{
    /// <summary>
    /// The pipeline stage at which verification failed.
    /// </summary>
    public string Stage { get; } = stage;

    /// <summary>
    /// The individual SSA errors found.
    /// </summary>
    public IReadOnlyList<string> Errors { get; } = errors;

    private static string Format(string stage, IReadOnlyList<string> errors)
    {
        var sb = new StringBuilder();
        sb
            .Append("SSA verification failed ")
            .Append(stage)
            .Append(" (")
            .Append(errors.Count)
            .AppendLine(" error(s)):");

        foreach (var error in errors.Take(25))
        {
            sb.Append("  - ").AppendLine(error);
        }

        if (errors.Count > 25)
        {
            sb.Append("  ... and ").Append(errors.Count - 25).AppendLine(" more");
        }

        return sb.ToString();
    }
}