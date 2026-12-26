namespace Hydronium.Core.Analysis;

// Per-block loop-nesting depth via dominance-based back edges and natural
// loops, per Wu-Larus's localNesting heuristic.
/// <summary>
/// Per-block loop-nesting depth derived from natural loops (Wu-Larus localNesting heuristic).
/// </summary>
public sealed class LoopNestingAnalysis
{
    private readonly Dictionary<BasicBlock, int> _nestingDepth = [];
    private readonly NaturalLoopAnalysis _naturalLoops;

    /// <summary>
    /// All loop header blocks.
    /// </summary>
    public IEnumerable<BasicBlock> Headers => _naturalLoops.Headers;

    /// <summary>
    /// Builds nesting depths for <paramref name="closure"/>, computing dominators itself.
    /// </summary>
    /// <param name="closure">The closure to analyze.</param>
    public LoopNestingAnalysis(Closure closure)
        : this(closure, new DominatorAnalysis(closure))
    {
    }

    /// <summary>
    /// Builds nesting depths for <paramref name="closure"/> using precomputed <paramref name="dominators"/>.
    /// </summary>
    /// <param name="closure">The closure to analyze.</param>
    /// <param name="dominators">Precomputed dominator analysis of <paramref name="closure"/>.</param>
    public LoopNestingAnalysis(Closure closure, DominatorAnalysis dominators)
    {
        _naturalLoops = new NaturalLoopAnalysis(closure, dominators);

        foreach (var block in closure.Blocks)
        {
            _nestingDepth[block] = 0;
        }

        foreach (var header in _naturalLoops.Headers)
        {
            foreach (var block in _naturalLoops.GetBody(header))
            {
                _nestingDepth[block]++;
            }
        }
    }


    // Number of loops containing the block, 0 at entry level and for unreachable code.
    /// <summary>
    /// Number of loops containing <paramref name="block"/> (0 at entry level).
    /// </summary>
    /// <param name="block">The block to query.</param>
    /// <returns>The number of loops containing <paramref name="block"/>.</returns>
    public int GetNestingDepth(BasicBlock block)
    {
        return _nestingDepth.TryGetValue(block, out var depth) ? depth : 0;
    }

    // Cost multiples ~10x per nesting level.
    /// <summary>
    /// Frequency cost of <paramref name="block"/>: ~10x per nesting level.
    /// </summary>
    /// <param name="block">The block to query.</param>
    /// <returns>The frequency cost of <paramref name="block"/> (~10x per nesting level).</returns>
    public long GetBlockFrequencyCost(BasicBlock block)
    {
        return (long)Math.Pow(10, _nestingDepth.GetValueOrDefault(block));
    }

    // Cost multiples ~10x per nesting level.
    /// <summary>
    /// Instruction cost of <paramref name="block"/> scaled by its loop-nesting frequency.
    /// </summary>
    /// <param name="block">The block to query.</param>
    /// <returns>The instruction cost of <paramref name="block"/> scaled by its nesting frequency.</returns>
    public long GetBlockCost(BasicBlock block)
    {
        return block.LiveInstructions.Sum(instruction => instruction.Cost) * (long)Math.Pow(10, GetNestingDepth(block));
    }

    /// <summary>
    /// Whether <paramref name="block"/> is a loop header.
    /// </summary>
    /// <param name="block">The block to test.</param>
    /// <returns>Whether <paramref name="block"/> is a loop header.</returns>
    public bool IsLoopHeader(BasicBlock block)
    {
        return Headers.Contains(block);
    }
}