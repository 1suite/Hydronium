using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;

using Hydronium.Core.Instructions;
using Hydronium.Core.Optimization;

namespace Hydronium.Core.Optimization.Passes;

/// <summary>
/// Evaluates unary/binary operations on constants at compile time.
/// </summary>
public class ConstantFoldingPass : IMutationPass
{
    /// <summary>
    /// Runs the pass on <paramref name="closure"/>; returns true when the IR changed.
    /// </summary>
    /// <param name="closure">The closure to optimize.</param>
    /// <returns>True when the pass changed the IR.</returns>
    public bool Run(Closure closure)
    {
        var changed = false;
        bool anyChanged;

        do
        {
            anyChanged = false;

            foreach (var block in closure.Blocks)
            {
                for (var i = 0; i < block.Instructions.Count; i++)
                {
                    var instruction = block.Instructions[i];

                    if (instruction is BinaryInstruction bin)
                    {
                        changed |= FoldBinaryInstruction(block, bin);
                    }
                    else if (instruction is UnaryInstruction unary)
                    {
                        changed |= FoldUnaryInstruction(block, unary);
                    }
                }
            }

            changed |= anyChanged;
        } while (anyChanged);

        return changed;
    }

    /// <summary>
    /// Lua truthiness classes used when folding conditions.
    /// </summary>
    public enum Truthiness
    {
        Unknown,                    // The value is not known at compile time, or is known, but the function is not pure
        Falsy,     // The value is deterministically falsy (false or nil)
        Truthy,    // The value is deterministically truthy (not false and not nil)
    }

    private static bool FoldBinaryInstruction(BasicBlock block, BinaryInstruction binaryInstruction)
    {
        var leftWriteLocation = GetConstantWriteLocation(binaryInstruction.Left);
        var rightWriteLocation = GetConstantWriteLocation(binaryInstruction.Right);

        // Integer arithmetic must go through Luau's `integer` library, so operations
        // on integer constants are never folded.
        if (leftWriteLocation is LoadIntegerInstruction || rightWriteLocation is LoadIntegerInstruction)
        {
            return false;
        }

        IConstantInstruction? folded = null;

        if (leftWriteLocation is not null && rightWriteLocation is not null)
        {
            // We fold constant math ops & constant string ops, and also constant comparisons
            // We can't apply multiplication by 0 optimization as Floats may be NaN, and NaN * 0 is NaN, not 0.
            folded = (leftWriteLocation, binaryInstruction.Operator, rightWriteLocation) switch
            {
                (LoadNumberInstruction l, Operator.Plus, LoadNumberInstruction r) =>
                    new LoadNumberInstruction(l.Value + r.Value, binaryInstruction.Destination, block),
                (LoadNumberInstruction l, Operator.Minus, LoadNumberInstruction r) =>
                    new LoadNumberInstruction(l.Value - r.Value, binaryInstruction.Destination, block),
                (LoadNumberInstruction l, Operator.Multiply, LoadNumberInstruction r) =>
                    new LoadNumberInstruction(l.Value * r.Value, binaryInstruction.Destination, block),
                (LoadNumberInstruction l, Operator.Divide, LoadNumberInstruction r) =>
                    new LoadNumberInstruction(l.Value / r.Value, binaryInstruction.Destination, block),
                (LoadNumberInstruction l, Operator.FloorDivide, LoadNumberInstruction r) =>
                    new LoadNumberInstruction(Math.Floor(l.Value / r.Value), binaryInstruction.Destination, block),
                (LoadNumberInstruction l, Operator.Pow, LoadNumberInstruction r) =>
                    new LoadNumberInstruction(Math.Pow(l.Value, r.Value), binaryInstruction.Destination, block),
                (LoadNumberInstruction l, Operator.Mod, LoadNumberInstruction r) =>
                    new LoadNumberInstruction(l.Value % r.Value, binaryInstruction.Destination, block),
                (LoadStringInstruction l, Operator.Concat, LoadStringInstruction r) =>
                    new LoadStringInstruction(l.Value + r.Value, binaryInstruction.Destination, block),
                (LoadNumberInstruction l, Operator.Concat, LoadStringInstruction r) =>
                    new LoadStringInstruction(LuauNumberText.FromDouble(l.Value) + r.Value, binaryInstruction.Destination, block),
                (LoadStringInstruction l, Operator.Concat, LoadNumberInstruction r) =>
                    new LoadStringInstruction(l.Value + LuauNumberText.FromDouble(r.Value), binaryInstruction.Destination, block),
                (LoadNumberInstruction l, Operator.Concat, LoadNumberInstruction r) =>
                    new LoadStringInstruction(LuauNumberText.FromDouble(l.Value) + LuauNumberText.FromDouble(r.Value), binaryInstruction.Destination, block),
                (LoadNumberInstruction l, Operator.EqualEqual, LoadNumberInstruction r) =>
                    new LoadBooleanInstruction(l.Value == r.Value, binaryInstruction.Destination, block),
                (LoadNumberInstruction l, Operator.NotEqual, LoadNumberInstruction r) =>
                    new LoadBooleanInstruction(l.Value != r.Value, binaryInstruction.Destination, block),
                (LoadNumberInstruction l, Operator.GreaterThan, LoadNumberInstruction r) =>
                    new LoadBooleanInstruction(l.Value > r.Value, binaryInstruction.Destination, block),
                (LoadNumberInstruction l, Operator.GreaterThanOrEqual, LoadNumberInstruction r) =>
                    new LoadBooleanInstruction(l.Value >= r.Value, binaryInstruction.Destination, block),
                (LoadNumberInstruction l, Operator.LessThan, LoadNumberInstruction r) =>
                    new LoadBooleanInstruction(l.Value < r.Value, binaryInstruction.Destination, block),
                (LoadNumberInstruction l, Operator.LessThanOrEqual, LoadNumberInstruction r) =>
                    new LoadBooleanInstruction(l.Value <= r.Value, binaryInstruction.Destination, block),
                _ => null
            };
        }

        // boolean circuit evaluation
        if (folded is null)
        {
            var leftTruthiness = GetVariableTruthiness(binaryInstruction.Left);
            var rightTruthiness = GetVariableTruthiness(binaryInstruction.Right);

            var leftValue = leftWriteLocation?.Value;
            var rightValue = rightWriteLocation?.Value;

            switch (binaryInstruction.Operator)
            {
                case Operator.Or:
                    // not applied to AND because OR requires both sides to be known AOT to prevent invalid speculation...
                    if (leftTruthiness == Truthiness.Unknown || rightTruthiness == Truthiness.Unknown)
                    {
                        break;
                    }

                    if (leftTruthiness == Truthiness.Truthy)
                    {
                        folded = leftWriteLocation?.Clone(binaryInstruction.Destination, block);
                    }
                    else if (rightTruthiness == Truthiness.Truthy)
                    {
                        folded = rightWriteLocation?.Clone(binaryInstruction.Destination, block);
                    }
                    else if (leftTruthiness == Truthiness.Falsy && rightTruthiness == Truthiness.Falsy)
                    {
                        folded = rightWriteLocation?.Clone(binaryInstruction.Destination, block);
                    }

                    break;

                case Operator.And:
                    // The result is the selected operand, not a boolean: a falsy LHS
                    // yields the LHS, a truthy LHS yields the RHS. With an unknown
                    // LHS the selection cannot be resolved (nil and false stay
                    // distinct), so only a known LHS may fold.
                    if (leftTruthiness == Truthiness.Falsy)
                    {
                        folded = leftWriteLocation?.Clone(binaryInstruction.Destination, block);
                    }
                    else if (leftTruthiness == Truthiness.Truthy)
                    {
                        folded = rightWriteLocation?.Clone(binaryInstruction.Destination, block);
                    }

                    break;

                case Operator.EqualEqual:
                    if (leftTruthiness != Truthiness.Unknown
                        && rightTruthiness != Truthiness.Unknown
                        && leftTruthiness != rightTruthiness)
                    {
                        folded = new LoadBooleanInstruction(false, binaryInstruction.Destination, block);
                    }

                    break;

                case Operator.NotEqual:
                    if (leftTruthiness != Truthiness.Unknown
                        && rightTruthiness != Truthiness.Unknown
                        && leftTruthiness != rightTruthiness)
                    {
                        folded = new LoadBooleanInstruction(true, binaryInstruction.Destination, block);
                    }

                    break;

                case Operator.GreaterThan
                    when (leftValue is INumber<long> || leftValue is INumber<double>)
                    && (rightValue is INumber<long> || rightValue is INumber<double>):
                    folded = new LoadBooleanInstruction(
                        Convert.ToDouble(leftValue) > Convert.ToDouble(rightValue),
                        binaryInstruction.Destination,
                        block
                    );
                    break;

                case Operator.GreaterThanOrEqual
                    when (leftValue is INumber<long> || leftValue is INumber<double>)
                    && (rightValue is INumber<long> || rightValue is INumber<double>):
                    folded = new LoadBooleanInstruction(
                        Convert.ToDouble(leftValue) >= Convert.ToDouble(rightValue),
                        binaryInstruction.Destination,
                        block
                    );
                    break;

                case Operator.LessThan
                    when (leftValue is INumber<long> || leftValue is INumber<double>)
                    && (rightValue is INumber<long> || rightValue is INumber<double>):
                    folded = new LoadBooleanInstruction(
                        Convert.ToDouble(leftValue) < Convert.ToDouble(rightValue),
                        binaryInstruction.Destination,
                        block
                    );
                    break;

                case Operator.LessThanOrEqual
                    when (leftValue is INumber<long> || leftValue is INumber<double>)
                    && (rightValue is INumber<long> || rightValue is INumber<double>):
                    folded = new LoadBooleanInstruction(
                        Convert.ToDouble(leftValue) <= Convert.ToDouble(rightValue),
                        binaryInstruction.Destination,
                        block
                    );
                    break;

                default:
                    break;
            }
        }

        if (folded is null)
        {
            return false;
        }

        Replace(block, folded, binaryInstruction);

        var leftWriteInstruction = binaryInstruction.Left.GetWriteLocation();
        var rightWriteInstruction = binaryInstruction.Right.GetWriteLocation();

        leftWriteInstruction.Parent.RemoveInstructionIfUnused(leftWriteInstruction);

        if (rightWriteInstruction != leftWriteInstruction)
        {
            rightWriteInstruction.Parent.RemoveInstructionIfUnused(rightWriteInstruction);
        }

        return true;
    }

    private static bool FoldUnaryInstruction(BasicBlock block, UnaryInstruction unaryInstruction)
    {
        var operand = GetConstantWriteLocation(unaryInstruction.Operand);

        if (operand is null)
        {
            return false;
        }

        // Integer arithmetic must go through Luau's `integer` library, so operations
        // on integer constants are never folded.
        if (operand is LoadIntegerInstruction)
        {
            return false;
        }

        IConstantInstruction? folded = (unaryInstruction.Operator, operand) switch
        {
            (Operator.Minus, LoadNumberInstruction n) =>
                new LoadNumberInstruction(-n.Value, unaryInstruction.Destination, block),
            (Operator.Not, { } op) => new LoadBooleanInstruction(
                !(op.Value is not null && op.Value is not false), unaryInstruction.Destination, block),
            (Operator.Length, LoadStringInstruction s) =>
                new LoadNumberInstruction(s.Value!.Length, unaryInstruction.Destination, block),
            _ => null
        };

        if (folded is null)
        {
            return false;
        }

        Debug.WriteLine($"Folding unary ({Enum.GetName(unaryInstruction.Operator)}): {folded.Value}");
        Replace(block, folded, unaryInstruction);
        unaryInstruction.Operand.GetWriteLocation().Parent.RemoveInstructionIfUnused(unaryInstruction.Operand.GetWriteLocation());

        return true;
    }

    private static Truthiness GetBooleanBinaryCircuitTruthiness(BinaryInstruction binaryInstruction)
    {
        var leftTruthiness = GetVariableTruthiness(binaryInstruction.Left);
        var rightTruthiness = GetVariableTruthiness(binaryInstruction.Right);

        switch (binaryInstruction.Operator)
        {
            case Operator.Or:
                if (leftTruthiness == Truthiness.Unknown || rightTruthiness == Truthiness.Unknown)
                {
                    return Truthiness.Unknown;
                }
                else if (leftTruthiness == Truthiness.Truthy || rightTruthiness == Truthiness.Truthy)
                {
                    return Truthiness.Truthy;
                }

                // Lhs and Rhs are falsy
                return Truthiness.Falsy;

            case Operator.And:
                if (leftTruthiness == Truthiness.Falsy || rightTruthiness == Truthiness.Falsy)
                {
                    return Truthiness.Falsy;
                }

                if (leftTruthiness == Truthiness.Truthy && rightTruthiness == Truthiness.Truthy)
                {
                    return Truthiness.Truthy;
                }

                return Truthiness.Unknown;

            case Operator.EqualEqual:
            case Operator.NotEqual:
            case Operator.GreaterThan:
            case Operator.GreaterThanOrEqual:
            case Operator.LessThan:
            case Operator.LessThanOrEqual:
                // dynamic for IComparable
                var leftValue = (dynamic?)GetConstantWriteLocation(binaryInstruction.Left)?.Value;
                var rightValue = (dynamic?)GetConstantWriteLocation(binaryInstruction.Right)?.Value;

                if (leftTruthiness == rightTruthiness)
                {
                    if (leftValue is null || rightValue is null) // Closure IS supported.
                    {
                        return Truthiness.Unknown;
                    }

                    try
                    {
                        var booleanResult = binaryInstruction.Operator switch
                        {
                            Operator.EqualEqual => leftValue.Equals(rightValue),
                            Operator.NotEqual => !leftValue.Equals(rightValue),
                            Operator.GreaterThan => leftValue > rightValue,
                            Operator.GreaterThanOrEqual => leftValue >= rightValue,
                            Operator.LessThan => leftValue < rightValue,
                            Operator.LessThanOrEqual => leftValue <= rightValue,
                            _ => throw new UnreachableException()
                        };

                        return booleanResult ? Truthiness.Truthy : Truthiness.Falsy;
                    }
                    catch
                    {
                        return Truthiness.Unknown;
                    }
                }
                else
                {
                    return leftValue is null || rightValue is null ? Truthiness.Unknown : Truthiness.Falsy;
                }

            default:
                throw new UnreachableException();
        }
    }

    private static IConstantInstruction? GetConstantWriteLocation(Variable variable)
    {
        return variable.GetWriteLocation() switch
        {
            LoadNilInstruction or
            LoadBooleanInstruction or
            LoadNumberInstruction or
            LoadIntegerInstruction or
            LoadClosureInstruction or
            LoadStringInstruction => (IConstantInstruction?)variable.GetWriteLocation(),
            _ => null
        };
    }

    private static void Replace(BasicBlock block, IConstantInstruction @new, IAssignationInstruction old)
    {
        old.Destination.ReplaceWriteLocation((Instruction)@new);
        block.PatchInstruction((Instruction)old, (Instruction)@new);
    }

    private static Truthiness GetVariableTruthiness(Variable variable)
    {
        switch (variable.GetWriteLocation())
        {
            case LoadIntegerInstruction:
                return Truthiness.Truthy;

            case LoadStringInstruction:
                return Truthiness.Truthy;

            case LoadNumberInstruction:
                return Truthiness.Truthy;

            case LoadClosureInstruction:
                return Truthiness.Truthy;

            case LoadNilInstruction:
                return Truthiness.Falsy;

            case LoadBooleanInstruction loadBooleanInstruction:
                return loadBooleanInstruction.Value ? Truthiness.Truthy : Truthiness.Falsy;

            // TODO: Incorrectly optimizing Unary and Binary instructions WILL HAVE side effects (metatables, etc.)
            // We need to make this another optimization level
            case BinaryInstruction binaryInstruction:
                {
#pragma warning disable IDE0066 // Use 'switch' expression
                    switch (binaryInstruction.Operator)
                    {
                        case Operator.Plus:
                        case Operator.Minus:
                        case Operator.Multiply:
                        case Operator.Divide:
                        case Operator.FloorDivide:
                        case Operator.Pow:
                        case Operator.Mod:
                        case Operator.Concat:
                        case Operator.Length:
                            return Truthiness.Truthy; // Binary operations (except for boolean circuits) always return truthy values, assuming no metatables !!

                        case Operator.Or:
                        case Operator.EqualEqual:
                        case Operator.NotEqual:
                        case Operator.GreaterThan:
                        case Operator.GreaterThanOrEqual:
                        case Operator.LessThan:
                        case Operator.LessThanOrEqual:
                        case Operator.And:
                            return GetBooleanBinaryCircuitTruthiness(binaryInstruction);

                        default:
                            throw new UnreachableException(); // "Not" is not a binary operator
                    }
#pragma warning restore IDE0066
                    throw new UnreachableException();
                }

            case UnaryInstruction unaryInstruction:
                {
                    var operandTruthiness = GetVariableTruthiness(unaryInstruction.Operand);
#pragma warning disable IDE0066 // Use 'switch' expression
                    switch (unaryInstruction.Operator)
                    {
                        case Operator.Minus:
                            return operandTruthiness == Truthiness.Falsy
                                ? Truthiness.Falsy
                                : Truthiness.Truthy; // Negating a falsy value will still be falsy, but negating a truthy value will still be truthy, assuming no metatables !!

                        case Operator.Not:
                            return operandTruthiness switch
                            {
                                Truthiness.Truthy => Truthiness.Falsy,
                                Truthiness.Falsy => Truthiness.Truthy,
                                Truthiness.Unknown => Truthiness.Unknown,
                                _ => throw new UnreachableException()
                            };

                        case Operator.Length:
                            return Truthiness.Unknown;

                        default:
                            throw new UnreachableException();
                    }
#pragma warning restore IDE0066
                }

            default:
                return Truthiness.Unknown; // Non-constant values are assumed to be unknown
        }
    }
}