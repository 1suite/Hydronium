using Hydronium.Core.Instructions;

namespace Hydronium.Core;

// Single source of truth for an instruction's operands, shared by the SSA
// verifier and cloning passes so they always agree. Instructions outside the
// core describe themselves via IOperandsInstruction; unknown shapes return null.
/// <summary>
/// Single source of truth for the variables an instruction defines and uses.
/// </summary>
public static class InstructionOperands
{
    /// <summary>
    /// The (defs, uses) of <paramref name="instruction"/>, or null if the instruction is unknown.
    /// </summary>
    /// <param name="instruction">The instruction to inspect.</param>
    /// <returns>The (defs, uses) of <paramref name="instruction"/>, or null if it is unknown.</returns>
    public static (IReadOnlyList<Variable> Defs, IReadOnlyList<Variable> Uses)? Of(Instruction instruction)
    {
        static (IReadOnlyList<Variable>, IReadOnlyList<Variable>) O(Variable[] defs, Variable[] uses)
        {
            return (defs, uses);
        }

        return instruction switch
        {
            IOperandsInstruction x => O([.. x.DefinedVariables], [.. x.UsedVariables]),
            LoadNilInstruction x => O([x.Destination], []),
            LoadStringInstruction x => O([x.Destination], []),
            LoadNumberInstruction x => O([x.Destination], []),
            LoadIntegerInstruction x => O([x.Destination], []),
            LoadBooleanInstruction x => O([x.Destination], []),
            LoadClosureInstruction x => O([x.Destination], []),
            GetGlobalInstruction x => O([x.Destination], []),
            SetGlobalInstruction x => O([], [x.Source]),
            GetTableInstruction x => O([x.Destination], [x.Table, x.Key]),
            SetTableInstruction x => O([], [x.Table, x.Key, x.Value]),
            SetLocalInstruction x => O([x.Destination], [x.Source]),
            NewTableInstruction x => O([x.Destination], []),
            AppendListInstruction x => O([], [x.Table, .. x.Sources]),
            AppendListVariadicInstruction x => O([], [x.Table]),
            LoadCellInstruction x => O([x.Destination], []),
            SetCellInstruction x => O([], [x.Value]),
            UnaryInstruction x => O([x.Destination], [x.Operand]),
            BinaryInstruction x => O([x.Destination], [x.Left, x.Right]),
            CallInstruction x => O([.. x.Destinations], [x.Callee, .. x.Arguments]),
            FastCallInstruction x => O([.. x.Destinations], [.. x.Arguments]),
            NameCallInstruction x => O([.. x.Destinations], [x.Userdata, .. x.Arguments]),
            LoadArgumentInstruction x => O([x.Destination], []),
            LoadVariadicInstruction x => O([.. x.Destinations], []),
            PhiInstruction x => O([x.Destination], []), // candidates are checked separately
            ReturnInstruction x => O([], [.. x.Arguments]),
            JumpInstruction => O([], []),
            JumpIfInstruction x => O([], [x.Condition]),
            GenericForLoopInstruction x => O([.. x.LoopVariables], [x.Iterator, x.State, x.Control]),
            NumericForLoopInstruction x => O([], [x.Counter, x.Limit, x.Step]),
            _ => null,
        };
    }
}