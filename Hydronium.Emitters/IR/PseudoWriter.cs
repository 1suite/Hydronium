using Hydronium.Core;
using Hydronium.Core.Instructions;

namespace Hydronium.Emitters.IR;

/// <summary>
/// An <see cref="IWriter"/> that prints instructions in pseudo syntax.
/// </summary>
public sealed class PseudoWriter : IWriter
{
    private readonly Dictionary<Closure, int> _closureIds = [];
    private readonly Dictionary<BasicBlock, int> _blockIds = [];
    private bool _anyClosure;
    private bool _anyBlock;

    private readonly Dictionary<Variable, int> _variableDisambiguator = [];
    private readonly Dictionary<string, int> _nameUseCount = [];

    private string GetVariableName(Variable v)
    {
        if (_variableDisambiguator.TryGetValue(v, out var suffix))
        {
            return suffix == 0 ? v.Name : $"{v.Name}#{suffix}";
        }

        int n = _nameUseCount.GetValueOrDefault(v.Name);
        _nameUseCount[v.Name] = n + 1;
        _variableDisambiguator[v] = n;

        return n == 0 ? v.Name : $"{v.Name}#{n}";
    }

    /// <inheritdoc/>
    public override void Clear()
    {
        base.Clear();
        _closureIds.Clear();
        _blockIds.Clear();
        _anyClosure = false;
        _anyBlock = false;
    }

    /// <summary>
    /// Returns the id assigned to a closure, assigning one on first sight.
    /// </summary>
    /// <param name="closure">The closure to identify.</param>
    /// <returns>The closure's id.</returns>
    public int GetClosureId(Closure closure)
    {
        if (_closureIds.TryGetValue(closure, out int id))
        {
            return id;
        }

        id = _closureIds.Count;
        _closureIds[closure] = id;
        return id;
    }

    /// <summary>
    /// Returns the id assigned to a block.
    /// </summary>
    /// <param name="block">The block to identify.</param>
    /// <returns>The block's id, or -1 when unknown.</returns>
    public int GetBlockId(BasicBlock block)
    {
        return _blockIds.TryGetValue(block, out int id) ? id : -1;
    }

    /// <inheritdoc/>
    public override IDisposable WriteClosure(
        Closure closure,
        IReadOnlyList<BasicBlock> blocks,
        Variable? destination)
    {
        if (_anyClosure)
        {
            WriteLine();
        }

        _anyClosure = true;
        _anyBlock = false;

        _blockIds.Clear();

        for (int i = 0; i < blocks.Count; i++)
        {
            _blockIds[blocks[i]] = i;
        }

        Write("function Closure_C")
            .Write(GetClosureId(closure))
            .WriteLine("(Args, VarArg)");

        Write("    Args = ")
            .WriteLine(closure.ArgumentCount.ToString());

        Write("    VarArg = ")
            .WriteLine(Bool(closure.VariadicArgumentPresent));

        Write("    Upvalues = ");
        WriteCellSet(closure.Upvalues);
        WriteLine();

        var scope = Indent();

        return new OnDispose(() =>
        {
            scope.Dispose();
            WriteLine("end");
        });
    }

    /// <inheritdoc/>
    public override IDisposable WriteBlock(BasicBlock block)
    {
        if (_anyBlock)
        {
            WriteLine();
        }

        _anyBlock = true;

        var tag = block.Predecessors.Count == 0 ? "Entry" : "Basic";

        Write("--; Block B")
            .Write(GetBlockId(block))
            .Write(" (")
            .Write(tag)
            .WriteLine(")");

        WriteLine("do");

        foreach (var comment in block.Comments)
        {
            WriteLine($"-- {comment}");
        }

        var scope = Indent();

        return new OnDispose(() =>
        {
            scope.Dispose();
            WriteLine("end");
        });
    }

    /// <inheritdoc/>
    public override void WriteLoadNil(Variable destination)
    {
        Write("LoadNil(")
            .Write(GetVariableName(destination))
            .WriteLine(")");
    }

    /// <inheritdoc/>
    public override void WriteLoadString(string value, Variable destination)
    {
        Write("LoadString(")
            .Write(Quote(value))
            .Write(", ")
            .Write(GetVariableName(destination))
            .WriteLine(")");
    }

    /// <inheritdoc/>
    public override void WriteLoadNumber(double value, Variable destination)
    {
        Write("LoadNumber(")
            .Write(value)
            .Write(", ")
            .Write(GetVariableName(destination))
            .WriteLine(")");
    }

    /// <inheritdoc/>
    public override void WriteLoadInteger(long value, Variable destination)
    {
        Write("LoadInteger(")
            .Write(value)
            .Write(", ")
            .Write(GetVariableName(destination))
            .WriteLine(")");
    }

    /// <inheritdoc/>
    public override void WriteLoadBoolean(bool value, Variable destination)
    {
        Write("LoadBoolean(")
            .Write(Bool(value))
            .Write(", ")
            .Write(GetVariableName(destination))
            .WriteLine(")");
    }

    /// <summary>
    /// Writes LoadClosure(closure, destination).
    /// </summary>
    /// <param name="value">The closure to load.</param>
    /// <param name="destination">The variable receiving it.</param>
    public void WriteLoadClosure(Closure value, Variable destination)
    {
        Write("LoadClosure(Closure_C")
            .Write(GetClosureId(value))
            .Write(", ")
            .Write(GetVariableName(destination))
            .WriteLine(")");
    }

    /// <inheritdoc/>
    public override void WriteGetGlobal(string global, Variable destination)
    {
        Write("GetGlobal(")
            .Write(Quote(global))
            .Write(", ")
            .Write(GetVariableName(destination))
            .WriteLine(")");
    }

    /// <inheritdoc/>
    public override void WriteSetGlobal(Variable source, string global)
    {
        Write("SetGlobal(")
            .Write(GetVariableName(source))
            .Write(", ")
            .Write(Quote(global))
            .WriteLine(")");
    }

    /// <inheritdoc/>
    public override void WriteGetTable(
        Variable table,
        Variable key,
        Variable destination)
    {
        Write("GetTable(")
            .Write(GetVariableName(table))
            .Write(", ")
            .Write(GetVariableName(key))
            .Write(", ")
            .Write(GetVariableName(destination))
            .WriteLine(")");
    }

    /// <inheritdoc/>
    public override void WriteSetTable(
        Variable table,
        Variable key,
        Variable value)
    {
        Write("SetTable(")
            .Write(GetVariableName(table))
            .Write(", ")
            .Write(GetVariableName(key))
            .Write(", ")
            .Write(GetVariableName(value))
            .WriteLine(")");
    }

    /// <inheritdoc/>
    public override void WriteSetLocal(
        Variable source,
        Variable destination)
    {
        Write("SetLocal(")
            .Write(GetVariableName(source))
            .Write(", ")
            .Write(GetVariableName(destination))
            .WriteLine(")");
    }

    /// <inheritdoc/>
    public override void WriteNewTable(Variable destination, int size)
    {
        Write("NewTable(")
            .Write(GetVariableName(destination))
            .Write(", ")
            .Write(size)
            .WriteLine(")");
    }

    /// <inheritdoc/>
    public override void WriteAppendList(
        Variable table,
        IEnumerable<Variable> sources)
    {
        Write("AppendList(")
            .Write(GetVariableName(table))
            .Write(", Sources = ");

        WriteVarSet(sources);

        WriteLine(")");
    }

    /// <inheritdoc/>
    public override void WriteAppendListVariadic(Variable table)
    {
        Write("AppendListVariadic(")
            .Write(GetVariableName(table))
            .WriteLine(")");
    }

    /// <inheritdoc/>
    public override void WriteLoadCell(Cell cell, Variable destination)
    {
        Write("LoadCell(")
            .Write(cell.Name)
            .Write(", ")
            .Write(GetVariableName(destination))
            .WriteLine(")");
    }

    /// <inheritdoc/>
    public override void WriteSetCell(Cell cell, Variable source)
    {
        Write("SetCell(")
            .Write(cell.Name)
            .Write(", ")
            .Write(GetVariableName(source))
            .WriteLine(")");
    }

    /// <inheritdoc/>
    public override void WriteUnary(
        Variable target,
        Operator @operator,
        Variable destination)
    {
        Write("Unary(")
            .Write(GetVariableName(target))
            .Write(", ")
            .Write(@operator.ToString())
            .Write(", ")
            .Write(GetVariableName(destination))
            .WriteLine(")");
    }

    /// <inheritdoc/>
    public override void WriteBinary(
        Variable left,
        Variable right,
        Operator @operator,
        Variable destination)
    {
        Write("Binary(")
            .Write(GetVariableName(left))
            .Write(", ")
            .Write(GetVariableName(right))
            .Write(", ")
            .Write(@operator.ToString())
            .Write(", ")
            .Write(GetVariableName(destination))
            .WriteLine(")");
    }

    /// <inheritdoc/>
    public override void WriteCall(
        Variable callee,
        IEnumerable<Variable> arguments,
        IEnumerable<Variable> destinations,
        bool usesVariadic,
        bool setsVariadic)
    {
        Write("Call(")
            .Write(GetVariableName(callee))
            .Write(", { Args = ");

        WriteVarSet(arguments);

        Write(", Destinations = ");
        WriteVarSet(destinations);

        Write(", UsesVarArg = ")
            .Write(Bool(usesVariadic));

        Write(", SetsVarArg = ")
            .Write(Bool(setsVariadic));

        WriteLine(" })");
    }

    /// <inheritdoc/>
    public override void WriteFastCall(
        BuiltIn builtIn,
        IEnumerable<Variable> arguments,
        IEnumerable<Variable> destinations,
        bool usesVariadic,
        bool setsVariadic)
    {
        Write("FastCall(")
            .Write(builtIn.ToString())
            .Write(", { Args = ");

        WriteVarSet(arguments);

        Write(", Destinations = ");
        WriteVarSet(destinations);

        Write(", UsesVarArg = ")
            .Write(Bool(usesVariadic));

        Write(", SetsVarArg = ")
            .Write(Bool(setsVariadic));

        WriteLine(" })");
    }

    /// <inheritdoc/>
    public override void WriteNameCall(
        Variable callee,
        string method,
        IEnumerable<Variable> arguments,
        IEnumerable<Variable> destinations,
        bool usesVariadic,
        bool setsVariadic)
    {
        Write("NameCall(")
            .Write(GetVariableName(callee))
            .Write(", ")
            .Write(Quote(method))
            .Write(", { Args = ");

        WriteVarSet(arguments);

        Write(", Destinations = ");
        WriteVarSet(destinations);

        Write(", UsesVarArg = ")
            .Write(Bool(usesVariadic));

        Write(", SetsVarArg = ")
            .Write(Bool(setsVariadic));

        WriteLine(" })");
    }

    /// <inheritdoc/>
    public override void WriteLoadArgument(
        int index,
        Variable destination)
    {
        Write("LoadArgument(")
            .Write(index)
            .Write(", ")
            .Write(GetVariableName(destination))
            .WriteLine(")");
    }

    /// <inheritdoc/>
    public override void WriteLoadVariadic(
        IEnumerable<Variable> destinations)
    {
        Write("VariadicArgument(");

        WriteVarSet(destinations);

        WriteLine(")");
    }

    /// <inheritdoc/>
    public override void WritePhi(
        List<PhiCandidate> candidates,
        Variable destination)
    {
        Write("Phi(");

        WritePhiCandidates(candidates);

        Write(", ")
            .Write(GetVariableName(destination))
            .WriteLine(")");
    }

    /// <inheritdoc/>
    public override void WriteReturn(
        IEnumerable<Variable> arguments,
        bool usesVariadic)
    {
        Write("Return(");

        WriteVarSet(arguments);

        Write(", ")
            .Write(Bool(usesVariadic))
            .WriteLine(")");
    }

    /// <inheritdoc/>
    public override void WriteJump(BasicBlock target)
    {
        Write("Jump(B")
            .Write(GetBlockId(target))
            .WriteLine(")");
    }

    /// <inheritdoc/>
    public override void WriteJumpIf(
        Variable condition,
        BasicBlock truthyTarget,
        BasicBlock falsyTarget)
    {
        Write("JumpIf(")
            .Write(GetVariableName(condition))
            .Write(", B")
            .Write(GetBlockId(truthyTarget))
            .Write(", B")
            .Write(GetBlockId(falsyTarget))
            .WriteLine(")");
    }

    /// <inheritdoc/>
    public override void WriteGenericForLoop(
        Variable iterator,
        Variable state,
        Variable control,
        IEnumerable<Variable> loopVariables,
        BasicBlock body,
        BasicBlock exit)
    {
        Write("GenericForLoop(")
            .Write(GetVariableName(iterator))
            .Write(", ")
            .Write(GetVariableName(state))
            .Write(", ")
            .Write(GetVariableName(control))
            .Write(", ");

        WriteVarSet(loopVariables);

        Write(", B")
            .Write(GetBlockId(body))
            .Write(", B")
            .Write(GetBlockId(exit))
            .WriteLine(")");
    }

    /// <inheritdoc/>
    public override void WriteNumericForLoop(
        Variable counter,
        Variable limit,
        Variable step,
        BasicBlock body,
        BasicBlock exit)
    {
        Write("NumericForLoop(")
            .Write(GetVariableName(counter))
            .Write(", ")
            .Write(GetVariableName(limit))
            .Write(", ")
            .Write(GetVariableName(step))
            .Write(", B")
            .Write(GetBlockId(body))
            .Write(", B")
            .Write(GetBlockId(exit))
            .WriteLine(")");
    }

    private void WriteVarSet(IEnumerable<Variable> vars)
    {
        var list = vars as IReadOnlyList<Variable> ?? [.. vars];

        if (list.Count == 0)
        {
            Write("{}");
            return;
        }

        Write("{ ");

        for (int i = 0; i < list.Count; i++)
        {
            if (i > 0)
            {
                Write(", ");
            }

            Write(GetVariableName(list[i]));
        }

        Write(" }");
    }

    private void WriteCellSet(IEnumerable<Cell> cells)
    {
        var list = cells as IReadOnlyList<Cell> ?? [.. cells];

        if (list.Count == 0)
        {
            Write("{}");
            return;
        }

        Write("{ ");

        for (int i = 0; i < list.Count; i++)
        {
            if (i > 0)
            {
                Write(", ");
            }

            Write(list[i].Name);
        }

        Write(" }");
    }

    private void WritePhiCandidates(List<PhiCandidate> candidates)
    {
        if (candidates.Count == 0)
        {
            Write("{}");
            return;
        }

        Write("{ ");

        for (int i = 0; i < candidates.Count; i++)
        {
            if (i > 0)
            {
                Write(", ");
            }

            Write('B')
                .Write(GetBlockId(candidates[i].Predecessor))
                .Write(':')
                .Write(GetVariableName(candidates[i].Value));
        }

        Write(" }");
    }
}