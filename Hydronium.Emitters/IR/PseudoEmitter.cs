using Hydronium.Core;
using Hydronium.Core.Instructions;

namespace Hydronium.Emitters.IR;


/// <summary>
/// Emits a pseudo-Lua dump of the IR, for debugging.
/// </summary>
public sealed class PseudoEmitter : IEmitter<Closure>
{
    private readonly PseudoWriter _w = new();
    private readonly Queue<Closure> _closureQueue = new();
    private readonly HashSet<Closure> _seenClosures = [];

    /// <summary>
    /// Emits the whole program rooted at <paramref name="root"/>.
    /// </summary>
    /// <param name="root">The root closure to emit.</param>
    /// <returns>The pseudo-Lua text.</returns>
    public string Emit(Closure root)
    {
        _w.Clear();
        _closureQueue.Clear();
        _seenClosures.Clear();

        Enqueue(root);

        // Nested closures are discovered while emitting; a queue avoids recursion
        // and each closure is emitted exactly once, even if loaded several times.
        while (_closureQueue.TryDequeue(out var closure))
        {
            EmitClosure(closure);
        }

        return _w.ToString();
    }

    private void Enqueue(Closure closure)
    {
        if (_seenClosures.Add(closure))
        {
            _closureQueue.Enqueue(closure);
        }
    }

    private void EmitClosure(Closure closure)
    {
        var blocks = CollectBlocks(closure, out _);

        using (_w.WriteClosure(closure, blocks, null))
        {
            for (int i = 0; i < blocks.Count; i++)
            {
                var block = blocks[i];

                using (_w.WriteBlock(block))
                {
                    foreach (var instruction in block.Instructions)
                    {
                        EmitInstruction(instruction);
                    }
                }
            }
        }
    }

    // Reachable blocks in BFS order from the entry, followed by any leftover
    // blocks of the closure so nothing is silently dropped from the dump.
    private static List<BasicBlock> CollectBlocks(Closure closure, out int reachableCount)
    {
        var members = new HashSet<BasicBlock>(closure.Blocks);
        var seen = new HashSet<BasicBlock>();
        var order = new List<BasicBlock>();
        var queue = new Queue<BasicBlock>();
        queue.Enqueue(closure.AssociatedBlock);

        while (queue.TryDequeue(out var block))
        {
            if (!members.Contains(block) || !seen.Add(block))
            {
                continue;
            }

            order.Add(block);

            foreach (var successor in block.Successors)
            {
                queue.Enqueue(successor);
            }
        }

        reachableCount = order.Count;

        foreach (var block in closure.Blocks)
        {
            if (seen.Add(block))
            {
                order.Add(block);
            }
        }

        return order;
    }

    private void EmitInstruction(Instruction instruction)
    {
        switch (instruction)
        {
            case LoadNilInstruction x:
                _w.WriteLoadNil(x.Destination);
                break;

            case LoadStringInstruction x:
                _w.WriteLoadString(x.Value, x.Destination);
                break;

            case LoadNumberInstruction x:
                _w.WriteLoadNumber(x.Value, x.Destination);
                break;

            case LoadIntegerInstruction x:
                _w.WriteLoadInteger(x.Value, x.Destination);
                break;

            case LoadBooleanInstruction x:
                _w.WriteLoadBoolean(x.Value, x.Destination);
                break;

            case LoadClosureInstruction x:
                Enqueue(x.Value);
                _w.WriteLoadClosure(x.Value, x.Destination);
                break;

            case GetGlobalInstruction x:
                _w.WriteGetGlobal(x.Global, x.Destination);
                break;

            case SetGlobalInstruction x:
                _w.WriteSetGlobal(x.Source, x.Global);
                break;

            case GetTableInstruction x:
                _w.WriteGetTable(x.Table, x.Key, x.Destination);
                break;

            case SetTableInstruction x:
                _w.WriteSetTable(x.Table, x.Key, x.Value);
                break;

            case SetLocalInstruction x:
                _w.WriteSetLocal(x.Source, x.Destination);
                break;

            case NewTableInstruction x:
                _w.WriteNewTable(x.Destination, x.Size);
                break;

            case AppendListInstruction x:
                _w.WriteAppendList(x.Table, x.Sources);
                break;

            case AppendListVariadicInstruction x:
                _w.WriteAppendListVariadic(x.Table);
                break;

            case LoadCellInstruction x:
                _w.WriteLoadCell(x.Cell, x.Destination);
                break;

            case SetCellInstruction x:
                _w.WriteSetCell(x.Cell, x.Value);
                break;

            case UnaryInstruction x:
                _w.WriteUnary(x.Operand, x.Operator, x.Destination);
                break;

            case BinaryInstruction x:
                _w.WriteBinary(x.Left, x.Right, x.Operator, x.Destination);
                break;

            case CallInstruction x:
                _w.WriteCall(x.Callee, x.Arguments, x.Destinations, x.UsesVariadic, x.SetsVariadic);
                break;

            case FastCallInstruction x:
                _w.WriteFastCall(x.BuiltIn, x.Arguments, x.Destinations, x.UsesVariadic, x.SetsVariadic);
                break;

            case NameCallInstruction x:
                _w.WriteNameCall(x.Userdata, x.Method, x.Arguments, x.Destinations, x.UsesVariadic, x.SetsVariadic);
                break;

            case LoadArgumentInstruction x:
                _w.WriteLoadArgument(x.Index, x.Destination);
                break;

            case LoadVariadicInstruction x:
                _w.WriteLoadVariadic(x.Destinations);
                break;

            case PhiInstruction x:
                _w.WritePhi(x.Candidates, x.Destination);
                break;

            case ReturnInstruction x:
                _w.WriteReturn(x.Arguments, x.UsesVariadic);
                break;

            case JumpInstruction x:
                _w.WriteJump(x.Target);
                break;

            case JumpIfInstruction x:
                _w.WriteJumpIf(x.Condition, x.TruthyTarget, x.FalsyTarget);
                break;

            case GenericForLoopInstruction x:
                _w.WriteGenericForLoop(x.Iterator, x.State, x.Control, x.LoopVariables, x.Body, x.Exit);
                break;

            case NumericForLoopInstruction x:
                _w.WriteNumericForLoop(x.Counter, x.Limit, x.Step, x.Body, x.Exit);
                break;

            default:
                _w.WriteUnknown(instruction);
                break;
        }
    }
}