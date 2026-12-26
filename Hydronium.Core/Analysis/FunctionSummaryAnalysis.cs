using Hydronium.Core.Instructions;

using Slot = Hydronium.Core.Analysis.FunctionSummary.Slot;

namespace Hydronium.Core.Analysis;

/// <summary>
/// Conservative transitive summaries over the live closure tree. Named call graph edges
/// are candidates, not proofs; indirect calls never inherit an estimated target's facts.
/// </summary>
public sealed class FunctionSummaryAnalysis
{
    private static readonly FunctionSummary Unknown = new(Effects.All, true, 0, null, [], [], true, 0);
    private readonly Dictionary<Closure, FunctionSummary> _summaries = new(ReferenceEqualityComparer.Instance);

    internal FunctionSummaryAnalysis(AnalysisContext context)
    {
        var functions = new Dictionary<Closure, Function>(ReferenceEqualityComparer.Instance);
        var pending = new Queue<Closure>();
        pending.Enqueue(context.IR.RootClosure);

        var limit = 0;

        while (pending.TryDequeue(out var closure))
        {
            if (functions.ContainsKey(closure) || closure.IsTornDown)
            {
                continue;
            }

            var function = new Function(context, closure);
            functions.Add(closure, function);

            foreach (var nested in closure.NestedClosures)
            {
                pending.Enqueue(nested);
            }

            // Clones can be missing from the lexical index but still write a shared cell.
            foreach (var load in function.Facts.Instructions.OfType<LoadClosureInstruction>())
            {
                pending.Enqueue(load.Value);
            }

            // Any acyclic forwarding chain contributes at most one explicit prefix
            // per closure. Beyond that bound a growing recursive tail can be open.
            limit += function.Returns.Select(ret => ret.Arguments.Count).DefaultIfEmpty().Max();
        }

        Link(context.CallGraph, functions);

        foreach (var function in functions.Values)
        {
            function.Initialize(context);
        }

        // The reverse-edge worklist solves all SCCs together. A change can only add
        // effects, widen the arity interval, add tags or lose a must-origin. Prefixes
        // are bounded even for `return v, f()`; no iteration cutoff or recursive Get.
        var work = new Queue<Function>(functions.Values);
        var queued = new HashSet<Function>(functions.Values);

        while (work.TryDequeue(out var function))
        {
            queued.Remove(function);

            if (!function.Update(limit))
            {
                continue;
            }

            foreach (var caller in function.Callers)
            {
                if (queued.Add(caller))
                {
                    work.Enqueue(caller);
                }
            }
        }

        foreach (var (closure, function) in functions)
        {
            _summaries.Add(closure, function.Freeze());
        }
    }

    /// <summary>
    /// Returns the cached summary, or conservative unknown facts outside this program.
    /// </summary>
    public FunctionSummary Get(Closure closure)
    {
        return _summaries.GetValueOrDefault(closure, Unknown);
    }

    private static void Link(CallGraphAnalysis graph, Dictionary<Closure, Function> functions)
    {
        // Scan actual instructions rather than assuming that a cell's reference list
        // is exhaustive. Even a single store can leave a cell initially nil.
        var stores = new Dictionary<Cell, List<Instruction?>>(ReferenceEqualityComparer.Instance);

        foreach (var function in functions.Values)
        {
            foreach (var store in function.Facts.Instructions.OfType<SetCellInstruction>())
            {
                if (!stores.TryGetValue(store.Cell, out var roots))
                {
                    stores.Add(store.Cell, roots = []);
                }

                roots.Add(function.Root(store.Value));
            }
        }

        foreach (var site in graph.CallSites)
        {
            if (!site.IsResolved || site.Callee is null || site.Instruction is not CallInstruction call
                || !functions.TryGetValue(site.Caller, out var caller)
                || !functions.TryGetValue(site.Callee, out var target))
            {
                continue;
            }

            bool Matches(Instruction? root)
            {
                return root is LoadClosureInstruction load && ReferenceEquals(load.Value, site.Callee);
            }

            var root = caller.Root(call.Callee);

            if (root is LoadCellInstruction cell)
            {
                if (!functions.ContainsKey(cell.Cell.DeclaringClosure)
                    || !stores.TryGetValue(cell.Cell, out var roots) || !roots.Exists(Matches)
                    || roots.Exists(source => source is not LoadNilInstruction && !Matches(source)))
                {
                    continue;
                }

                caller.Effects |= Effects.Throw;
            }
            else if (!Matches(root))
            {
                continue;
            }

            caller.Targets.Add(call, target);
            target.Callers.Add(caller);
        }
    }

    private sealed class Function(AnalysisContext context, Closure closure)
    {
        public readonly DefUseAnalysis Facts = context.GetDefUse(closure);
        public readonly ReturnInstruction[] Returns = [.. context.GetDefUse(closure).Instructions.OfType<ReturnInstruction>()];
        public readonly Dictionary<CallInstruction, Function> Targets = [];
        public readonly HashSet<Function> Callers = [];
        public Effects Effects;

        private readonly HashSet<int> _escaping = [];
        private readonly Dictionary<Variable, Slot> _values = [];
        private readonly List<Instruction> _forwarders = [];
        private bool _mutates;
        private Results? _results;

        public Instruction? Root(Variable value)
        {
            var instruction = Facts.Definition(value);

            while (instruction is SetLocalInstruction copy)
            {
                instruction = Facts.Definition(copy.Source);
            }

            return instruction;
        }

        public void Initialize(AnalysisContext analysis)
        {
            var effects = analysis.GetEffects(closure);
            var types = analysis.GetTypes(closure);
            var escapes = analysis.GetEscapes(closure);

            foreach (var instruction in Facts.Instructions)
            {
                var direct = instruction is CallInstruction call && Targets.ContainsKey(call);

                if (direct)
                {
                    Effects |= Effects.Call | Effects.InvokeUserCode;
                }
                else
                {
                    var local = effects.Get(instruction);
                    Effects |= local;

                    // A cell store writes the binding, not the object bound to it.
                    _mutates |= instruction is not SetCellInstruction && (local & Effects.WriteMemory) != 0;
                }

                if (instruction is LoadArgumentInstruction arg
                    && (escapes.GetReasons(arg.Destination) & ~EscapeReason.External) != 0)
                {
                    // Parameters already come from outside. Only a flow out of this
                    // invocation counts, not the External bit for incoming values.
                    _escaping.Add(arg.Index);
                }

                var forwards = direct || instruction is SetLocalInstruction or PhiInstruction;

                if (forwards)
                {
                    _forwarders.Add(instruction);
                }

                foreach (var value in Facts.Definitions(instruction))
                {
                    // Luau can reuse a closure; a closure load alone is not freshness.
                    var fresh = instruction is NewTableInstruction || analysis.TrustBuiltins
                        && instruction is FastCallInstruction { BuiltIn: BuiltIn.TableCreate } && escapes.IsAllocation(value);
                    int? parameter = instruction is LoadArgumentInstruction load ? load.Index : null;
                    _values.Add(value, types.MayCoerceCounter(value) ? Slot.Unknown
                        : forwards ? default : new Slot(types.Get(value), parameter, fresh));
                }
            }
        }

        private Slot Value(Variable value)
        {
            return _values.GetValueOrDefault(value, Slot.Unknown);
        }

        private Slot CallResult(CallInstruction call, int index)
        {
            var slot = Targets[call]._results?.Get(index) ?? default;

            return slot.Argument is not int parameter
                ? slot
                : (uint)parameter < (uint)call.Arguments.Count
                    ? Value(call.Arguments[parameter])
                    : call.UsesVariadic ? Slot.Unknown : Slot.Nil;
        }

        private void PropagateValues()
        {
            var work = new Queue<Instruction>(_forwarders);
            var pending = new HashSet<Instruction>(_forwarders);

            while (work.TryDequeue(out var instruction))
            {
                pending.Remove(instruction);

                var definitions = Facts.Definitions(instruction);

                for (var index = 0; index < definitions.Count; index++)
                {
                    var value = definitions[index];
                    var previous = _values[value];
                    var next = previous;

                    if (instruction is CallInstruction call)
                    {
                        next = next.Join(CallResult(call, index));
                    }
                    else
                    {
                        foreach (var operand in Facts.Operands(instruction))
                        {
                            next = next.Join(Value(operand));
                        }
                    }

                    if (next == previous)
                    {
                        continue;
                    }

                    _values[value] = next;

                    foreach (var use in Facts.Uses(value))
                    {
                        if ((use.Instruction is SetLocalInstruction or PhiInstruction
                            || use.Instruction is CallInstruction consumer && Targets.ContainsKey(consumer))
                            && pending.Add(use.Instruction))
                        {
                            work.Enqueue(use.Instruction);
                        }
                    }
                }
            }
        }

        public bool Update(int limit)
        {
            var before = (Effects, _mutates);

            foreach (var target in Targets.Values)
            {
                Effects |= target.Effects;
                _mutates |= target._mutates;
            }

            PropagateValues();

            var changed = before != (Effects, _mutates);

            foreach (var ret in Returns)
            {
                var count = ret.Arguments.Count;
                var producer = Facts.SpreadProducer(ret) as CallInstruction;
                Results? tail = null;

                if (producer is not null && Targets.TryGetValue(producer, out var target))
                {
                    tail = target._results;

                    if (tail is null)
                    {
                        // Bottom, not unknown: the recursive component may not yet
                        // have visited a single normally returning base case.
                        continue;
                    }
                }

                var length = (long)count + (tail?.Slots.Length ?? 0);
                var open = length > limit || ret.UsesVariadic && (tail is null || tail.Open);
                var slots = new Slot[Math.Min(length, limit)];

                for (var i = 0; i < slots.Length; i++)
                {
                    slots[i] = i < count
                        ? Value(ret.Arguments[i])
                        : producer is not null ? CallResult(producer, i - count) : Slot.Unknown;
                }

                var minimum = (int)Math.Min(limit, (long)count + (tail?.Minimum ?? 0));

                if (_results is null)
                {
                    _results = new Results(minimum, open, slots);
                    changed = true;
                }
                else
                {
                    changed |= _results.Join(new Results(minimum, open, slots));
                }
            }

            return changed;
        }

        public FunctionSummary Freeze()
        {
            var results = _results ?? new Results(0, true, []);
            var slots = Array.ConvertAll(
                results.Slots,
                static slot => slot.Types == RuntimeTypes.None ? Slot.Unknown : slot);

            return new FunctionSummary(
                Effects,
                closure.VariadicArgumentPresent,
                results.Minimum,
                results.Open ? null : slots.Length,
                slots,
                _escaping,
                _mutates,
                closure.ArgumentCount);
        }
    }

    private sealed class Results(int minimum, bool open, Slot[] slots)
    {
        public int Minimum = minimum;
        public bool Open = open;
        public Slot[] Slots = slots;

        public Slot Get(int index)
        {
            return index < Slots.Length ? Slots[index] : Open ? Slot.Unknown : Slot.Nil;
        }

        public bool Join(Results other)
        {
            var changed = other.Minimum < Minimum || other.Open && !Open;
            var length = Math.Max(Slots.Length, other.Slots.Length);

            if (Slots.Length < length)
            {
                var old = Slots.Length;
                Array.Resize(ref Slots, length);
                Array.Fill(Slots, Open ? Slot.Unknown : Slot.Nil, old, length - old);
                changed = true;
            }

            for (var i = 0; i < length; i++)
            {
                var next = Slots[i].Join(other.Get(i));
                changed |= next != Slots[i];
                Slots[i] = next;
            }

            Minimum = Math.Min(Minimum, other.Minimum);
            Open |= other.Open;
            return changed;
        }
    }
}