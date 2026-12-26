namespace Hydronium.Core.Analysis;

/// <summary>
/// Snapshot of one invocation. Return facts describe normal completion only and do not
/// imply termination. Argument and result indices are zero-based. Unknown is not a proof
/// of non-aliasing, purity, or non-escape.
/// </summary>
public sealed class FunctionSummary
{
    private readonly Slot[] _slots;
    private readonly HashSet<int> _escaping;
    private readonly bool _mutates;

    internal FunctionSummary(
        Effects effects,
        bool variadic,
        int minimum,
        int? maximum,
        Slot[] slots,
        HashSet<int> escaping,
        bool mutates,
        int argumentCount)
    {
        Effects = effects;
        AcceptsVariadic = variadic;
        MinimumReturnCount = minimum;
        MaximumReturnCount = maximum;
        _slots = slots;
        _escaping = escaping;
        _mutates = mutates;
        ArgumentCount = argumentCount;
        ReturnTypes = Array.AsReadOnly(Array.ConvertAll(slots, static slot => slot.Types));
    }

    /// <summary>
    /// Number of named parameters, including an implicit self.
    /// </summary>
    public int ArgumentCount { get; }

    /// <summary>
    /// Whether the function declares a variadic parameter.
    /// </summary>
    public bool AcceptsVariadic { get; }

    /// <summary>
    /// Lower bound on the number of actual results, including explicit nils.
    /// </summary>
    public int MinimumReturnCount { get; }

    /// <summary>
    /// Upper bound on actual results, or null for an open or unknown tail.
    /// </summary>
    public int? MaximumReturnCount { get; }

    /// <summary>
    /// Whether an open result tail is possible, independent of input variadicity.
    /// </summary>
    public bool ReturnsVariadic => MaximumReturnCount is null;

    /// <summary>
    /// Tracked result prefix, including nil padding on shorter paths.
    /// </summary>
    public IReadOnlyList<RuntimeTypes> ReturnTypes { get; }

    /// <summary>
    /// Possible types in assignment context: absent slots are nil, open tails unknown.
    /// </summary>
    public RuntimeTypes GetReturnType(int index)
    {
        return GetSlot(index).Types;
    }

    /// <summary>
    /// The parameter always returned at this position, or null if not proven.
    /// </summary>
    public int? GetReturnedArgument(int index)
    {
        return GetSlot(index).Argument;
    }

    /// <summary>
    /// Whether every normal return supplies an object allocated during this invocation.
    /// The object may also be published elsewhere or appear in several result positions.
    /// </summary>
    public bool ReturnsFresh(int index)
    {
        return GetSlot(index).Fresh;
    }

    /// <summary>
    /// Whether this parameter can flow out, including through a return, capture or call.
    /// This describes flow from the parameter, not publication via another alias on entry.
    /// Untracked argument positions are conservative.
    /// </summary>
    public bool MayEscapeArgument(int index)
    {
        return (uint)index >= (uint)ArgumentCount || _escaping.Contains(index);
    }

    /// <summary>
    /// Whether an object passed at this position may be modified. Other arguments and
    /// external references may alias it, so any possible object write counts.
    /// </summary>
    public bool MayMutateArgument(int index)
    {
        return (uint)index >= (uint)ArgumentCount || _mutates;
    }

    /// <summary>
    /// Transitive possible effects, including dispatch and implicit user code.
    /// </summary>
    public Effects Effects { get; }

    /// <summary>
    /// Whether a call can suspend.
    /// </summary>
    public bool MayYield => (Effects & Effects.Yield) != 0;

    /// <summary>
    /// Whether a call can raise a Luau error.
    /// </summary>
    public bool MayThrow => (Effects & Effects.Throw) != 0;

    /// <summary>
    /// Whether explicit calls to user closures or implicit dispatch are possible.
    /// </summary>
    public bool MayInvokeUserCode => (Effects & Effects.InvokeUserCode) != 0;

    private Slot GetSlot(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        return index < _slots.Length ? _slots[index] : ReturnsVariadic ? Slot.Unknown : Slot.Nil;
    }

    // The default slot is bottom, distinct from both a missing result and an unknown one.
    internal readonly record struct Slot(RuntimeTypes Types, int? Argument = null, bool Fresh = false)
    {
        internal static readonly Slot Unknown = new(RuntimeTypes.Unknown);
        internal static readonly Slot Nil = new(RuntimeTypes.Nil);

        internal Slot Join(Slot other)
        {
            return Types == RuntimeTypes.None
                ? other
                : other.Types == RuntimeTypes.None
                    ? this
                    : new(
                        Types | other.Types,
                        Argument == other.Argument ? Argument : null,
                        Fresh && other.Fresh);
        }
    }
}