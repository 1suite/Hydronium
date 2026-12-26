namespace Hydronium.Core.Analysis;

/// <summary>
/// Last known raw store to a constant key, including a possible or definite deletion.
/// </summary>
/// <param name="Value">The SSA operand of the store, not a recursive description of the object.</param>
/// <param name="Types">Possible tags of the operand at the store.</param>
public sealed record TableField(Variable Value, RuntimeTypes Types)
{
    /// <summary>
    /// Whether this raw slot definitely holds a non-nil value.
    /// </summary>
    public MemoryInitialization Initialization => Types switch
    {
        RuntimeTypes.Nil => MemoryInitialization.Absent,
        RuntimeTypes.None => MemoryInitialization.Unknown,
        _ when (Types & RuntimeTypes.Nil) == 0 => MemoryInitialization.Present,
        _ => MemoryInitialization.Unknown,
    };

    /// <summary>
    /// Whether the value might carry object identity, including functions and buffers.
    /// </summary>
    public bool MayContainReference => Types == RuntimeTypes.None
        || (Types & (RuntimeTypes.Table | RuntimeTypes.Function | RuntimeTypes.Thread
            | RuntimeTypes.Buffer | RuntimeTypes.Userdata)) != 0;
}