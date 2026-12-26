using Hydronium.Core.Instructions;

namespace Hydronium.Core.Analysis;

/// <summary>
/// Closure-local SSA positions, including repeated operands and incoming phi edges.
/// Cell accesses are separate: a cell store is not a new definition of its source.
/// </summary>
public sealed class DefUseAnalysis
{
    private readonly Dictionary<Instruction, (IReadOnlyList<Variable> Defs, IReadOnlyList<Variable> Uses)> _operands = [];
    private readonly Dictionary<Variable, Instruction> _definitions = [];
    private readonly Dictionary<Variable, List<VariableUse>> _uses = [];
    private readonly Dictionary<Instruction, Instruction> _spreads = [];
    private readonly Dictionary<Cell, List<Instruction>> _cells = [];

    internal DefUseAnalysis(AnalysisContext context, Closure closure)
    {
        List<Instruction> instructions = [];
        DominatorAnalysis? dominators = null;

        foreach (var block in closure.Blocks)
        {
            Instruction? previous = null;

            foreach (var instruction in block.LiveInstructions)
            {
                instructions.Add(instruction);

                if (ConsumesSpread(instruction) && previous is ICallInstruction { SetsVariadic: true })
                {
                    _spreads.Add(instruction, previous);
                }

                previous = instruction;

                var cell = instruction switch
                {
                    LoadCellInstruction load => load.Cell,
                    SetCellInstruction store => store.Cell,
                    _ => null,
                };

                if (cell is not null)
                {
                    if (!_cells.TryGetValue(cell, out var accesses))
                    {
                        _cells[cell] = accesses = [];
                    }

                    accesses.Add(instruction);
                }

                // A missing operand contract cannot be interpreted as zero uses (e.g. for liveness).
                var (defs, uses) = InstructionOperands.Of(instruction)
                    ?? throw new NotSupportedException(
                        $"{instruction.GetType().Name} must implement IOperandsInstruction.");

                var phi = instruction as PhiInstruction;

                if (phi is not null)
                {
                    uses = phi.Candidates.ConvertAll(candidate => candidate.Value).AsReadOnly();
                    dominators ??= context.GetDominators(closure);
                }

                _operands.Add(instruction, (defs, uses));

                foreach (var variable in defs)
                {
                    _definitions.Add(variable, instruction);
                }

                // Variable.GetReadLocations de-duplicates instructions and loses argument roles.
                for (var index = 0; index < uses.Count; index++)
                {
                    var predecessor = phi?.Candidates[index].Predecessor;

                    if (!_uses.TryGetValue(uses[index], out var consumers))
                    {
                        _uses[uses[index]] = consumers = [];
                    }

                    consumers.Add(new VariableUse(instruction, index, predecessor,
                        predecessor is not null && dominators?.Dominates(block, predecessor) == true));
                }
            }
        }

        Instructions = instructions.AsReadOnly();
    }

    internal bool Contains(Instruction instruction)
    {
        return _operands.ContainsKey(instruction);
    }

    /// <summary>
    /// Live instructions in block and program order, including terminators.
    /// </summary>
    public IReadOnlyList<Instruction> Instructions { get; }

    /// <summary>
    /// The local definition or null for a foreign or unbound variable.
    /// </summary>
    public Instruction? Definition(Variable value)
    {
        return _definitions.GetValueOrDefault(value);
    }

    /// <summary>
    /// All result slots in assignment order, including argument loads.
    /// </summary>
    public IReadOnlyList<Variable> Definitions(Instruction instruction)
    {
        return _operands[instruction].Defs;
    }

    /// <summary>
    /// Explicit operands in InstructionOperands order, or phi candidates in edge order.
    /// </summary>
    public IReadOnlyList<Variable> Operands(Instruction instruction)
    {
        return _operands[instruction].Uses;
    }

    /// <summary>
    /// Each use in this closure, with duplicates retained.
    /// </summary>
    public IReadOnlyList<VariableUse> Uses(Variable value)
    {
        return _uses.TryGetValue(value, out var uses) ? uses : [];
    }

    /// <summary>
    /// Local loads and stores of this logical captured slot, not its contents.
    /// </summary>
    public IReadOnlyList<Instruction> Accesses(Cell cell)
    {
        return _cells.TryGetValue(cell, out var accesses) ? accesses : [];
    }

    /// <summary>
    /// Whether this consumer expands an implicit tail, including a return of ... .
    /// </summary>
    public static bool ConsumesSpread(Instruction instruction)
    {
        return instruction is IVariadicInstruction { UsesVariadic: true } or ReturnInstruction { UsesVariadic: true };
    }

    /// <summary>
    /// The adjacent spread-producing call, or null for no proven producer (including ...).
    /// </summary>
    public Instruction? SpreadProducer(Instruction consumer)
    {
        return _spreads.GetValueOrDefault(consumer);
    }
}