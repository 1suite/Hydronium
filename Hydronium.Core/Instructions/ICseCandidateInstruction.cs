namespace Hydronium.Core.Instructions;


/// <summary>
/// An instruction whose result can be shared with an identical one via common subexpression elimination.
/// </summary>
public interface ICseCandidateInstruction
{
    /// <summary>
    /// A key identifying the operation and operands, so equal keys mean equal results.
    /// </summary>
    CseKey GetCseKey();
}

/// <summary>
/// An equality key made of the parts of a candidate instruction: same parts, same result.
/// </summary>
public readonly struct CseKey(params object[] parts) : IEquatable<CseKey>
{
    private readonly object[] _parts = parts;

    /// <summary>
    /// Whether this key equals <paramref name="other"/>.
    /// </summary>
    /// <param name="other">The key to compare against.</param>
    /// <returns>Whether the two keys are equal.</returns>
    public bool Equals(CseKey other)
    {
        return _parts.Length == other._parts.Length && _parts.SequenceEqual(other._parts);
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj)
    {
        return obj is CseKey other && Equals(other);
    }

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();

        foreach (var part in _parts)
        {
            hash.Add(part);
        }

        return hash.ToHashCode();
    }

    /// <summary>
    /// Two keys are equal when their parts are equal.
    /// </summary>
    public static bool operator ==(CseKey left, CseKey right)
    {
        return left.Equals(right);
    }

    /// <summary>
    /// Two keys differ when their parts differ.
    /// </summary>
    public static bool operator !=(CseKey left, CseKey right)
    {
        return !(left == right);
    }
}