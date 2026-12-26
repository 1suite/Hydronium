using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;

using Hydronium.Core.Instructions;
using Hydronium.Core.Optimization;

namespace Hydronium.Core.Optimization.Passes;

/// <summary>
/// Replaces variables bound to known constant values with that constant.
/// </summary>
public class ConstantSubstitutionPass : IMutationPass
{
#pragma warning disable CA2211
    /// <summary>
    /// Global names treated as compile-time constants and the values they substitute to.
    /// </summary>
    public static Dictionary<string, object> KnownSubstitutions = new()
    {
        ["math.e"] = 2.718281828459045d,
        ["math.huge"] = double.PositiveInfinity,
        ["math.sqrt2"] = 1.4142135623730951d,
        ["math.phi"] = 1.618033988749895d,
        ["math.tau"] = 6.283185307179586d,
        ["math.pi"] = 3.141592653589793d,
        ["math.nan"] = double.NaN,
    };
#pragma warning restore CA2211

    /// <summary>
    /// Runs the pass on <paramref name="closure"/>; returns true when the IR changed.
    /// </summary>
    /// <param name="closure">The closure to optimize.</param>
    /// <returns>True when the pass changed the IR.</returns>
    public bool Run(Closure closure)
    {
        var changed = false;

        foreach (var block in closure.Blocks)
        {
            for (var i = 0; i < block.Instructions.Count; i++)
            {
                var instruction = block.Instructions[i];

                if (instruction is not GetTableInstruction getTableInstruction)
                {
                    continue;
                }

                if (getTableInstruction.Table.GetWriteLocation() is not GetGlobalInstruction getGlobalInstruction)
                {
                    continue;
                }

                if (getTableInstruction.Key.GetWriteLocation() is not LoadStringInstruction loadStringInstruction)
                {
                    continue;
                }

                var constant = getGlobalInstruction.Global + "." + loadStringInstruction.Value;

                changed |= Substitute(block, constant, getTableInstruction);
            }
        }

        return changed;
    }

    private static bool Substitute(BasicBlock block, string constant, GetTableInstruction getTableInstruction)
    {
        if (!KnownSubstitutions.TryGetValue(constant, out var value))
        {
            return false;
        }

        var destination = getTableInstruction.Destination;

        Instruction replacement = value switch
        {
            double d => new LoadNumberInstruction(d, destination, block),
            string s => new LoadStringInstruction(s, destination, block),
            bool b => new LoadBooleanInstruction(b, destination, block),
            null => new LoadNilInstruction(destination, block),
            _ =>
                throw new UnreachableException($"Unsupported substitution type for '{constant}': {value.GetType().Name}")
        };

        destination.ReplaceWriteLocation(replacement);
        block.PatchInstruction(getTableInstruction, replacement);

        getTableInstruction.Table.GetWriteLocation().Parent.RemoveInstructionIfUnused(getTableInstruction.Table.GetWriteLocation());
        getTableInstruction.Key.GetWriteLocation().Parent.RemoveInstructionIfUnused(getTableInstruction.Key.GetWriteLocation());

        return true;
    }
}