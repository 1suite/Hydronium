using Hydronium.Core;
using Hydronium.Core.Analysis;
using Hydronium.Core.Instructions;

namespace Hydronium.Tests.Analysis;

/// <summary>
/// Range proofs on lowered control flow and synthetic binary64 edge cases.
/// </summary>
public class Analysis_NumericRangeAnalysisTests : TestBase
{
    private static NumericRange[] Results(string source)
    {
        var ir = ParseAndLowerIr(source);
        var closure = ir.RootClosure;

        var context = new AnalysisContext(ir);
        var ranges = context.GetRanges(closure);
        var result = Assert.Single(context.GetDefUse(closure).Instructions.OfType<ReturnInstruction>());

        return [.. result.Arguments.Select(ranges.Get)];
    }

    [Fact]
    public void LoweredArithmeticUsesLuauFloorAndModulo()
    {
        var facts = Results("return -7 % 3, 7 % -3, -7 // 3, 7 // -3, 1 / 2, 2 ^ 3");
        double[] expected = [2, -2, -3, -3, 0.5, 8];

        Assert.Equal(expected.Length, facts.Length);

        for (var i = 0; i < expected.Length; i++)
        {
            Assert.True(facts[i].TryGetConstant(out var actual));
            Assert.Equal(expected[i], actual);
            Assert.Equal(double.IsInteger(actual), facts[i].IsIntegral);
        }

        Assert.True(facts[4].MayBeFractional);
    }

    [Fact]
    public void ComparisonSelectsOnlyExecutablePhiEdgesIncludingNaN()
    {
        var facts = Results("""
            local n = 0 / 0
            local x = if n < 0 then 99 else 4
            local y = if n ~= n then 2 else 123
            return x, y, if x >= y then 1 else 0
            """);

        Assert.Equal([4d, 2d, 1d], facts.Select(static f => f.Lower));
        Assert.All(facts, static f => Assert.True(f.IsSingleton));
    }

    [Fact]
    public void PhiPreservesBothZeroSignsAndUntrustedOperandsStayUnknown()
    {
        var facts = Results("""
            local z = if unknown then 0 else -0
            return z, 1 / z, unknown + 1, (math.abs(-3))
            """);

        Assert.True(facts[0].MayBeNegativeZero && facts[0].MayBePositiveZero);
        Assert.False(facts[0].TryGetConstant(out _));
        Assert.True(facts[1].Contains(double.PositiveInfinity));
        Assert.True(facts[1].Contains(double.NegativeInfinity));
        Assert.False(facts[1].MayBeNaN);
        Assert.Equal(NumericRange.Unknown, facts[2]);
        Assert.Equal(NumericRange.Unknown, facts[3]);
    }

    [Fact]
    public void SingletonIsNotAnExactIntegerProofAfterRounding()
    {
        var facts = Results("return 9007199254740992, 9007199254740992 + 1, 9007199254740992 + 2, 3 * 5");

        Assert.True(facts[0].IsExactInteger);
        Assert.True(facts[1].IsSingleton && facts[1].IsIntegral);
        Assert.Equal(9007199254740992d, facts[1].Lower);
        Assert.False(facts[1].IsExactInteger);
        Assert.False(facts[2].IsExactInteger);
        Assert.True(facts[3].IsExactInteger);
    }

    [Theory]
    [InlineData("1, 1000", 1, 1000, 1001)]
    [InlineData("30, -10, -2", -10, 30, -12)]
    [InlineData("1, 3, 0.5", 1, 3, 3.5)]
    public void LoopGuardBoundsBodyButHeaderIncludesExit(string bounds, double min, double max, double exit)
    {
        var ir = ParseAndLowerIr($"for i = {bounds} do consume(i) end");
        var context = new AnalysisContext(ir);
        var loop = Assert.Single(
            context.GetDefUse(ir.RootClosure).Instructions.OfType<NumericForLoopInstruction>());
        var copy = loop.Body.Instructions
            .OfType<SetLocalInstruction>()
            .First(x => x.Source == loop.Counter);
        var ranges = context.GetRanges(ir.RootClosure);
        var body = ranges.Get(copy.Destination);

        Assert.Equal(min, body.Lower);
        Assert.Equal(max, body.Upper);
        Assert.Equal(!double.IsInteger(exit), body.MayBeFractional);

        var header = ranges.Get(loop.Counter);

        Assert.True(header.Contains(exit));
        Assert.True(header.IsFinite);
    }

    [Fact]
    public void EmptyBodyIsUnreachableAndUnboundedRecurrenceTerminates()
    {
        var ir = ParseAndLowerIr("for i = 9, 1 do consume(i) end");
        var context = new AnalysisContext(ir);
        var loop = Assert.Single(
            context.GetDefUse(ir.RootClosure).Instructions.OfType<NumericForLoopInstruction>());
        var copy = loop.Body.Instructions
            .OfType<SetLocalInstruction>()
            .First(x => x.Source == loop.Counter);

        Assert.True(context.GetRanges(ir.RootClosure).Get(copy.Destination).IsUnreachable);

        const string recurrence = "local x = 1 while again do x = x + 1 end return x";
        var result = Assert.Single(Results(recurrence));

        Assert.True(result.Contains(1000000000));
        Assert.Equal(result, Assert.Single(Results(recurrence)));
    }

    [Fact]
    public void OnlyTrustedFixedFastCallsGetBuiltinBounds()
    {
        var closure = new Closure(0, false, null);
        var block = closure.AssociatedBlock;
        var emit = block.InstructionEmitter;
        var arg = emit.LoadNumber(-3.25, new Variable("arg")).Destination;

        Variable Call(BuiltIn builtin, bool spread = false)
        {
            var result = new Variable("out");
            emit.Emit(new FastCallInstruction(builtin, [arg], [result], spread, false, block));
            return result;
        }

        var abs = Call(BuiltIn.MathAbs);
        var floor = Call(BuiltIn.MathFloor);
        var ceil = Call(BuiltIn.MathCeil);
        var bits = Call(BuiltIn.Bit32Bnot);
        var spread = Call(BuiltIn.MathAbs, true);
        var ir = new LuauIR(block, closure);

        Assert.Equal(NumericRange.Unknown, new AnalysisContext(ir).GetRanges(closure).Get(abs));

        var trusted = new AnalysisContext(ir, null, true).GetRanges(closure);

        Assert.Equal(3.25, trusted.Get(abs).Lower);
        Assert.Equal(-4, trusted.Get(floor).Lower);
        Assert.Equal(-3, trusted.Get(ceil).Upper);
        Assert.True(trusted.Get(bits).IsIntegral);
        Assert.Equal(uint.MaxValue, trusted.Get(bits).Upper);
        Assert.Equal(NumericRange.Unknown, trusted.Get(spread));
    }

    [Fact]
    public void ExceptionalValuesAndUnderflowKeepTheirSigns()
    {
        var closure = new Closure(0, false, null);
        var block = closure.AssociatedBlock;
        var emit = block.InstructionEmitter;

        Variable Number(double x)
        {
            return emit.LoadNumber(x, new Variable("n")).Destination;
        }

        Variable Binary(double x, Operator op, double y)
        {
            return emit.Binary(Number(x), Number(y), op, new Variable("r")).Destination;
        }

        var underflow = Binary(-double.Epsilon, Operator.Divide, 2);
        var overflow = Binary(double.MaxValue, Operator.Plus, double.MaxValue);
        var invalid = Binary(0, Operator.Multiply, double.NegativeInfinity);
        var modulo = Binary(7, Operator.Mod, 0);
        var neg = Binary(1, Operator.FloorDivide, -0d);
        var integer = emit.LoadInteger(9007199254740993, new Variable("integer")).Destination;
        var ranges = new AnalysisContext(new LuauIR(block, closure)).GetRanges(closure);

        Assert.True(ranges.Get(underflow).MayBeNegativeZero);
        Assert.False(ranges.Get(underflow).MayBePositiveZero);
        Assert.True(ranges.Get(overflow).MayBeInfinity);
        Assert.False(ranges.Get(overflow).IsIntegral);
        Assert.True(ranges.Get(invalid).MayBeNaN);
        Assert.False(ranges.Get(invalid).MayBeFractional);
        Assert.False(ranges.Get(invalid).IsUnreachable);
        Assert.True(ranges.Get(modulo).MayBeNaN);
        Assert.True(ranges.Get(neg).Contains(double.NegativeInfinity));
        Assert.False(ranges.Get(integer).IsExactInteger);
        Assert.Equal(NumericRange.Unknown, ranges.Get(integer));
        Assert.Equal(NumericRange.Unknown, ranges.Get(new Variable("foreign")));
    }

    [Fact]
    public void TrustedMinMaxAndClampAdmitNaNButKeepOrderedBounds()
    {
        var closure = new Closure(0, false, null);
        var block = closure.AssociatedBlock;
        var emit = block.InstructionEmitter;
        var lo = emit.LoadNumber(-3, new Variable("lo")).Destination;
        var hi = emit.LoadNumber(4, new Variable("hi")).Destination;
        var x = emit.GetGlobal("x", new Variable("x")).Destination;

        Variable Call(BuiltIn op, params List<Variable> inputs)
        {
            var dest = new Variable("dest");
            emit.Emit(new FastCallInstruction(op, inputs, [dest], false, false, block));
            return dest;
        }

        var min = Call(BuiltIn.MathMin, hi, lo, hi);
        var max = Call(BuiltIn.MathMax, lo, hi);
        var clamp = Call(BuiltIn.MathClamp, x, lo, hi);
        var ranges = new AnalysisContext(new LuauIR(block, closure), null, true).GetRanges(closure);

        Assert.Equal(-3, ranges.Get(min).Upper);
        Assert.Equal(4, ranges.Get(max).Lower);
        Assert.Equal(-3, ranges.Get(clamp).Lower);
        Assert.Equal(4, ranges.Get(clamp).Upper);
        Assert.True(ranges.Get(clamp).MayBeNaN);
        Assert.True(ranges.Get(clamp).MayBeFractional);
    }

    [Fact]
    public void FractionalModuloAndRoundedDivisionRemainDistinct()
    {
        var facts = Results("return 5.5 % 2, -5.5 % 2, -5.5 // 2, 0.1 + 0.2");

        Assert.Equal(1.5, facts[0].Lower);
        Assert.Equal(0.5, facts[1].Upper);
        Assert.Equal(-3, facts[2].Lower);
        Assert.True(facts[2].IsIntegral);
        Assert.True(facts[3].TryGetConstant(out var sum));
        Assert.Equal(Math.BitIncrement(0.3), sum);
    }

    private sealed class ConsumerTerminator(BasicBlock block) : Instruction(block), IOperandsInstruction, ITerminatorInstruction
    {
        public IReadOnlyList<Variable> DefinedVariables => [];

        public IReadOnlyList<Variable> UsedVariables => [];

        protected override Instruction CloneCore(
            Dictionary<Variable, Variable> variables,
            Dictionary<BasicBlock, BasicBlock> blocks,
            BasicBlock parent)
        {
            return new ConsumerTerminator(parent);
        }

        public override void RemoveAllReadLocations()
        {
        }

        public override void PatchOperands(Variable old, Variable @new)
        {
        }
    }

    [Fact]
    public void ConsumerTerminatorReachesEveryCfgSuccessor()
    {
        var closure = new Closure(0, false, null);
        var entry = closure.AssociatedBlock;
        var successor = new BasicBlock(closure, null);

        entry.AddSuccessor(successor);
        entry.Terminate(entry.InstructionEmitter.Emit(new ConsumerTerminator(entry)));

        var x = successor.InstructionEmitter.LoadNumber(3, new Variable("x")).Destination;
        var ranges = new AnalysisContext(new LuauIR(entry, closure)).GetRanges(closure);

        Assert.True(ranges.Get(x).Contains(3));
    }

    [Fact]
    public void ExhaustiveSmallIntervalPairsEncloseEveryConcreteResult()
    {
        // Independent arms create all integral hulls in [-3, 3]. Check even the interior
        // points that interval arithmetic must cover, not only the two actual phi inputs.
        var closure = new Closure(0, false, null);
        var entry = closure.AssociatedBlock;
        var left = new BasicBlock(closure, null);
        var right = new BasicBlock(closure, null);
        var merge = new BasicBlock(closure, null);
        var condition = entry.InstructionEmitter.GetGlobal("flag", new Variable("flag")).Destination;

        entry.AddSuccessor(left);
        entry.AddSuccessor(right);
        entry.InstructionEmitter.JumpIf(condition, left, right);

        List<(int Min, int Max, Variable Value)> inputs = [];

        for (var min = -3; min <= 3; min++)
        {
            for (var max = min; max <= 3; max++)
            {
                var lo = left.InstructionEmitter.LoadNumber(min, new Variable("lo")).Destination;
                var hi = right.InstructionEmitter.LoadNumber(max, new Variable("hi")).Destination;
                var v = merge.InstructionEmitter.Phi(
                    [new(lo, left), new(hi, right)],
                    new Variable("phi")).Destination;

                inputs.Add((min, max, v));
            }
        }

        left.AddSuccessor(merge);
        right.AddSuccessor(merge);
        left.InstructionEmitter.Jump(merge);
        right.InstructionEmitter.Jump(merge);

        Operator[] operators =
        [
            Operator.Plus,
            Operator.Minus,
            Operator.Multiply,
            Operator.Divide,
            Operator.FloorDivide,
            Operator.Mod
        ];

        var checks = (from x in inputs
                      from y in inputs
                      from op in operators
                      select (x, y, op, dest: merge.InstructionEmitter.Binary(
                          x.Value,
                          y.Value,
                          op,
                          new Variable("out")).Destination)).ToList();
        var ranges = new AnalysisContext(new LuauIR(entry, closure)).GetRanges(closure);

        foreach (var (x, y, op, dest) in checks)
        {
            var fact = ranges.Get(dest);

            for (double a = x.Min; a <= x.Max; a++)
            {
                for (double b = y.Min; b <= y.Max; b++)
                {
                    var concrete = op switch
                    {
                        Operator.Plus => a + b,
                        Operator.Minus => a - b,
                        Operator.Multiply => a * b,
                        Operator.Divide => a / b,
                        Operator.FloorDivide => Math.Floor(a / b),
                        _ => a - Math.Floor(a / b) * b,
                    };

                    Assert.True(fact.Contains(concrete), $"{a} {op} {b} = {concrete} outside {fact}");
                }
            }
        }
    }
}