using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;

using Hydronium.Core.Instructions;

using Loretta.CodeAnalysis.Lua;

namespace Hydronium.Core;

/// <summary>
/// A function in the IR: its entry block, its blocks, and the closures nested in it.
/// </summary>
public sealed class Closure : IReadLocations<Closure>, IMappedToNode
{
    /// <summary>
    /// Number of declared parameters.
    /// </summary>
    public int ArgumentCount;

    /// <summary>
    /// Whether the closure accepts variadic arguments (...).
    /// </summary>
    public bool VariadicArgumentPresent;

    /// <summary>
    /// The entry block of this closure.
    /// </summary>
    public BasicBlock AssociatedBlock; // entry block

    /// <summary>
    /// Closures defined inside this one.
    /// </summary>
    public HashSet<Closure> NestedClosures;

    /// <summary>
    /// Cells captured from enclosing scopes.
    /// </summary>
    public HashSet<Cell> Upvalues;

    /// <summary>
    /// Names of enclosing locals captured by this closure.
    /// </summary>
    public HashSet<string> CapturedLocalNames;

    /// <summary>
    /// All blocks belonging to this closure.
    /// </summary>
    public HashSet<BasicBlock> Blocks;

    // Should only have one read location during compilation.
    // During optimization (notably via kst folding), cloning of LoadClosureInstruction may occur,
    // temporarily resulting in multiple Closure reads, corrected after the fact.
    private readonly List<Instruction> _readLocations;

    /// <summary>
    /// Whether nothing references this closure anymore.
    /// </summary>
    public bool IsOrphaned => _readLocations.Count is 0;

    /// <summary>
    /// Whether this closure has been torn down.
    /// </summary>
    public bool IsTornDown = false;

    /// <inheritdoc/>
    public LuaSyntaxNode? Node { get; internal set; }

    // Shared with every block and instruction of the lowering that created this closure,
    // so that elements created later still see the node being lowered.
    internal SyntaxNodeCursor? NodeCursor { get; }

    /// <summary>
    /// Creates a closure with the given parameter shape and parent scope.
    /// </summary>
    /// <param name="argumentCount">The number of declared parameters.</param>
    /// <param name="variadicArgumentPresent">Whether the closure takes variadic arguments (...).</param>
    /// <param name="parent">The enclosing variable scope, if any.</param>
    public Closure(int argumentCount, bool variadicArgumentPresent, VariableEmitter? parent)
        : this(argumentCount, variadicArgumentPresent, parent, null)
    {
    }

    /// <summary>
    /// Creates a closure that records the syntax nodes being lowered through <paramref name="nodeCursor"/>.
    /// </summary>
    /// <param name="argumentCount">The number of declared parameters.</param>
    /// <param name="variadicArgumentPresent">Whether the closure takes variadic arguments (...).</param>
    /// <param name="parent">The enclosing variable scope, if any.</param>
    /// <param name="nodeCursor">The cursor of the lowering that creates this closure, if any.</param>
    internal Closure(
        int argumentCount,
        bool variadicArgumentPresent,
        VariableEmitter? parent,
        SyntaxNodeCursor? nodeCursor)
    {
        ArgumentCount = argumentCount;
        VariadicArgumentPresent = variadicArgumentPresent;

        NestedClosures = [];
        Upvalues = [];
        CapturedLocalNames = [];
        Blocks = [];
        _readLocations = [];

        NodeCursor = nodeCursor;

        var variableEmitter = new VariableEmitter(this, parent);
        AssociatedBlock = new(this, variableEmitter);
    }

    /// <inheritdoc/>
    public Closure AddReadLocation(Instruction instruction, [CallerMemberName] string callerMemberName = "")
    {
        if (_readLocations.Count != 0 && callerMemberName == "LoadClosure") // cf. LoadClosure in Emitter
        {
            throw new ArgumentException("The closure is already read, can only be read once at compilation stage.");
        }

        _readLocations.Add(instruction);
        return this;
    }

    /// <summary>
    /// Whether this closure is small enough to inline at a call site: at most <paramref name="threshold"/> instructions and no variadic use.
    /// </summary>
    /// <param name="threshold">The maximum instruction count allowed.</param>
    /// <returns>Whether the closure is small enough to inline at a call site.</returns>
    public bool CanInline(int threshold = 25)
    {
        int instructionCount = 0;
        bool usesVariadic = false;

        foreach (var instruction in GetAllInstructions())
        {
            instructionCount++;

            if (instruction is LoadVariadicInstruction)
            {
                usesVariadic = true;
            }
        }

        return (!VariadicArgumentPresent || !usesVariadic) && instructionCount <= threshold;
    }

    /// <summary>
    /// Adds <paramref name="block"/> to this closure. Throws if already registered.
    /// </summary>
    /// <param name="block">The block to add to this closure.</param>
    public void RegisterBlock(BasicBlock block)
    {
        if (Blocks.Contains(block))
        {
            throw new InvalidOperationException("Block is already registered.");
        }

        Blocks.Add(block);
    }

    /// <summary>
    /// Removes <paramref name="block"/> from this closure. Throws if not registered.
    /// </summary>
    /// <param name="block">The block to remove from this closure.</param>
    public void UnregisterBlock(BasicBlock block)
    {
        if (!Blocks.Contains(block))
        {
            throw new InvalidOperationException("Block is not registered.");
        }

        Blocks.Remove(block);
    }

    /// <summary>
    /// Every cell read or written by this closure, including in nested closures.
    /// </summary>
    /// <returns>Every cell read or written by this closure, nested closures included.</returns>
    public IEnumerable<Cell> GetAllCells()
    {
        foreach (var instruction in GetAllInstructions())
        {
            switch (instruction)
            {
                case LoadCellInstruction loadCellInstruction:
                    yield return loadCellInstruction.Cell;
                    break;

                case SetCellInstruction setCellInstruction:
                    yield return setCellInstruction.Cell;
                    break;

                case LoadClosureInstruction loadClosureInstruction:
                    foreach (var cell in loadClosureInstruction.Value.GetAllCells())
                    {
                        yield return cell;
                    }

                    break;
            }
        }
    }

    /// <summary>
    /// Every instruction of every block of this closure.
    /// </summary>
    /// <returns>Every instruction of every block of this closure.</returns>
    public IEnumerable<Instruction> GetAllInstructions()
    {
        foreach (var block in Blocks)
        {
            foreach (var instruction in block.Instructions)
            {
                yield return instruction;
            }
        }
    }

    /// <summary>
    /// Replaces every use of <paramref name="old"/> with <paramref name="new"/> in this closure.
    /// </summary>
    /// <param name="old">The variable to replace.</param>
    /// <param name="new">Its replacement.</param>
    public void PatchVariables(Variable old, Variable @new)
    {
        foreach (var block in Blocks)
        {
            foreach (var instruction in block.Instructions)
            {
                instruction.PatchOperands(old, @new);
            }
        }
    }

    /// <inheritdoc/>
    public Closure RemoveReadLocation(Instruction instruction)
    {
        if (!_readLocations.Contains(instruction))
        {
            throw new ArgumentException("The closure isn't read at this location.");
        }

        _readLocations.Remove(instruction);
        return this;
    }

    /// <inheritdoc/>
    public ReadOnlyCollection<Instruction> GetReadLocations()
    {
        return _readLocations.AsReadOnly();
    }

    /// <summary>
    /// Drops phi candidates whose predecessor edge no longer exists, in every block.
    /// </summary>
    public void PruneStalePhiCandidates()
    {
        foreach (var block in Blocks)
        {
            block.PruneStalePhiCandidates();
        }
    }

    /// <summary>
    /// Retargets every terminator reference to <paramref name="old"/> at <paramref name="destination"/>.
    /// </summary>
    /// <param name="old">The block reference to replace.</param>
    /// <param name="destination">Its replacement.</param>
    public void RedirectBlockReferences(BasicBlock old, BasicBlock destination)
    {
        foreach (var block in Blocks)
        {
            if (block == old)
            {
                continue;
            }

            foreach (var instruction in block.Instructions)
            {
                block.RedirectInstruction(instruction, old, destination);
            }

            if (block.Terminator is not null)
            {
                block.RedirectInstruction((Instruction)block.Terminator, old, destination);
            }
        }
    }

    // We do NOT wish to implement IComparable.
    // We only do this so that the ConstantFolder can evaluate:
    // leftValue.Equals(rightValue)
    /// <inheritdoc/>
    public override bool Equals(object? obj)
    {
        return obj is Closure && obj.GetHashCode() == this.GetHashCode();
    }

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        return HashCode.Combine(ArgumentCount, VariadicArgumentPresent, Upvalues, AssociatedBlock);
    }
}