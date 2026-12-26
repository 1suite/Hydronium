using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;

using Hydronium.Core.Instructions;

using Loretta.CodeAnalysis.Lua;

namespace Hydronium.Core;

/// <summary>
/// Base class of every IR instruction: a value-producing or effectful node owned by a basic block.
/// </summary>
public abstract class Instruction : IMappedToNode
{
    // Each instruction has an assigned cost, defaults to 1
    /// <summary>
    /// Relative cost used by the inliner; higher means more expensive. Defaults to 1.
    /// </summary>
    public virtual int Cost => 1;

    /// <summary>
    /// The block this instruction belongs to.
    /// </summary>
    public BasicBlock Parent;

    // Tombstone flag for deferred removal. Instructions marked dead are
    // physically dropped by BasicBlock the next time its instruction list
    // is read (see BasicBlock.Instructions), turning k in-place O(n) removals
    // into a single O(n) compaction while keeping the contiguous List layout.
    /// <summary>
    /// Tombstone flag: dead instructions are physically dropped on the next read of the block's instruction list.
    /// </summary>
    public bool IsDead;

    /// <inheritdoc/>
    public LuaSyntaxNode? Node { get; internal set; }
#pragma warning disable IDE0290
    protected Instruction(BasicBlock parent)
#pragma warning restore IDE0290
    {
        Parent = parent;

        // Record the node being lowered, if any, so the instruction can be traced back to source.
        Node = parent.AssociatedClosure.NodeCursor?.Node;
    }

    /// <summary>
    /// Deep-copies this instruction for <paramref name="parent"/>, remapping variables and blocks through the given dictionaries.
    /// The copy keeps this instruction's <see cref="Node"/>, as it is still the result of the same source node.
    /// </summary>
    public Instruction? Clone(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent)
    {
        var cloned = CloneCore(variables, blocks, parent);

        if (cloned is null)
        {
            return null;
        }

        cloned.Node = Node;

        return cloned;
    }

    /// <summary>
    /// Builds the copy returned by <see cref="Clone"/>: implementations only rebuild their own operands,
    /// the node mapping is transferred by <see cref="Clone"/>.
    /// </summary>
    protected abstract Instruction? CloneCore(
        Dictionary<Variable, Variable> variables,
        Dictionary<BasicBlock, BasicBlock> blocks,
        BasicBlock parent);

    protected static Variable MapVariable(Dictionary<Variable, Variable> variables, Variable variable)
    {
        return variables.TryGetValue(variable, out var mappedVariable) ? mappedVariable : variable;
    }

    protected static List<Variable> MapVariables(
        Dictionary<Variable, Variable> mapping,
        List<Variable> variables)
    {
        return [.. variables.Select(variable => MapVariable(mapping, variable))];
    }

    protected static BasicBlock MapBlock(Dictionary<BasicBlock, BasicBlock> blocks, BasicBlock block)
    {
        return blocks.TryGetValue(block, out var mappedBlock) ? mappedBlock : block;
    }

    /// <summary>
    /// Rewrites operands that reference <paramref name="old"/> to use <paramref name="new"/>.
    /// </summary>
    public abstract void PatchOperands(Variable old, Variable @new);

    /// <summary>
    /// Drops every read-location registration held by this instruction.
    /// </summary>
    public abstract void RemoveAllReadLocations();
}

// TODO: Add unit tests to check if `WriteLocation` is respected
/// <summary>
/// Fluent factory that appends instructions to a block and wires up read locations and destinations.
/// </summary>
public class InstructionEmitter(BasicBlock block)
{
    private readonly BasicBlock _block = block;
    private bool _shouldEmitFirst = false;
    private int _potentialEmitAt = -1;
    private bool _shouldEmitBeforeTerminator = false;

    /// <summary>
    /// Appends <paramref name="instruction"/> to the block, honoring any pending EmitFirst/EmitAt/EmitBeforeTerminator placement. Throws if the block is already terminated.
    /// </summary>
    /// <param name="instruction">The instruction to append to the block.</param>
    /// <returns>The same instruction, typed as <typeparamref name="T"/>, for chaining.</returns>
    public T Emit<T>(T instruction) where T : Instruction
    {
        // Will simplify bug detection.
        if (_block.Terminator is not null
            && (!_shouldEmitFirst)
            && (_potentialEmitAt == -1)
            && (!_shouldEmitBeforeTerminator))
        {
            throw new InvalidOperationException("The block is terminated.");
        }

        if (_shouldEmitBeforeTerminator)
        {
            var instructions = _block.Instructions;
            int index = _block.Terminator is Instruction terminator
                ? instructions.IndexOf(terminator)
                : instructions.Count;

            instructions.Insert(index, instruction);
            _shouldEmitBeforeTerminator = false;
            return instruction;
        }

        if (_potentialEmitAt > -1)
        {
            _block.Instructions.Insert(_potentialEmitAt, instruction);
            _potentialEmitAt = -1;
            return instruction;
        }

        if (_shouldEmitFirst)
        {
            _block.Instructions.Insert(0, instruction);
            _shouldEmitFirst = false;
            return instruction;
        }

        _block.Instructions.Add(instruction);
        return instruction;
    }


    /// <summary>
    /// Places the next emitted instruction at the very start of the block.
    /// </summary>
    /// <returns>This emitter, for chaining.</returns>
    public InstructionEmitter EmitFirst()
    {
        if (_shouldEmitFirst)
        {
            throw new InvalidOperationException("Cannot call EmitFirst twice or must consume its result.");
        }

        _shouldEmitFirst = true;
        return this;
    }

    /// <summary>
    /// Places the next emitted instruction at <paramref name="index"/> in the block.
    /// </summary>
    /// <param name="index">The index to insert the next instruction at.</param>
    /// <returns>This emitter, for chaining.</returns>
    public InstructionEmitter EmitAt(int index)
    {
        if (_potentialEmitAt != -1)
        {
            throw new InvalidOperationException("Cannot call EmitAt twice or must consume its result.");
        }

        if (index < 0)
        {
            throw new ArgumentException("'index' is negative.");
        }

        _potentialEmitAt = index;
        return this;
    }

    /// <summary>
    /// Places the next emitted instruction just before the block's terminator.
    /// </summary>
    /// <returns>This emitter, for chaining.</returns>
    public InstructionEmitter EmitBeforeTerminator()
    {
        if (_shouldEmitBeforeTerminator)
        {
            throw new InvalidOperationException("Cannot call EmitBeforeTerminator twice or must consume its result.");
        }

        _shouldEmitBeforeTerminator = true;
        return this;
    }

    /// <summary>
    /// Emits <paramref name="destination"/> = nil.
    /// </summary>
    /// <param name="destination">The variable receiving nil.</param>
    /// <returns>The emitted instruction.</returns>
    public LoadNilInstruction LoadNil(Variable destination)
    {
        var instruction = Emit(new LoadNilInstruction(destination, _block));
        destination.Finalize(instruction);

        return instruction;
    }

    /// <summary>
    /// Emits <paramref name="destination"/> = <paramref name="value"/> (string).
    /// </summary>
    /// <param name="value">The string constant.</param>
    /// <param name="destination">The variable receiving it.</param>
    /// <returns>The emitted instruction.</returns>
    public LoadStringInstruction LoadString(string value, Variable destination)
    {
        var instruction = Emit(new LoadStringInstruction(value, destination, _block));
        destination.Finalize(instruction);

        return instruction;
    }

    /// <summary>
    /// Emits <paramref name="destination"/> = <paramref name="value"/> (number).
    /// </summary>
    /// <param name="value">The number constant.</param>
    /// <param name="destination">The variable receiving it.</param>
    /// <returns>The emitted instruction.</returns>
    public LoadNumberInstruction LoadNumber(double value, Variable destination)
    {
        var instruction = Emit(new LoadNumberInstruction(value, destination, _block));
        destination.Finalize(instruction);

        return instruction;
    }

    /// <summary>
    /// Emits <paramref name="destination"/> = <paramref name="value"/> (integer).
    /// </summary>
    /// <param name="value">The integer constant.</param>
    /// <param name="destination">The variable receiving it.</param>
    /// <returns>The emitted instruction.</returns>
    public LoadIntegerInstruction LoadInteger(long value, Variable destination)
    {
        var instruction = Emit(new LoadIntegerInstruction(value, destination, _block));
        destination.Finalize(instruction);

        return instruction;
    }

    /// <summary>
    /// Emits <paramref name="destination"/> = <paramref name="value"/> (boolean).
    /// </summary>
    /// <param name="value">The boolean constant.</param>
    /// <param name="destination">The variable receiving it.</param>
    /// <returns>The emitted instruction.</returns>
    public LoadBooleanInstruction LoadBoolean(bool value, Variable destination)
    {
        var instruction = Emit(new LoadBooleanInstruction(value, destination, _block));
        destination.Finalize(instruction);

        return instruction;
    }

    /// <summary>
    /// Emits <paramref name="destination"/> = the closure <paramref name="value"/>.
    /// </summary>
    /// <param name="value">The closure to load.</param>
    /// <param name="destination">The variable receiving it.</param>
    /// <returns>The emitted instruction.</returns>
    public LoadClosureInstruction LoadClosure(Closure value, Variable destination)
    {
        var instruction = Emit(new LoadClosureInstruction(value, destination, _block));

        value.AddReadLocation(instruction);

        destination.Finalize(instruction);

        return instruction;
    }

    /// <summary>
    /// Emits <paramref name="destination"/> = <paramref name="left"/> <paramref name="operator"/> <paramref name="right"/>.
    /// </summary>
    /// <param name="left">The left operand.</param>
    /// <param name="right">The right operand.</param>
    /// <param name="operator">The operator to apply.</param>
    /// <param name="destination">The variable receiving the result.</param>
    /// <returns>The emitted instruction.</returns>
    public BinaryInstruction Binary(Variable left, Variable right, Operator @operator, Variable destination)
    {
        var instruction = Emit(new BinaryInstruction(left, right, @operator, destination, _block));

        left.AddReadLocation(instruction);
        right.AddReadLocation(instruction);

        destination.Finalize(instruction);

        return instruction;
    }

    /// <summary>
    /// Emits <paramref name="destination"/> = <paramref name="source"/>.
    /// </summary>
    /// <param name="source">The value to copy.</param>
    /// <param name="destination">The local to set.</param>
    /// <returns>The emitted instruction.</returns>
    public SetLocalInstruction SetLocal(Variable source, Variable destination)
    {
        var instruction = Emit(new SetLocalInstruction(source, destination, _block));
        source.AddReadLocation(instruction);
        destination.Finalize(instruction);

        return instruction;
    }

    /// <summary>
    /// Emits <paramref name="destination"/> = <paramref name="operator"/> <paramref name="target"/>.
    /// </summary>
    /// <param name="target">The operand.</param>
    /// <param name="operator">The operator to apply.</param>
    /// <param name="destination">The variable receiving the result.</param>
    /// <returns>The emitted instruction.</returns>
    public UnaryInstruction Unary(Variable target, Operator @operator, Variable destination)
    {
        var instruction = Emit(new UnaryInstruction(target, @operator, destination, _block));
        target.AddReadLocation(instruction);
        destination.Finalize(instruction);

        return instruction;
    }

    /// <summary>
    /// Emits <paramref name="destination"/> = global <paramref name="global"/>.
    /// </summary>
    /// <param name="global">The global's name.</param>
    /// <param name="destination">The variable receiving its value.</param>
    /// <returns>The emitted instruction.</returns>
    public GetGlobalInstruction GetGlobal(string global, Variable destination)
    {
        var instruction = Emit(new GetGlobalInstruction(global, destination, _block));
        destination.Finalize(instruction);

        return instruction;
    }

    /// <summary>
    /// Emits global <paramref name="global"/> = <paramref name="source"/>.
    /// </summary>
    /// <param name="source">The value to write.</param>
    /// <param name="global">The global's name.</param>
    /// <returns>The emitted instruction.</returns>
    public SetGlobalInstruction SetGlobal(Variable source, string global)
    {
        var instruction = Emit(new SetGlobalInstruction(source, global, _block));
        source.AddReadLocation(instruction);

        return instruction;
    }

    /// <summary>
    /// Emits a call of <paramref name="callee"/> with <paramref name="arguments"/>, writing results into <paramref name="destinations"/>.
    /// </summary>
    /// <param name="callee">The function value to call.</param>
    /// <param name="arguments">The call arguments.</param>
    /// <param name="destinations">The variables receiving the call results.</param>
    /// <param name="usesVariadic">Whether the variadic arguments are passed along.</param>
    /// <param name="setsVariadic">Whether the results fill the variadic slots.</param>
    /// <returns>The emitted instruction.</returns>
    public CallInstruction Call(
        Variable callee,
        List<Variable> arguments,
        List<Variable> destinations,
        bool usesVariadic,
        bool setsVariadic)
    {
        var instruction = Emit(
            new CallInstruction(callee, arguments, destinations, usesVariadic, setsVariadic, _block));
        callee.AddReadLocation(instruction);

        foreach (var argument in arguments)
        {
            argument.AddReadLocation(instruction);
        }

        foreach (var destination in destinations)
        {
            destination.Finalize(instruction);
        }

        return instruction;
    }

    /// <summary>
    /// Emits a method call <paramref name="callee"/>:<paramref name="method"/>(<paramref name="arguments"/>), writing results into <paramref name="destinations"/>.
    /// </summary>
    /// <param name="callee">The object the method is called on.</param>
    /// <param name="method">The method name.</param>
    /// <param name="arguments">The call arguments (excluding the object).</param>
    /// <param name="destinations">The variables receiving the call results.</param>
    /// <param name="usesVariadic">Whether the variadic arguments are passed along.</param>
    /// <param name="setsVariadic">Whether the results fill the variadic slots.</param>
    /// <returns>The emitted instruction.</returns>
    public NameCallInstruction NameCall(
        Variable callee,
        string method,
        List<Variable> arguments,
        List<Variable> destinations,
        bool usesVariadic,
        bool setsVariadic)
    {
        var instruction = Emit(
            new NameCallInstruction(callee, method, arguments, destinations, usesVariadic, setsVariadic, _block));
        callee.AddReadLocation(instruction);

        foreach (var argument in arguments)
        {
            argument.AddReadLocation(instruction);
        }

        foreach (var destination in destinations)
        {
            destination.Finalize(instruction);
        }

        return instruction;
    }

    /// <summary>
    /// Emits <paramref name="destination"/> = new table with array size hint <paramref name="size"/>.
    /// </summary>
    /// <param name="destination">The variable receiving the table.</param>
    /// <param name="size">Array-size hint.</param>
    /// <returns>The emitted instruction.</returns>
    public NewTableInstruction NewTable(Variable destination, int size)
    {
        var instruction = Emit(new NewTableInstruction(destination, size, _block));
        destination.Finalize(instruction);

        return instruction;
    }

    /// <summary>
    /// Emits <paramref name="table"/>[<paramref name="key"/>] = <paramref name="value"/>.
    /// </summary>
    /// <param name="table">The table being indexed.</param>
    /// <param name="key">The key.</param>
    /// <param name="value">The value stored.</param>
    /// <returns>The emitted instruction.</returns>
    public SetTableInstruction SetTable(Variable table, Variable key, Variable value)
    {
        var instruction = Emit(new SetTableInstruction(table, key, value, _block));

        table.AddReadLocation(instruction);
        key.AddReadLocation(instruction);
        value.AddReadLocation(instruction);

        return instruction;
    }

    /// <summary>
    /// Emits an append of the trailing variadic arguments onto <paramref name="table"/>.
    /// </summary>
    /// <param name="table">The table to append the variadic arguments to.</param>
    /// <returns>The emitted instruction.</returns>
    public AppendListVariadicInstruction AppendListVariadic(Variable table)
    {
        var instruction = Emit(new AppendListVariadicInstruction(table, _block));
        table.AddReadLocation(instruction);

        return instruction;
    }

    /// <summary>
    /// Emits <paramref name="destination"/> = <paramref name="table"/>[<paramref name="key"/>].
    /// </summary>
    /// <param name="table">The table being indexed.</param>
    /// <param name="key">The key.</param>
    /// <param name="destination">The variable receiving the value.</param>
    /// <returns>The emitted instruction.</returns>
    public GetTableInstruction GetTable(Variable table, Variable key, Variable destination)
    {
        var instruction = Emit(new GetTableInstruction(table, key, destination, _block));

        table.AddReadLocation(instruction);
        key.AddReadLocation(instruction);

        destination.Finalize(instruction);

        return instruction;
    }

    /// <summary>
    /// Emits a phi merging <paramref name="candidates"/> into <paramref name="destination"/>.
    /// </summary>
    /// <param name="candidates">The incoming (predecessor, value) candidates.</param>
    /// <param name="destination">The variable receiving the merged value.</param>
    /// <returns>The emitted instruction.</returns>
    public PhiInstruction Phi(List<PhiCandidate> candidates, Variable destination)
    {
        var instruction = Emit(new PhiInstruction(candidates, destination, _block));

        foreach (var candidate in candidates)
        {
            candidate.Value.AddReadLocation(instruction);
        }

        destination.Finalize(instruction);

        return instruction;
    }

    /// <summary>
    /// Emits a return of <paramref name="arguments"/> and terminates the block.
    /// </summary>
    /// <param name="arguments">The values to return.</param>
    /// <param name="usesVariadic">Whether the last argument spreads the variadic values.</param>
    /// <returns>The emitted instruction.</returns>
    public ReturnInstruction Return(List<Variable> arguments, bool usesVariadic)
    {
        var instruction = Emit(new ReturnInstruction(arguments, usesVariadic, _block));

        foreach (var argument in arguments)
        {
            argument.AddReadLocation(instruction);
        }

        _block.Terminate(instruction);

        return instruction;
    }

    /// <summary>
    /// Emits an unconditional jump to <paramref name="target"/> and terminates the block.
    /// </summary>
    /// <param name="target">The block to jump to.</param>
    /// <returns>The emitted instruction.</returns>
    public JumpInstruction Jump(BasicBlock target)
    {
        var instruction = Emit(new JumpInstruction(target, _block));

        _block.Terminate(instruction);

        return instruction;
    }

    /// <summary>
    /// Emits a conditional jump on <paramref name="condition"/> and terminates the block.
    /// </summary>
    /// <param name="condition">The condition variable.</param>
    /// <param name="truthyTarget">The block jumped to when truthy.</param>
    /// <param name="falsyTarget">The block jumped to when falsy.</param>
    /// <returns>The emitted instruction.</returns>
    public JumpIfInstruction JumpIf(Variable condition, BasicBlock truthyTarget, BasicBlock falsyTarget)
    {
        var instruction = Emit(new JumpIfInstruction(condition, truthyTarget, falsyTarget, _block));
        condition.AddReadLocation(instruction);
        _block.Terminate(instruction);

        return instruction;
    }

    /// <summary>
    /// Emits a load of all variadic arguments into <paramref name="destinations"/>.
    /// </summary>
    /// <param name="destinations">The variables receiving the variadic arguments.</param>
    /// <returns>The emitted instruction.</returns>
    public LoadVariadicInstruction LoadVariadic(List<Variable> destinations)
    {
        var instruction = Emit(new LoadVariadicInstruction(destinations, _block));

        foreach (var destination in destinations)
        {
            destination.Finalize(instruction);
        }

        return instruction;
    }

    /// <summary>
    /// Emits <paramref name="destination"/> = argument #<paramref name="index"/>.
    /// </summary>
    /// <param name="index">The argument index.</param>
    /// <param name="destination">The variable receiving it.</param>
    /// <returns>The emitted instruction.</returns>
    public LoadArgumentInstruction LoadArgument(int index, Variable destination)
    {
        var instruction = Emit(new LoadArgumentInstruction(index, destination, _block));
        destination.Finalize(instruction);

        return instruction;
    }

    /// <summary>
    /// Emits a store of <paramref name="source"/> into captured <paramref name="cell"/>.
    /// </summary>
    /// <param name="cell">The captured cell to write.</param>
    /// <param name="source">The value to store.</param>
    /// <returns>The emitted instruction.</returns>
    public SetCellInstruction SetCell(Cell cell, Variable source)
    {
        var instruction = Emit(new SetCellInstruction(cell, source, _block));

        cell.AddReference(instruction);
        source.AddReadLocation(instruction);

        return instruction;
    }

    /// <summary>
    /// Emits <paramref name="destination"/> = load of captured <paramref name="cell"/>.
    /// </summary>
    /// <param name="cell">The captured cell to read.</param>
    /// <param name="destination">The variable receiving its value.</param>
    /// <returns>The emitted instruction.</returns>
    public LoadCellInstruction LoadCell(Cell cell, Variable destination)
    {
        var instruction = Emit(new LoadCellInstruction(cell, destination, _block));

        cell.AddReference(instruction);
        destination.Finalize(instruction);

        return instruction;
    }

    /// <summary>
    /// Emits a generic-for loop header over <paramref name="body"/> with exit <paramref name="exit"/>, binding <paramref name="loopVariables"/>, and terminates the block.
    /// </summary>
    /// <param name="iterator">The iterator function.</param>
    /// <param name="state">The state variable.</param>
    /// <param name="control">The control variable.</param>
    /// <param name="loopVariables">The variables bound per iteration.</param>
    /// <param name="body">The loop body block.</param>
    /// <param name="exit">The block the loop exits to.</param>
    /// <returns>The emitted instruction.</returns>
    public GenericForLoopInstruction GenericForLoop(
        Variable iterator,
        Variable state,
        Variable control,
        List<Variable> loopVariables,
        BasicBlock body,
        BasicBlock exit)
    {
        var instruction = Emit(
            new GenericForLoopInstruction(iterator, state, control, loopVariables, body, exit, _block));

        iterator.AddReadLocation(instruction);
        state.AddReadLocation(instruction);
        control.AddReadLocation(instruction);

        foreach (var variable in loopVariables)
        {
            variable.Finalize(instruction);
        }

        _block.Terminate(instruction);

        return instruction;
    }

    /// <summary>
    /// Emits a numeric-for loop header over <paramref name="body"/> with exit <paramref name="exit"/>, and terminates the block.
    /// </summary>
    /// <param name="counter">The loop counter variable.</param>
    /// <param name="limit">The upper limit variable.</param>
    /// <param name="step">The step variable.</param>
    /// <param name="body">The loop body block.</param>
    /// <param name="exit">The block the loop exits to.</param>
    /// <returns>The emitted instruction.</returns>
    public NumericForLoopInstruction NumericForLoop(
        Variable counter,
        Variable limit,
        Variable step,
        BasicBlock body,
        BasicBlock exit)
    {
        var instruction = Emit(
            new NumericForLoopInstruction(counter, limit, step, body, exit, _block));

        counter.AddReadLocation(instruction);
        limit.AddReadLocation(instruction);
        step.AddReadLocation(instruction);

        _block.Terminate(instruction);

        return instruction;
    }

    /// <summary>
    /// Emits <paramref name="destination"/> = <paramref name="source"/> just before the terminator, without finalizing the destination.
    /// </summary>
    /// <param name="source">The value to copy.</param>
    /// <param name="destination">The local to set.</param>
    /// <returns>The emitted instruction.</returns>
    public SetLocalInstruction RawCopyInstruction(Variable source, Variable destination)
    {
        var instruction = EmitBeforeTerminator().Emit(new SetLocalInstruction(source, destination, _block));
        source.AddReadLocation(instruction);
        return instruction;
    }
}