using System.Collections.ObjectModel;
using System.Data;
using System.Diagnostics;
using System.Runtime.CompilerServices;

using Hydronium.Core;
using Hydronium.Core.Instructions;

namespace Hydronium.Core;

/// Three kinds: block-scoped (never escapes its block), block-shared (never
/// escapes its closure), and upvalues shared across closures. Upvalues go against
/// SSA principles, so they are only tracked through reads.

/// <summary>
/// An SSA variable: named, written exactly once, and tracked with its read locations.
/// </summary>
public sealed class Variable(string name) : IReadLocations<Variable>, IWriteLocation
{
    /// <summary>
    /// The variable's source-level name.
    /// </summary>
    public string Name = name;

    /// <summary>
    /// Whether a write location has been assigned to this variable yet.
    /// </summary>
    public bool IsFinalized => _writeLocation is not null;

    private readonly List<Instruction> _readLocations = [];
    private Instruction? _writeLocation = null; // We will always set it.

    /// <inheritdoc/>
    public Variable AddReadLocation(Instruction instruction, string _ = "")
    {
        if (!_readLocations.Contains(instruction))
        {
            _readLocations.Add(instruction);
        }

        return this;
    }

    /// <inheritdoc/>
    public Variable RemoveReadLocation(Instruction instruction)
    {
        _readLocations.Remove(instruction);
        return this;
    }

    /// <inheritdoc/>
    public ReadOnlyCollection<Instruction> GetReadLocations()
    {
        return _readLocations.AsReadOnly();
    }

    /// <summary>
    /// The instruction that defines this variable. Throws if not finalized yet.
    /// </summary>
    /// <returns>The instruction that defines this variable.</returns>
    public Instruction GetWriteLocation()
    {
        return _writeLocation ?? throw new UnreachableException("The write location has not been defined yet.");
    }

    /// <summary>
    /// Follows copy and phi chains to the variable that actually holds the value.
    /// </summary>
    /// <param name="visiting">Scratch set of variables currently being resolved (cycle guard).</param>
    /// <param name="settled">Memo of already-resolved variables.</param>
    /// <returns>The variable that actually holds the value.</returns>
    public Variable GetCanonicalVariable(HashSet<Variable>? visiting = null, HashSet<Variable>? settled = null)
    {
        visiting ??= [];
        settled ??= [];

        // If we've already completely resolved this variable in a past branch, return it immediately.
        if (settled.Contains(this))
        {
            return this;
        }

        if (!visiting.Add(this))
        {
            return this;
        }

        try
        {
            if (!IsFinalized)
            {
                settled.Add(this);
                return this;
            }

            var writeLocation = GetWriteLocation();

            if (writeLocation is SetLocalInstruction setLocal)
            {
                var canonicalVariable = setLocal.Source.GetCanonicalVariable(visiting, settled);
                settled.Add(this);
                return canonicalVariable;
            }

            if (writeLocation is PhiInstruction phi)
            {
                Variable? inner = null;

                foreach (var candidate in phi.Candidates)
                {
                    var canonicalVariable = candidate.Value.GetCanonicalVariable(visiting, settled);

                    if (canonicalVariable == this)
                    {
                        continue;
                    }

                    if (inner is null)
                    {
                        inner = canonicalVariable;
                    }
                    else if (inner != canonicalVariable)
                    {
                        settled.Add(this);
                        return this;
                    }
                }

                var result = inner ?? this;
                settled.Add(this);
                return result;
            }

            settled.Add(this);
            return this;
        }
        finally
        {
            visiting.Remove(this);
        }
    }

    /// <summary>
    /// The write location reached by following <see cref="SetLocalInstruction"/> copies to the root.
    /// </summary>
    /// <returns>The write location reached by following copies to the root.</returns>
    public Instruction GetRootWriteLocation()
    {
        var write = GetWriteLocation();

        return write is SetLocalInstruction setLocal ? setLocal.Source.GetRootWriteLocation() : write;
    }

    /// <summary>
    /// Points this variable's definition at <paramref name="newInstruction"/>. Throws if not finalized.
    /// </summary>
    /// <param name="newInstruction">The instruction to record as the new write location.</param>
    /// <returns>This variable, for chaining.</returns>
    public Variable ReplaceWriteLocation(Instruction newInstruction)
    {
        if (_writeLocation is null)
        {
            throw new InvalidOperationException("Write location wasn't set for Variable. Use 'Finalize' instead.");
        }

        // if (_writeLocation is null)
        // {
        //     throw new InvalidOperationException("Cannot replace a write location that hasn't been set yet.");
        // }
        _writeLocation = newInstruction;
        return this;
    }

    /// <summary>
    /// Drops the current write location, leaving the variable unfinalized again.
    /// </summary>
    /// <returns>This variable, for chaining.</returns>
    public Variable ClearWriteLocation()
    {
        _writeLocation = null;
        return this;
    }

    // This is a simple check, unlike the constant fold pass' one, which recursively checks children !
    /// <summary>
    /// Evaluates the constant truthiness of this variable's definition, if it is a compile-time constant.
    /// </summary>
    /// <param name="successfullyEvaluated">Output: whether truthiness could be determined.</param>
    /// <returns>Whether the variable's definition is truthy.</returns>
    public bool IsTruthy(out bool successfullyEvaluated)
    {
        successfullyEvaluated = true;

        if (_writeLocation is NewTableInstruction) // Only instruction that is not IConstantInstruction that guarentees a truthy destination
        {
            return true;
        }

        if (_writeLocation is IConstantInstruction loadConstant)
        {
            var value = loadConstant.Value;

            return value is not null && value is not false;
        }

        successfullyEvaluated = false;
        return false;
    }

    // Helper function to set _writeLocation in Emit handlers
    // This CANNOT get called twice, due to how SSA treats variables (single definition point)
    /// <summary>
    /// Assigns the single write location of this variable. May only be called once.
    /// </summary>
    /// <param name="writeLocation">The instruction that defines this variable.</param>
    /// <returns>This variable, for chaining.</returns>
    public Variable Finalize(Instruction writeLocation)
    {
        if (_writeLocation is not null)
        {
            throw new InvalidOperationException("Cannot finalize an already finalized instruction.");
        }

        _writeLocation = writeLocation;
        return this;
    }
}

/// <summary>
/// Creates the named variables and cells of one closure, chained to the parent scope.
/// </summary>
public class VariableEmitter(Closure closure, VariableEmitter? parent = null)
{
    private readonly Closure _closure = closure;
    private readonly Dictionary<string, Variable> _variablesLookup = [];
    private readonly Dictionary<string, Variable?> _shadowedOuter = [];
    private readonly Dictionary<string, Cell> _cellsLookup = [];

    /// <summary>
    /// The enclosing scope this emitter chains to, if any.
    /// </summary>
    public VariableEmitter? Parent { get; } = parent;

    /// <summary>
    /// Creates a new variable with the given source name in this scope.
    /// </summary>
    /// <param name="name">The variable's source-level name.</param>
    /// <returns>The new variable.</returns>
    public Variable Create(string name)
    {
        var variable = new Variable(name);
        _variablesLookup[name] = variable;

        return variable;
    }

    /// <summary>
    /// Declares a new source-level local variable in this scope, recording any
    /// pre-shadow binding in the same scope so outer branch/loop merges keep
    /// referencing the enclosing variable instead of the shadow.
    /// </summary>
    /// <param name="name">The variable's source-level name.</param>
    /// <returns>The new variable.</returns>
    public Variable DeclareLocal(string name)
    {
        if (!_shadowedOuter.ContainsKey(name))
        {
            if (_variablesLookup.TryGetValue(name, out var previous))
            {
                _shadowedOuter[name] = previous;
            }
            else if (Parent?.IsLocalVariable(name) == true)
            {
                _shadowedOuter[name] = null;
            }
        }

        var variable = new Variable(name);
        _variablesLookup[name] = variable;

        return variable;
    }

    /// <summary>
    /// Resolves the value of <paramref name="name"/> belonging to <paramref name="outerScope"/>
    /// (or an enclosing scope), skipping any shadowed <c>local</c> declarations made in
    /// child scopes between this emitter and <paramref name="outerScope"/>.
    /// </summary>
    /// <param name="name">The source-level name to look up.</param>
    /// <param name="outerScope">The scope of the enclosing construct performing the merge.</param>
    /// <returns>The variable bound to the enclosing local.</returns>
    public Variable UseInOuterScope(string name, VariableEmitter outerScope)
    {
        for (var scope = this; scope is not null && scope != outerScope; scope = scope.Parent)
        {
            if (scope._shadowedOuter.TryGetValue(name, out var preShadow))
            {
                if (preShadow is not null)
                {
                    return preShadow;
                }

                continue;
            }

            if (scope._variablesLookup.TryGetValue(name, out var variable))
            {
                return variable;
            }
        }

        return outerScope.Use(name, out _, out _);
    }

    /// <summary>
    /// Creates a new captured-local cell declared by <paramref name="declaringClosure"/>.
    /// </summary>
    /// <param name="name">The cell's source-level name.</param>
    /// <param name="declaringClosure">The closure declaring the cell.</param>
    /// <returns>The new cell.</returns>
    public Cell CreateCell(string name, Closure declaringClosure)
    {
        var cell = new Cell(name, declaringClosure);
        _cellsLookup[name] = cell;
        return cell;
    }

    /// <summary>
    /// The captured cell named <paramref name="name"/> visible from this scope, or null if a local shadows it or none exists.
    /// </summary>
    /// <param name="name">The name to look up.</param>
    /// <returns>The visible cell, or null if a local shadows it or none exists.</returns>
    public Cell? UseCell(string name)
    {
        if (_cellsLookup.TryGetValue(name, out var cell))
        {
            return cell;
        }

        // Shadowed by a local variable in the current closure.
        return _variablesLookup.ContainsKey(name) ? null : (Parent?.UseCell(name));
    }

    /// <summary>
    /// Gets a local <see cref="Variable"/> by name, searching this scope and its parents.
    /// </summary>
    /// <param name="name">The source-level name to look up.</param>
    /// <param name="isUpvalue">Output: true when the variable comes from another <see cref="Closure"/>.</param>
    /// <param name="closure">Output: the closure the variable is defined in.</param>
    /// <returns>The variable bound to <paramref name="name"/>.</returns>
    public Variable Use(string name, out bool isUpvalue, out Closure closure)
    {
        if (_cellsLookup.ContainsKey(name))
        {
            throw new InvalidOperationException("Cannot use a cell as a variable.");
        }

        if (_variablesLookup.TryGetValue(name, out var variable))
        {
            isUpvalue = false;
            closure = _closure;
            return variable;
        }

        if (Parent is not null)
        {
            var result = Parent.Use(name, out _, out closure);
            isUpvalue = closure != _closure;
            return result;
        }

        throw new UnreachableException(
            "Loretta reported that the identifier was a local variable, but it doesn't appear to be one.");
    }


    // Flattens every binding visible from this scope right now into a parentless,
    // frozen emitter, so later rebinding in enclosing scopes can't leak in.
    /// <summary>
    /// Copies this scope chain so the copy can be modified without affecting the original.
    /// </summary>
    /// <returns>A parentless, frozen copy of this scope chain.</returns>
    public VariableEmitter Snapshot()
    {
        var chain = new Stack<VariableEmitter>();

        for (var s = this; s is not null; s = s.Parent)
        {
            chain.Push(s);
        }

        var snapshot = new VariableEmitter(_closure, parent: null);

        while (chain.TryPop(out var scope)) // outermost first, so inner scopes shadow
        {
            foreach (var (name, variable) in scope._variablesLookup)
            {
                if (scope._shadowedOuter.TryGetValue(name, out var preShadow)
                    && (preShadow is not null || snapshot._variablesLookup.ContainsKey(name)))
                {
                    var outer = preShadow ?? snapshot._variablesLookup[name];
                    snapshot._shadowedOuter.TryAdd(name, outer);
                }

                snapshot._variablesLookup[name] = variable;
                snapshot._cellsLookup.Remove(name);
            }

            foreach (var (name, cell) in scope._cellsLookup)
            {
                snapshot._cellsLookup[name] = cell;
                snapshot._variablesLookup.Remove(name);
            }
        }

        return snapshot;
    }

    /// <summary>
    /// Rebinds <paramref name="name"/> to <paramref name="variable"/> in this scope.
    /// </summary>
    /// <param name="name">The name to rebind.</param>
    /// <param name="variable">The variable to bind it to.</param>
    public void Rebind(string name, Variable variable)
    {
        _variablesLookup[name] = variable;
    }


    /// <summary>
    /// Whether <paramref name="name"/> is defined as a local or cell in this scope or any enclosing one.
    /// </summary>
    /// <param name="name">The name to test.</param>
    /// <returns>Whether <paramref name="name"/> is a local or cell in this scope or any enclosing one.</returns>
    public bool IsLocalVariable(string name)
    {
        return IsDefinedInCurrentScope(name) || Parent is not null && Parent.IsLocalVariable(name);
    }

    /// <summary>
    /// Whether <paramref name="name"/> is defined in this scope alone (not counting parents).
    /// </summary>
    /// <param name="name">The name to test.</param>
    /// <returns>Whether <paramref name="name"/> is defined in this scope alone.</returns>
    public bool IsDefinedInCurrentScope(string name)
    {
        return _variablesLookup.ContainsKey(name) || _cellsLookup.ContainsKey(name);
    }
}