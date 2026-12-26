using System.Collections.ObjectModel;

namespace Hydronium.Core.Instructions;

// This interface declares that this instruction has a constant value `Value` that can be read at compile time
/// <summary>
/// An instruction whose value is known at compile time.
/// </summary>
public interface IConstantInstruction
{
    /// <summary>
    /// The constant value this instruction produces.
    /// </summary>
    public object? Value { get; }

    /// <summary>
    /// Clones this constant into <paramref name="destination"/> in <paramref name="block"/>.
    /// </summary>
    /// <param name="destination">The destination variable of the clone.</param>
    /// <param name="block">The block the clone belongs to.</param>
    /// <returns>The cloned constant instruction.</returns>
    public IConstantInstruction Clone(Variable destination, BasicBlock block)
    {
        var instruction = ((Instruction)this);
        var oldDestination = ((IAssignationInstruction)this).Destination;
        var variableMap = new Dictionary<Variable, Variable> { [oldDestination] = destination };
        var blockMap = new Dictionary<BasicBlock, BasicBlock> { [instruction.Parent] = block };

        var cloned = instruction.Clone(variableMap, blockMap, block);

        return (IConstantInstruction)cloned!;
    }
}