using System.Collections.Immutable;

namespace Hydronium.Core.Analysis;

/// <summary>
/// Immutable facts about raw fields. The maps include nil stores; they are not lists of
/// present fields. Their sorted order has no relation to Luau iteration order.
/// </summary>
public sealed class TableShape
{
    private readonly ImmutableSortedDictionary<double, TableField> _numbers;
    private readonly ImmutableSortedDictionary<string, TableField> _strings;

    private TableShape(
        bool? hasMetatable,
        bool dynamicKeys = false,
        ImmutableSortedDictionary<double, TableField>? numbers = null,
        ImmutableSortedDictionary<string, TableField>? strings = null)
    {
        HasMetatable = hasMetatable;
        HasDynamicKeys = dynamicKeys;
        _numbers = numbers ?? ImmutableSortedDictionary<double, TableField>.Empty;
        _strings = strings ?? ImmutableSortedDictionary.Create<string, TableField>(StringComparer.Ordinal);
    }

    internal static TableShape Empty { get; } = new(false);
    internal static TableShape Unknown { get; } = new(null);
    internal static TableShape WithMetatable { get; } = new(true);
    private static TableShape Dynamic { get; } = new(false, true);

    /// <summary>
    /// True for a known metatable, false for a proven plain table, null otherwise.
    /// </summary>
    public bool? HasMetatable { get; }

    /// <summary>
    /// Whether an unresolved raw write was observed on this otherwise plain table.
    /// </summary>
    public bool HasDynamicKeys { get; }

    /// <summary>
    /// Known stores by Luau number key, with the two signs of zero identified.
    /// </summary>
    public IReadOnlyDictionary<double, TableField> NumberFields => _numbers;

    /// <summary>
    /// Known stores by ordinal byte string key.
    /// </summary>
    public IReadOnlyDictionary<string, TableField> StringFields => _strings;

    /// <summary>
    /// Raw presence of a number key. A NaN is not a valid store key.
    /// </summary>
    public MemoryInitialization Initialization(double key)
    {
        return double.IsNaN(key)
            ? MemoryInitialization.Unknown
            : _numbers.GetValueOrDefault(key)?.Initialization ?? Missing;
    }

    /// <summary>
    /// Raw presence of a byte string key, without invoking __index.
    /// </summary>
    public MemoryInitialization Initialization(string key)
    {
        return !IsByteString(key)
            ? MemoryInitialization.Unknown
            : _strings.GetValueOrDefault(key)?.Initialization ?? Missing;
    }

    private MemoryInitialization Missing => HasMetatable == false && !HasDynamicKeys
        ? MemoryInitialization.Absent
        : MemoryInitialization.Unknown;

    /// <summary>
    /// Classification of the current non-nil keys, independent of capacity or raw length.
    /// </summary>
    public TableShapeKind Kind
    {
        get
        {
            if (HasMetatable != false)
            {
                return TableShapeKind.Unknown;
            }

            if (HasDynamicKeys)
            {
                return TableShapeKind.DynamicDictionary;
            }

            var record = false;

            foreach (var slot in _strings.Values)
            {
                if (slot.Initialization == MemoryInitialization.Unknown)
                {
                    return TableShapeKind.Unknown;
                }

                record |= slot.Initialization == MemoryInitialization.Present;
            }

            var count = 0;
            var dense = true;

            foreach (var (key, slot) in _numbers)
            {
                if (slot.Initialization == MemoryInitialization.Unknown)
                {
                    return TableShapeKind.Unknown;
                }

                if (slot.Initialization == MemoryInitialization.Present)
                {
                    // Sorted distinct keys must match their one-based ranks, including after deletion.
                    count++;
                    dense &= key == count;
                }
            }

            return (record, count) switch
            {
                (true, 0) => TableShapeKind.FixedRecord,
                (true, _) => TableShapeKind.Mixed,
                (false, 0) => TableShapeKind.Empty,
                _ => dense ? TableShapeKind.DenseArray : TableShapeKind.SparseArray,
            };
        }
    }

    // As in AliasAnalysis, non-byte characters could alias UTF-8 encoded as escaped bytes.
    private static bool IsByteString(string key)
    {
        return key.All(c => c <= byte.MaxValue);
    }

    internal TableShape Store(Instruction? key, TableField field)
    {
        return key switch
        {
            Instructions.LoadNumberInstruction n when !double.IsNaN(n.Value) =>
                new(false, HasDynamicKeys, _numbers.SetItem(n.Value, field), _strings),
            Instructions.LoadStringInstruction s when IsByteString(s.Value) =>
                new(false, HasDynamicKeys, _numbers, _strings.SetItem(s.Value, field)),
            // A dynamic key can overwrite or delete any old field. Never coerce integer tags to doubles.
            _ => Dynamic,
        };
    }
}