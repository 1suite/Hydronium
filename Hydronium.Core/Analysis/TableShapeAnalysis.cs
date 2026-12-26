using System.Collections.Immutable;

using Hydronium.Core.Instructions;

namespace Hydronium.Core.Analysis;

/// <summary>
/// Point-specific raw fields of fresh tables within one basic block. Direct SSA copies share
/// the same allocation. Unknown owners, possible callbacks and block boundaries discard facts
/// rather than assuming references did not escape through cells, keys or cyclic stores.
/// </summary>
public sealed class TableShapeAnalysis
{
    private readonly Dictionary<Variable, (Variable Root, int Position)> _aliases = [];
    private readonly Dictionary<Instruction, int> _positions = [];
    private readonly List<ImmutableDictionary<Variable, TableShape>> _states = [];

    internal TableShapeAnalysis(AnalysisContext context, Closure closure)
    {
        var facts = context.GetDefUse(closure);
        var types = context.GetTypes(closure);
        var effects = context.GetEffects(closure);

        foreach (var block in closure.Blocks)
        {
            // States share unchanged maps and fields. Each block needs its own entry even
            // when the previous block ends with an unconditional jump.
            var state = ImmutableDictionary<Variable, TableShape>.Empty;
            _states.Add(state);

            foreach (var instruction in block.LiveInstructions)
            {
                _positions.Add(instruction, _states.Count - 1);

                switch (instruction)
                {
                    case NewTableInstruction allocation:
                        var table = allocation.Destination;
                        _aliases.Add(table, (table, _states.Count));
                        state = state.Add(table, TableShape.Empty);
                        break;

                    case SetLocalInstruction copy:
                        Alias(copy.Source, copy.Destination);
                        break;

                    case GetTableInstruction read when IsPlain(read.Table):
                    case SetCellInstruction:
                        break;

                    case SetTableInstruction write when IsPlain(write.Table):
                        Store(write.Table, write.Key, write.Value);
                        break;

                    case FastCallInstruction call when context.TrustBuiltins && call.Arguments.Count >= 3
                        && call.BuiltIn == BuiltIn.RawSet && IsPlain(call.Arguments[0]):
                        Store(call.Arguments[0], call.Arguments[1], call.Arguments[2]);
                        AliasResult(call);
                        break;

                    case FastCallInstruction call when context.TrustBuiltins && call.Arguments.Count >= 2
                        && call.BuiltIn == BuiltIn.SetMetatable && IsPlain(call.Arguments[0]):
                        // Even a raw access cannot rely on previously strong values in a weak table.
                        var meta = types.GetAt(call.Arguments[1], block);

                        if (meta != RuntimeTypes.Nil)
                        {
                            state = state.SetItem(Root(call.Arguments[0]), (meta & RuntimeTypes.Nil) == 0
                                ? TableShape.WithMetatable
                                : TableShape.Unknown);
                        }

                        AliasResult(call);
                        break;

                    default:
                        // Includes indirect stores, implicit dispatch, untrusted FastCalls and
                        // appends. Neither an array-size hint nor #t proves an append position.
                        if ((effects.Get(instruction) & (Effects.InvokeUserCode | Effects.Yield | Effects.WriteMemory)) != 0)
                        {
                            state = state.Clear();
                        }

                        break;
                }

                _states.Add(state);
            }

            Variable Root(Variable value)
            {
                return _aliases.TryGetValue(value, out var alias) ? alias.Root : value;
            }

            bool IsPlain(Variable value)
            {
                return state.GetValueOrDefault(Root(value))?.HasMetatable == false;
            }

            void Alias(Variable source, Variable destination)
            {
                if (state.ContainsKey(Root(source)))
                {
                    _aliases.Add(destination, (Root(source), _states.Count));
                }
            }

            void AliasResult(FastCallInstruction call)
            {
                if (call.Destinations.Count != 0)
                {
                    Alias(call.Arguments[0], call.Destinations[0]);
                }
            }

            void Store(Variable owner, Variable key, Variable value)
            {
                var root = Root(owner);

                // Only copies preserve a literal without arithmetic or conversion. A phi
                // (including a loop-carried key) is deliberately not treated as a copy.
                while (!types.MayCoerceCounter(key) && facts.Definition(key) is SetLocalInstruction copy)
                {
                    key = copy.Source;
                }

                var field = new TableField(value, types.GetAt(value, block));
                var literal = types.MayCoerceCounter(key) ? null : facts.Definition(key);
                state = state.SetItem(root, state[root].Store(literal, field));
            }
        }
    }

    /// <summary>
    /// Raw shape immediately before a live instruction, or unknown outside this snapshot.
    /// </summary>
    public TableShape Before(Variable table, Instruction instruction)
    {
        return At(table, instruction, 0);
    }

    /// <summary>
    /// Raw shape on normal completion, or unknown outside this snapshot.
    /// </summary>
    public TableShape After(Variable table, Instruction instruction)
    {
        return At(table, instruction, 1);
    }

    private TableShape At(Variable table, Instruction instruction, int offset)
    {
        return _positions.TryGetValue(instruction, out var position) && _aliases.TryGetValue(table, out var alias)
            && position + offset >= alias.Position
            ? _states[position + offset].GetValueOrDefault(alias.Root, TableShape.Unknown)
            : TableShape.Unknown;
    }
}