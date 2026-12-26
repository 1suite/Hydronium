using Hydronium.Core.Instructions;

namespace Hydronium.Core.Optimization;

// Per-call-site inlining context: the callee being inlined and the maps that
// translate its variables and blocks into fresh ones owned by the caller.
/// <summary>
/// Per-call-site inlining context: the callee and the maps translating its variables/blocks into fresh caller-owned ones.
/// </summary>
public class InlineFrame(Closure closure)
{
    /// <summary>
    /// The callee closure being inlined.
    /// </summary>
    public readonly Closure Closure = closure;

    /// <summary>
    /// Callee variable -> fresh caller variable.
    /// </summary>
    public readonly Dictionary<Variable, Variable> VariableMap = [];

    /// <summary>
    /// Callee block -> cloned caller block.
    /// </summary>
    public readonly Dictionary<BasicBlock, BasicBlock> BlockMap = [];

    /// <summary>
    /// Return instructions of the callee and the block each returns from.
    /// </summary>
    public readonly List<(ReturnInstruction Return, BasicBlock Block)> ReturnSites = [];

    /// <summary>
    /// Nil destinations to fill when a return has fewer values than destinations.
    /// </summary>
    public readonly List<(Variable NilVariable, BasicBlock Block)> PendingNilLoads = [];

    /// <summary>
    /// The caller block execution continues in after the inlined body.
    /// </summary>
    public BasicBlock? Continuation;

    private int _tempCounter;

    /// <summary>
    /// Allocates a fresh temporary id for the inlined body.
    /// </summary>
    /// <returns>A fresh temporary id.</returns>
    public int NextTemp()
    {
        return _tempCounter++;
    }
}