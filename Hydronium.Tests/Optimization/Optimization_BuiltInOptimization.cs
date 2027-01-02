using System.Globalization;

using Hydronium.Core;
using Hydronium.Core.Instructions;

namespace Hydronium.Tests.Optimization;

public class Optimization_BuiltInOptimization : TestBase
{
    [Fact]
    public void Optimization_BuiltInOptimization_ShouldCallSavedBuiltinAfterGlobalReassignment()
    {
        var entry = ParseLowerAndOptimize("""
            local f = tostring
            tostring = type
            print(f(false))
            """);

        var instructions = entry.GetAllInstructions().ToList();
        var call = Assert.Single(instructions.OfType<CallInstruction>(), call =>
            call.Callee.GetRootWriteLocation() is GetGlobalInstruction { Global: "tostring" });
        var reassignment = Assert.Single(instructions.OfType<SetGlobalInstruction>());

        Assert.True(instructions.IndexOf(call.Callee.GetRootWriteLocation()) < instructions.IndexOf(reassignment));
        Assert.True(instructions.IndexOf(reassignment) < instructions.IndexOf(call));
    }

    [Fact]
    public void Optimization_BuiltInOptimization_ShouldNotFoldReassignedBuiltin()
    {
        var entry = ParseLowerAndOptimize("""
            type = replacement
            print(type(false))
            """);

        Assert.Contains(entry.GetAllInstructions().OfType<CallInstruction>(), call =>
            call.Callee.GetRootWriteLocation() is GetGlobalInstruction { Global: "type" });
    }

    [Fact]
    public void Optimization_BuiltInOptimization_ShouldNotFoldBuiltinFromReassignedLibrary()
    {
        var ir = ParseLowerAndOptimizeIr("""
            function replaceMath()
                math = replacement
            end
            replaceMath()
            print(math.floor(1.5))
            """);

        Assert.Contains(ir.EntryBlock.GetAllInstructions().OfType<CallInstruction>(), call =>
            call.Callee.GetRootWriteLocation() is GetTableInstruction member
            && member.Table.GetRootWriteLocation() is GetGlobalInstruction { Global: "math" }
            && member.Key.GetRootWriteLocation() is LoadStringInstruction { Value: "floor" });
    }

    // Fuzzer finding: a folded call in a return list is flagged as setting the variadic
    // arguments, but no variadic instruction follows it to receive the folded result.
    [Fact]
    public void Optimization_BuiltInOptimization_ShouldNotThrow_WhenFoldedCallEndsAReturnList()
    {
        var _ = ParseLowerAndOptimize(@"
            local a = 1
            return a, math.floor(1.5)
        ");
    }

    [Fact]
    public void Optimization_BuiltInOptimization_ShouldKeepAppendListReadLocations_WhenFoldingVariadicTableAppend()
    {
        var entry = ParseLowerAndOptimize(@"
            local t = { math.floor(1.5) }
            return t
        ");

        var append = Assert.Single(entry.GetAllInstructions().OfType<AppendListInstruction>());
        Assert.Contains(append, append.Table.GetReadLocations());
        Assert.All(append.Sources, source => Assert.Contains(append, source.GetReadLocations()));
    }

    [Fact]
    public void Optimization_BuiltInOptimization_ShouldFoldMathSqrt()
    {
        var entry = ParseLowerAndOptimize(@"
            local x = math.sqrt(144)
            return x
        ");

        var allInstructions = entry.GetAllInstructions().ToList();
        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));
        var arg = Assert.Single(returnInstruction.Arguments);

        var root = arg.GetRootWriteLocation();
        var loadNumberInstruction = Assert.IsType<LoadNumberInstruction>(root);

        Assert.Equal(12d, loadNumberInstruction.Value);
        Assert.DoesNotContain(allInstructions, i => i is CallInstruction || i is FastCallInstruction);
    }

    [Theory]
    [InlineData("bit32.arshift(0x40000000, 30)", 1d)]
    [InlineData("bit32.arshift(-16, 2)", 4294967292d)]
    [InlineData("bit32.arshift(-16, -2)", 4294967232d)]
    [InlineData("bit32.arshift(-1, 40)", 4294967295d)]
    public void Optimization_BuiltInOptimization_ShouldFoldBit32Arshift(string expression, double expected)
    {
        AssertFoldsToNumber(expression, expected);
    }

    [Theory]
    [InlineData("bit32.band(0xFF, 0x0F)", 15d)]
    [InlineData("bit32.band(-1, 0x0F)", 15d)]
    [InlineData("bit32.band(-1)", 4294967295d)]
    [InlineData("bit32.band(4294967296, 0xFF)", 0d)]
    [InlineData("bit32.band(4294967297, 0xFF)", 1d)]
    [InlineData("bit32.band(1.5, 3)", 1d)]
    public void Optimization_BuiltInOptimization_ShouldFoldBit32Band(string expression, double expected)
    {
        AssertFoldsToNumber(expression, expected);
    }

    [Theory]
    [InlineData("bit32.bnot(0)", 4294967295d)]
    [InlineData("bit32.bnot(-1)", 0d)]
    public void Optimization_BuiltInOptimization_ShouldFoldBit32Bnot(string expression, double expected)
    {
        AssertFoldsToNumber(expression, expected);
    }

    [Theory]
    [InlineData("bit32.bor(1, 2, 4)", 7d)]
    [InlineData("bit32.bor(-2, 0)", 4294967294d)]
    public void Optimization_BuiltInOptimization_ShouldFoldBit32Bor(string expression, double expected)
    {
        AssertFoldsToNumber(expression, expected);
    }

    [Theory]
    [InlineData("bit32.bxor(0xFF, 0x0F)", 240d)]
    [InlineData("bit32.bxor(0xFF, 0x0F, 0xF0)", 0d)]
    [InlineData("bit32.bxor(0x0F)", 15d)]
    [InlineData("bit32.bxor(-1, 0xFFFFFFFF)", 0d)]
    [InlineData("bit32.bxor(-1.5, 0)", 4294967295d)]
    public void Optimization_BuiltInOptimization_ShouldFoldBit32Bxor(string expression, double expected)
    {
        AssertFoldsToNumber(expression, expected);
    }

    [Theory]
    [InlineData("bit32.btest(1, 3)", true)]
    [InlineData("bit32.btest(1, 2)", false)]
    [InlineData("bit32.btest(-1, 1)", true)]
    [InlineData("bit32.btest(4294967296, 1)", false)]
    public void Optimization_BuiltInOptimization_ShouldFoldBit32Btest(string expression, bool expected)
    {
        var (root, allInstructions) = Fold(expression);

        var loadBooleanInstruction = Assert.IsType<LoadBooleanInstruction>(root);

        Assert.Equal(expected, loadBooleanInstruction.Value);
        Assert.DoesNotContain(allInstructions, i => i is CallInstruction || i is FastCallInstruction);
    }

    [Theory]
    [InlineData("bit32.lshift(1, 4)", 16d)]
    [InlineData("bit32.lshift(1, 33)", 0d)]
    [InlineData("bit32.lshift(1, -1)", 0d)]
    [InlineData("bit32.lshift(-1, 4)", 4294967280d)]
    public void Optimization_BuiltInOptimization_ShouldFoldBit32Lshift(string expression, double expected)
    {
        AssertFoldsToNumber(expression, expected);
    }

    [Theory]
    [InlineData("bit32.rshift(0xFF00, 8)", 255d)]
    [InlineData("bit32.rshift(-1, 28)", 15d)]
    public void Optimization_BuiltInOptimization_ShouldFoldBit32Rshift(string expression, double expected)
    {
        AssertFoldsToNumber(expression, expected);
    }

    [Theory]
    [InlineData("bit32.lrotate(0x80000001, 1)", 3d)]
    [InlineData("bit32.lrotate(0x80000001, 0)", 2147483649d)]
    [InlineData("bit32.lrotate(0x80000001, -1)", 3221225472d)]
    public void Optimization_BuiltInOptimization_ShouldFoldBit32Lrotate(string expression, double expected)
    {
        AssertFoldsToNumber(expression, expected);
    }

    [Theory]
    [InlineData("bit32.rrotate(0x80000001, 1)", 3221225472d)]
    [InlineData("bit32.rrotate(-1, 7)", 4294967295d)]
    public void Optimization_BuiltInOptimization_ShouldFoldBit32Rrotate(string expression, double expected)
    {
        AssertFoldsToNumber(expression, expected);
    }

    [Theory]
    [InlineData("bit32.extract(0xF0, 4, 4)", 15d)]
    [InlineData("bit32.extract(0xF0, 4)", 1d)]
    [InlineData("bit32.extract(-1, 0, 32)", 4294967295d)]
    [InlineData("bit32.extract(1, 0, nil)", 1d)]
    public void Optimization_BuiltInOptimization_ShouldFoldBit32Extract(string expression, double expected)
    {
        AssertFoldsToNumber(expression, expected);
    }

    [Theory]
    [InlineData("bit32.replace(0x00, 0xF, 4, 4)", 240d)]
    [InlineData("bit32.replace(-1, 0, 0, 4)", 4294967280d)]
    public void Optimization_BuiltInOptimization_ShouldFoldBit32Replace(string expression, double expected)
    {
        AssertFoldsToNumber(expression, expected);
    }

    [Theory]
    [InlineData("bit32.countlz(1)", 31d)]
    [InlineData("bit32.countlz(0)", 32d)]
    [InlineData("bit32.countrz(8)", 3d)]
    [InlineData("bit32.countrz(0)", 32d)]
    public void Optimization_BuiltInOptimization_ShouldFoldBit32BitCounts(string expression, double expected)
    {
        AssertFoldsToNumber(expression, expected);
    }

    [Theory]
    [InlineData("bit32.byteswap(0x01020304)", 67305985d)]
    [InlineData("bit32.byteswap(-1)", 4294967295d)]
    public void Optimization_BuiltInOptimization_ShouldFoldBit32ByteSwap(string expression, double expected)
    {
        AssertFoldsToNumber(expression, expected);
    }

    [Theory]
    [InlineData("bit32.band()", 4294967295d)]
    [InlineData("bit32.bor()", 0d)]
    [InlineData("bit32.bxor()", 0d)]
    public void Optimization_BuiltInOptimization_ShouldFoldBit32WithoutOperands(
        string expression,
        double expected)
    {
        AssertFoldsToNumber(expression, expected);
    }

    [Theory]
    // operands that reach the VM's conversion out of range yield the indefinite value
    [InlineData("bit32.band(1e300, 1)", 0d)]
    [InlineData("bit32.band(-1e300, 1)", 0d)]
    [InlineData("bit32.band(2^63, 0xFF)", 0d)]
    [InlineData("bit32.band(2^64, 0xFF)", 0d)]
    [InlineData("bit32.lshift(1, 1e300)", 0d)]
    [InlineData("bit32.lshift(1, 2^31)", 0d)]
    [InlineData("bit32.lshift(1, -2^31)", 0d)]
    [InlineData("bit32.arshift(-16, 2^31)", 0d)]
    [InlineData("bit32.lrotate(1, 2^31)", 1d)]
    public void Optimization_BuiltInOptimization_ShouldFoldBit32OutOfRangeOperands(
        string expression,
        double expected)
    {
        AssertFoldsToNumber(expression, expected);
    }

    [Theory]
    // Luau raises on these, so folding them would bake in a result it never produces
    [InlineData("bit32.extract(1, 32)")]
    [InlineData("bit32.extract(1, -1)")]
    [InlineData("bit32.extract(1, 0, 0)")]
    [InlineData("bit32.replace(1, 1, 30, 4)")]
    [InlineData("bit32.bnot(nil)")]
    public void Optimization_BuiltInOptimization_ShouldNotFoldRaisingBit32Calls(string expression)
    {
        var (_, allInstructions) = Fold(expression);

        Assert.Contains(allInstructions, i => i is FastCallInstruction);
    }

    // These built-ins take a table or a buffer, so they are never constant-folded;
    // recognizing them only turns the call into a fast call. The operands are bare
    // globals so the setup itself introduces no other fast call.
    [Theory]
    [InlineData("table.create(4)", BuiltIn.TableCreate)]
    [InlineData("table.clear(t)", BuiltIn.TableClear)]
    [InlineData("buffer.readvectorf32x2(b, 0)", BuiltIn.BufferReadVectorF32X2)]
    [InlineData("buffer.readvectorf32x3(b, 0)", BuiltIn.BufferReadVectorF32X3)]
    [InlineData("buffer.readvectorf32x4(b, 0)", BuiltIn.BufferReadVectorF32X4)]
    [InlineData("buffer.writevectorf32x2(b, 0, v)", BuiltIn.BufferWriteVectorF32X2)]
    [InlineData("buffer.writevectorf32x3(b, 0, v)", BuiltIn.BufferWriteVectorF32X3)]
    [InlineData("buffer.writevectorf32x4(b, 0, v)", BuiltIn.BufferWriteVectorF32X4)]
    public void Optimization_BuiltInOptimization_ShouldRecognizeTableAndBufferVectorBuiltIns(
        string expression,
        BuiltIn expected)
    {
        var entry = ParseLowerAndOptimize($@"
            local x = {expression}
            return x
        ");

        var fastCall = Assert.Single(entry.GetAllInstructions().OfType<FastCallInstruction>());

        Assert.Equal(expected, fastCall.BuiltIn);
    }

    // Luau's compiler maps the signed buffer writes to the same builtin id as their
    // unsigned counterparts (both write the low N bits of the value), but they are
    // distinct global names, so the enum keeps a member per name to re-emit the path
    // each call was recognized from. Like the other buffer writes they are never folded.
    [Theory]
    [InlineData("buffer.writei8(b, 0, 1)", BuiltIn.BufferWriteInt8)]
    [InlineData("buffer.writei16(b, 0, 1)", BuiltIn.BufferWriteInt16)]
    [InlineData("buffer.writei32(b, 0, 1)", BuiltIn.BufferWriteInt32)]
    public void Optimization_BuiltInOptimization_ShouldRecognizeSignedBufferWrites(
        string expression,
        BuiltIn expected)
    {
        var entry = ParseLowerAndOptimize($@"
            local x = {expression}
            return x
        ");

        var fastCall = Assert.Single(entry.GetAllInstructions().OfType<FastCallInstruction>());

        Assert.Equal(expected, fastCall.BuiltIn);
    }

    // Bare `unpack` is a real global (ltablib.cpp registers it via lua_setglobal) that
    // Luau's compiler recognizes as the same builtin id as table.unpack. It is the same
    // function, but a distinct global name, so it gets its own member to re-emit the
    // path it was recognized from. The operand is a bare global so no other fast call
    // is introduced.
    [Theory]
    [InlineData("unpack(t)", BuiltIn.Unpack)]
    [InlineData("table.unpack(t)", BuiltIn.TableUnpack)]
    public void Optimization_BuiltInOptimization_ShouldRecognizeUnpack(string expression, BuiltIn expected)
    {
        var entry = ParseLowerAndOptimize($@"
            local x = {expression}
            return x
        ");

        var fastCall = Assert.Single(entry.GetAllInstructions().OfType<FastCallInstruction>());

        Assert.Equal(expected, fastCall.BuiltIn);
    }

    private static void AssertFoldsToNumber(string expression, double expected)
    {
        var (root, allInstructions) = Fold(expression);

        var loadNumberInstruction = Assert.IsType<LoadNumberInstruction>(root);

        Assert.Equal(expected, loadNumberInstruction.Value);
        Assert.DoesNotContain(allInstructions, i => i is CallInstruction || i is FastCallInstruction);
    }

    private static (Instruction Root, List<Instruction> AllInstructions) Fold(string expression)
    {
        var entry = ParseLowerAndOptimize($@"
            local x = {expression}
            return x
        ");

        var allInstructions = entry.GetAllInstructions().ToList();
        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));
        var arg = Assert.Single(returnInstruction.Arguments);

        return (arg.GetRootWriteLocation()!, allInstructions);
    }

    [Fact]
    public void Optimization_BuiltInOptimization_ShouldFormatFoldedToStringInvariantly()
    {
        // A folded `tostring` becomes program text, so the culture of the machine that compiles
        // may not reach it: on a comma-decimal host `tostring(2.5)` folded to "2,5".
        var previousCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CommaDecimalCulture();

        string? folded;

        try
        {
            var (root, allInstructions) = Fold("tostring(2.5)");

            folded = Assert.IsType<LoadStringInstruction>(root).Value;

            Assert.DoesNotContain(allInstructions, i => i is CallInstruction || i is FastCallInstruction);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }

        Assert.Equal("2.5", folded);
    }

    [Fact]
    public void Optimization_BuiltInOptimization_ShouldFoldToNumberIndependentlyOfHostCulture()
    {
        // Luau's tonumber reads a decimal literal with its own rules, so the culture of the
        // machine that compiles may not decide whether the fold happens, nor which value it
        // yields: a de-DE host used to read "2.5" as 25, and a comma-decimal one gave up.
        var previousCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CommaDecimalCulture();

        double? folded;

        try
        {
            var (root, allInstructions) = Fold("tonumber(\"2.5\")");

            folded = Assert.IsType<LoadNumberInstruction>(root).Value;

            Assert.DoesNotContain(allInstructions, i => i is CallInstruction || i is FastCallInstruction);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }

        Assert.Equal(2.5, folded);
    }
}