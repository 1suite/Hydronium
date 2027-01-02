using Hydronium.Core;
using Hydronium.Core.Instructions;
using Hydronium.Emitters.Luau;

namespace Hydronium.Tests.Emitters;

/// Pins the spelling and value of numeric constants written for size.
public class LuauEmitter_NumberTests : TestBase
{
    private static string Emit(string source, bool minify = true)
    {
        return new LuauEmitter { Minify = minify, BlockComments = false }
            .Emit(ParseLowerAndOptimizeIr(source).RootClosure)
            .Trim();
    }

    [Theory]
    [InlineData("0.125", ".125")]
    [InlineData("1000", "1e3")]
    [InlineData("12300000", "123e5")]
    [InlineData("0.0000123", "123e-7")]
    [InlineData("1e-09", "1e-9")]
    [InlineData("1e+100", "1e100")]
    [InlineData("5e-324", "5e-324")]
    [InlineData("1.7976931348623157e308", "17976931348623157e292")]
    [InlineData("4503599627370495", "0xfffffffffffff")]
    // Loretta reads the high bit of an unsuffixed hex literal as a sign bit, unlike Luau.
    [InlineData("9223372036854775808", "9223372036854776e3")]
    public void Minify_ShouldUseTheShortestRoundTrippingNumber(string input, string expected)
    {
        static long Bits(string source)
        {
            return BitConverter.DoubleToInt64Bits(
                Assert.Single(ParseAndLower(source).Instructions.OfType<LoadNumberInstruction>()).Value);
        }

        string source = $"return {input}";
        string output = Emit(source);

        Assert.Equal(expected, output["return".Length..].TrimStart());
        Assert.Equal(Bits(source), Bits(output));
    }

    [Theory]
    [InlineData("(-0)^x, (-0.5)^x, -10000", "(-0)^x,(-.5)^x,-1e4")]
    [InlineData("-0.5, 1/0, -1/0, 0/0", "-.5,(1/0),(-1/0),(0/0)")]
    [InlineData("-0, x - -0.5", "-0,x- -.5")]
    public void Minify_ShouldGroupNegativesOnlyWhenPrecedenceRequiresIt(string input, string expected)
    {
        string output = Emit($"return {input}");

        Assert.Equal(expected, output["return".Length..].TrimStart());
        Assert.Equal(output, Emit(output));
    }

    [Fact]
    public void Minify_ShouldShortenIntegersWithoutUsingFloatingPointSyntax()
    {
        // Luau rejects exponents before 'i', even though Loretta accepts them.
        const string source = "return 1000000i, 4503599627370495i, 9007199254740991i";
        string output = Emit(source);

        // At 2^53 - 1 the prefix cancels the saving, so decimal wins the tie.
        Assert.Equal("return 1000000i,0xfffffffffffffi,9007199254740991i", output);
        Assert.Equal(output, Emit(output));
        Assert.Equal("return 1000000, 4503599627370495, 9007199254740991", Emit(source, minify: false));
    }

    [Fact]
    public void Writer_Minify_ShouldKeepAllIntegerBitsAndShortenNonInlineLoads()
    {
        var ir = ParseAndLowerIr("return");
        var writer = new LuauWriter { Minify = true };

        using (writer.WriteClosure(ir.RootClosure, [ir.EntryBlock], destination: null))
        {
            writer.WriteLoadNumber(0.125, new Variable("fraction"));
            writer.WriteLoadInteger(-4503599627370495, new Variable("negative"));
            writer.WriteLoadInteger(10000000000000001, new Variable("exact"));
            writer.WriteLoadInteger(long.MinValue, new Variable("minimum"));
        }

        string output = writer.ToString();

        Assert.Contains("=.125", output, StringComparison.Ordinal);
        Assert.Contains("=-0xfffffffffffffi", output, StringComparison.Ordinal);
        Assert.Contains("=0x2386f26fc10001i", output, StringComparison.Ordinal);
        Assert.Contains("=0x8000000000000000i", output, StringComparison.Ordinal);
    }
}