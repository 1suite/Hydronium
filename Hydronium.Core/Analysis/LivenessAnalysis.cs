using System.Collections.Immutable;

using Hydronium.Core.Instructions;

namespace Hydronium.Core.Analysis;

/// <summary>
/// May-liveness of individual SSA variables in one closure, not the lifetimes of cells,
/// referenced objects or implicit variadic tails. A phi group defines its results in
/// parallel; its operands are read on the corresponding incoming edges only.
/// Queries for positions outside this snapshot throw <see cref="KeyNotFoundException"/>.
/// </summary>
public sealed class LivenessAnalysis
{
    private readonly Dictionary<BasicBlock, ImmutableHashSet<Variable>> _in = [];
    private readonly Dictionary<BasicBlock, ImmutableHashSet<Variable>> _out = [];
    private readonly Dictionary<(BasicBlock From, BasicBlock To), ImmutableHashSet<Variable>> _edges = [];
    private readonly Dictionary<Instruction, (ImmutableHashSet<Variable> Before, ImmutableHashSet<Variable> After)> _points = [];

    internal LivenessAnalysis(AnalysisContext context, Closure closure)
    {
        var facts = context.GetDefUse(closure);
        var effects = context.GetEffects(closure);
        var empty = ImmutableHashSet.Create<Variable>(new ValueOrder(facts));
        Dictionary<(BasicBlock From, BasicBlock To), List<Variable>> inputs = [];
        var outputs = Solve(closure, facts, inputs);
        HashSet<Variable> calls = [];
        HashSet<Variable> suspensions = [];

        foreach (var (block, output) in outputs)
        {
            _out.Add(block, empty.Union(output));
            IndexBlock(block, facts, effects, calls, suspensions);
        }

        AcrossCalls = empty.Union(calls);
        AcrossSuspension = empty.Union(suspensions);

        foreach (var from in closure.Blocks)
        {
            foreach (var to in from.Successors)
            {
                var edge = _in[to];

                if (inputs.TryGetValue((from, to), out var candidates))
                {
                    edge = edge.Union(candidates);
                }

                _edges.Add((from, to), edge);
            }
        }

        AcrossBackEdges = empty.Union(BackEdgeValues(closure.AssociatedBlock));
    }

    /// <summary>
    /// Values surviving at least one possible call, including implicit calls.
    /// </summary>
    public IReadOnlySet<Variable> AcrossCalls { get; }

    /// <summary>
    /// Values surviving at least one instruction that may yield.
    /// </summary>
    public IReadOnlySet<Variable> AcrossSuspension { get; }

    /// <summary>
    /// Values on reachable DFS back edges, including phi inputs. This includes all natural
    /// back edges and may also include cycle-closing edges of irreducible control flow.
    /// </summary>
    public IReadOnlySet<Variable> AcrossBackEdges { get; }

    /// <summary>
    /// Values needed on entry, excluding phi results and edge-only operands.
    /// </summary>
    public IReadOnlySet<Variable> LiveIn(BasicBlock block)
    {
        return _in[block];
    }

    /// <summary>
    /// Union of the outgoing edge sets; empty for blocks without successors.
    /// </summary>
    public IReadOnlySet<Variable> LiveOut(BasicBlock block)
    {
        return _out[block];
    }

    /// <summary>
    /// Values needed before the instruction, or before the entire phi group.
    /// </summary>
    public IReadOnlySet<Variable> Before(Instruction instruction)
    {
        return _points[instruction].Before;
    }

    /// <summary>
    /// Values needed after the instruction, or after the entire phi group.
    /// </summary>
    public IReadOnlySet<Variable> After(Instruction instruction)
    {
        return _points[instruction].After;
    }

    /// <summary>
    /// Successor live-in plus only the phi candidates selected by this edge.
    /// </summary>
    public IReadOnlySet<Variable> OnEdge(BasicBlock from, BasicBlock to)
    {
        return _edges[(from, to)];
    }

    // Propagate each newly live (block, value) pair once. SSA lets us stop at the
    // defining block without revisiting its instructions, even for cyclic graphs.
    private static Dictionary<BasicBlock, HashSet<Variable>> Solve(
        Closure closure,
        DefUseAnalysis facts,
        Dictionary<(BasicBlock From, BasicBlock To), List<Variable>> inputs)
    {
        var outputs = closure.Blocks.ToDictionary(static block => block, static _ => new HashSet<Variable>());
        Queue<(BasicBlock Block, Variable Value)> pending = new();
        HashSet<(BasicBlock Block, Variable Value)> seen = [];

        foreach (var instruction in facts.Instructions)
        {
            var block = instruction.Parent;

            if (instruction is PhiInstruction phi)
            {
                foreach (var candidate in phi.Candidates)
                {
                    var edge = (candidate.Predecessor, block);

                    if (!inputs.TryGetValue(edge, out var values))
                    {
                        inputs.Add(edge, values = []);
                    }

                    values.Add(candidate.Value);
                    AddOutput(candidate.Predecessor, candidate.Value);
                }

                continue;
            }

            foreach (var operand in facts.Operands(instruction))
            {
                AddInput(block, operand);
            }
        }

        while (pending.TryDequeue(out var pair))
        {
            foreach (var predecessor in pair.Block.Predecessors)
            {
                AddOutput(predecessor, pair.Value);
            }
        }

        return outputs;

        void AddOutput(BasicBlock block, Variable value)
        {
            if (outputs[block].Add(value))
            {
                AddInput(block, value);
            }
        }

        void AddInput(BasicBlock block, Variable value)
        {
            if (facts.Definition(value)?.Parent != block && seen.Add((block, value)))
            {
                pending.Enqueue((block, value));
            }
        }
    }

    private void IndexBlock(
        BasicBlock block,
        DefUseAnalysis facts,
        SideEffectAnalysis effects,
        HashSet<Variable> calls,
        HashSet<Variable> suspensions)
    {
        // Persistent sets share the unchanged paths between adjacent points. For each
        // effect, only inspect values added since the last crossing, not the entire set.
        var live = _out[block];
        List<Variable> pendingCalls = [.. live];
        List<Variable> pendingSuspensions = [.. live];
        var instructions = block.LiveInstructions.ToArray();

        for (var index = instructions.Length - 1; index >= 0; index--)
        {
            var instruction = instructions[index];
            var after = live;

            if (instruction is PhiInstruction)
            {
                // SSA requires all phis to precede every ordinary instruction.
                for (var i = 0; i <= index; i++)
                {
                    live = live.Except(facts.Definitions(instructions[i]));
                }

                for (var i = 0; i <= index; i++)
                {
                    _points.Add(instructions[i], (live, after));
                }

                break;
            }

            foreach (var result in facts.Definitions(instruction))
            {
                live = live.Remove(result);
            }

            // Filter after removing results but before adding last-use arguments.
            var flags = effects.Get(instruction);

            if ((flags & Effects.Call) != 0)
            {
                calls.UnionWith(pendingCalls.Where(live.Contains));
                pendingCalls.Clear();
            }

            if ((flags & Effects.Yield) != 0)
            {
                suspensions.UnionWith(pendingSuspensions.Where(live.Contains));
                pendingSuspensions.Clear();
            }

            foreach (var operand in facts.Operands(instruction))
            {
                if (!live.Contains(operand))
                {
                    live = live.Add(operand);
                    pendingCalls.Add(operand);
                    pendingSuspensions.Add(operand);
                }
            }

            _points.Add(instruction, (live, after));
        }

        _in.Add(block, live);
    }

    private IEnumerable<Variable> BackEdgeValues(BasicBlock entry)
    {
        // Explicit enter/leave events keep deep CFGs off the call stack. Only edges
        // to an active ancestor close a cycle, not forward edges into a shared join.
        HashSet<BasicBlock> active = [];
        HashSet<BasicBlock> visited = [];
        Stack<(BasicBlock Block, bool Leave)> stack = new();
        stack.Push((entry, false));

        while (stack.TryPop(out var item))
        {
            var block = item.Block;

            if (item.Leave)
            {
                active.Remove(block);
                continue;
            }

            if (!visited.Add(block))
            {
                continue;
            }

            active.Add(block);
            stack.Push((block, true));

            foreach (var successor in block.Successors)
            {
                if (active.Contains(successor))
                {
                    foreach (var value in OnEdge(block, successor))
                    {
                        yield return value;
                    }
                }
                else
                {
                    stack.Push((successor, false));
                }
            }
        }
    }

    // ImmutableHashSet enumerates by hash. Give each identity a stable local hash
    // rather than exposing process-specific object hashes in the returned sets.
    private sealed class ValueOrder : IEqualityComparer<Variable>
    {
        private readonly Dictionary<Variable, int> _ordinals = [];

        internal ValueOrder(DefUseAnalysis facts)
        {
            foreach (var instruction in facts.Instructions)
            {
                foreach (var value in facts.Definitions(instruction))
                {
                    _ordinals.TryAdd(value, _ordinals.Count);
                }

                foreach (var value in facts.Operands(instruction))
                {
                    _ordinals.TryAdd(value, _ordinals.Count);
                }
            }
        }

        public bool Equals(Variable? x, Variable? y)
        {
            return x == y;
        }

        public int GetHashCode(Variable obj)
        {
            return _ordinals.GetValueOrDefault(obj, -1);
        }
    }
}