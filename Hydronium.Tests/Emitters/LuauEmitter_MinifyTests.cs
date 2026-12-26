using Hydronium.Core;
using Hydronium.Emitters;
using Hydronium.Emitters.Luau;

using Loretta.CodeAnalysis;
using Loretta.CodeAnalysis.Lua;

namespace Hydronium.Tests.Emitters;

/// Checks what `LuauEmitter.Minify` writes for size: one line, no comments, packed
/// separators and short names that are reused once their scope ends.
public class LuauEmitter_MinifyTests : TestBase
{
    private static string Emit(string source, bool minify)
    {
        return new LuauEmitter { Minify = minify }.Emit(ParseLowerAndOptimizeIr(source).RootClosure);
    }

    private static string Minify(string source)
    {
        return Emit(source, minify: true);
    }

    private static void AssertValidLuau(string source)
    {
        var syntaxTree = LuaSyntaxTree.ParseText(source, Core.LuauFrontend.ParseOptions);
        var errors = syntaxTree
            .GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        Assert.Empty(errors);
    }

    private static bool IsShortName(string name)
    {
        return name.Length is > 0 && name.All(char.IsAsciiLetter);
    }

    [Theory]
    [InlineData("^", true)]
    [InlineData("^", false)]
    [InlineData("..", true)]
    [InlineData("..", false)]
    public void Emit_RightAssociativeOperator_ShouldPreserveGrouping(string op, bool minify)
    {
        string left = $"(a{op}b){op}c";
        string right = $"a{op}b{op}c";

        // A single use folds into the return. Two uses force a separate assignment.
        foreach (string source in new[] { $"return {left}", $"local x = {left} return x, x" })
        {
            string emitted = Emit(source, minify);

            Assert.Contains(left, emitted.Replace(" ", ""));

            AssertValidLuau(emitted);
        }

        Assert.Contains(right, Emit($"return a{op}(b{op}c)", minify).Replace(" ", ""));
    }

    [Theory]
    [InlineData("return")]
    [InlineData("local a = 1 return a")]
    [InlineData("local a, b = 1, 2 return a, b")]
    [InlineData("local function f(a, b) return a + b end return f(1, 2)")]
    [InlineData("local function f(...) return select('#', ...) end return f(1)")]
    [InlineData("local t = { a = 1, [2] = 3, 4 } return t.a")]
    [InlineData("local s = 'abc' local t = { s } return t[1], s:upper()")]
    [InlineData("local i = 0 while i < 5 do i = i + 1 end return i")]
    [InlineData("local i = 0 repeat i = i + 1 until i >= 3 return i")]
    [InlineData("for k, v in pairs({}) do print(k, v) end")]
    [InlineData("local a = 0 if a > 1 then a = 1 elseif a == 0 then a = 2 else a = 3 end return a")]
    public void Emit_Minify_ShouldStayOnASingleLine(string source)
    {
        string minified = Minify(source);

        Assert.NotEmpty(minified);
        Assert.DoesNotContain('\n', minified);
        Assert.DoesNotContain('\r', minified);
        Assert.DoesNotContain("    ", minified);

        AssertValidLuau(minified);
    }

    [Theory]
    [InlineData("return 1")]
    [InlineData("local a = 1 local b = a + 2 return a, b")]
    [InlineData("local function f(a, b) return a + b end return f(1, 2)")]
    [InlineData("local i = 0 while i < 5 do i = i + 1 end return i")]
    public void Emit_Minify_ShouldBeShorterThanReadableOutput(string source)
    {
        Assert.True(
            Minify(source).Length < Emit(source, minify: false).Length,
            $"'{Minify(source)}' is not shorter than the readable output.");
    }

    [Fact]
    public void Emit_Minify_ShouldDropEvenExplicitBlockComments()
    {
        // A `--` comment would swallow the rest of a single-line chunk, so block
        // comments are never written when minifying.
        string minified = new LuauEmitter { Minify = true, BlockComments = true }
            .Emit(ParseLowerAndOptimizeIr("local a = 1 return a").RootClosure);

        Assert.DoesNotContain("--", minified, StringComparison.Ordinal);

        AssertValidLuau(minified);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Writer_ShouldReuseTheNameOfADeadLocalInTheNextScopeOnlyWhenMinifying(bool minify)
    {
        // Two sibling `do` blocks, each declaring a local: the name the first block
        // releases is the one the second takes, so only one short name is ever in use.
        var closure = new Closure(argumentCount: 0, variadicArgumentPresent: false, parent: null);
        var block = new BasicBlock(closure, scope: null);
        var writer = new LuauWriter { Minify = minify };

        using (writer.WriteClosure(closure, [block], destination: null))
        {
            for (int i = 0; i < 2; i++)
            {
                writer.WriteDoBlock();
                writer.WriteLoadNumber(i, new Variable($"value{i}"));
                writer.WriteEndBlock();
            }
        }

        string text = writer.ToString().ReplaceLineEndings("\n");

        if (minify)
        {
            // Both blocks declare the same name: the second one took the name the
            // first released when its `end` closed the scope.
            Assert.Equal(2, CountOccurrences(text, "local a"));
            Assert.Equal(2, CountOccurrences(text, "local "));
        }
        else
        {
            Assert.Contains("local v0", text, StringComparison.Ordinal);
            Assert.Contains("local v1", text, StringComparison.Ordinal);
            Assert.DoesNotContain("local a", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Writer_MinifiedNames_ShouldSkipTheGlobalsOfTheProgram()
    {
        var closure = new Closure(argumentCount: 0, variadicArgumentPresent: false, parent: null);
        var block = new BasicBlock(closure, scope: null);
        var writer = new LuauWriter { Minify = true };

        writer.ReserveNames(["a", "b"]);

        using (writer.WriteClosure(closure, [block], destination: null))
        {
            writer.WriteLoadNumber(1, new Variable("value"));
        }

        // `a` and `b` are used by the program, so the first free name is `c`.
        Assert.Contains("local c=1", writer.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Emit_Minify_ShouldKeepNamesShortAndFreeOfIds()
    {
        string minified = Minify(@"
            local function work(parameter)
                local doubling = parameter * 2
                return doubling
            end
            return work(21)
        ");

        var names = DeclaredNames(minified);

        Assert.NotEmpty(names);
        Assert.All(names, name => Assert.True(IsShortName(name), $"'{name}' is not a short name."));
    }

    [Theory]
    [InlineData("print(a) return a")]
    [InlineData("a = 1 return a")]
    [InlineData("return a, b")]
    public void Emit_Minify_ShouldNeverShadowAGlobalTheProgramUses(string source)
    {
        // `a` and `b` are globals of the program, so no generated local may take
        // either name and silently capture the reads that follow.
        string minified = Minify(source);

        AssertValidLuau(minified);

        Assert.DoesNotContain("local a", minified, StringComparison.Ordinal);
        Assert.DoesNotContain("local b", minified, StringComparison.Ordinal);
    }

    [Fact]
    public void Emit_Minify_ShouldNameParametersFromTheSamePool()
    {
        string minified = Minify("local function f(x, y) return x, y end return f(1, 2)");

        // Parameters are the closure's first locals, so they take the shortest names of
        // its own pool instead of `a0` and `a1`.
        Assert.Contains("function(a,b)", minified, StringComparison.Ordinal);

        AssertValidLuau(minified);
    }

    [Fact]
    public void Emit_Minify_ShouldStayLowerableWhenClosuresShadowEachOther()
    {
        // Each closure names a local after one of the closure around it. The names must
        // stay apart: the frontend reads a name that a closure and an enclosing closure
        // both declare as one variable, and the SSA it builds no longer verifies.
        string minified = Minify(@"
            local value
            local outer = function(condition)
                if condition then
                    local inner = function()
                        local value
                        if condition then
                            value = 1
                        else
                            value = 2
                        end
                        return value
                    end
                    return inner()
                end
                return 0
            end
            value = 0
            return outer, value
        ");

        AssertValidLuau(minified);

        // Lowering runs the pipeline, which verifies the SSA of every closure.
        Assert.NotNull(ParseLowerAndOptimizeIr(minified));
        Assert.Equal(minified, Minify(minified));
    }

    [Fact]
    public void Writer_ShouldSeparateAStatementStartingWithParenthesisOnlyWhenItHasAPredecessor()
    {
        // A callee the writer only knows as text can start with `(`, which is what
        // reads as a continuation of the statement before it: `local a=1 (f)()` is one
        // call, so minified output closes the first statement with `;` first.
        Assert.Contains(";(f)()", WriteMinified(withPredecessor: true), StringComparison.Ordinal);

        // At the start of a block there is nothing to continue, and Luau rejects an
        // empty statement there, so no `;` is written.
        Assert.DoesNotContain(";", WriteMinified(withPredecessor: false), StringComparison.Ordinal);
    }

    private static string WriteMinified(bool withPredecessor)
    {
        var closure = new Closure(argumentCount: 0, variadicArgumentPresent: false, parent: null);
        var block = new BasicBlock(closure, scope: null);
        var writer = new LuauWriter { Minify = true };

        using (writer.WriteClosure(closure, [block], destination: null))
        {
            if (withPredecessor)
            {
                writer.WriteLoadNumber(1, new Variable("first"));
            }

            writer.WriteCustomCall("(f)", [], []);
        }

        return writer.ToString().ReplaceLineEndings("\n");
    }

    [Fact]
    public void Emit_Minify_ShouldReplaceSpacesAroundOperators()
    {
        string minified = Minify("local a = 1 local b = 2 return a + b, a .. b");

        Assert.DoesNotContain(" + ", minified, StringComparison.Ordinal);
        Assert.DoesNotContain(" .. ", minified, StringComparison.Ordinal);

        AssertValidLuau(minified);
    }

    [Theory]
    [InlineData('a', 'b', true)]
    [InlineData('1', 'a', true)]
    [InlineData('a', '1', true)]
    [InlineData('-', '-', true)]
    [InlineData('.', '.', true)]
    [InlineData('1', '.', true)]
    [InlineData('.', '1', true)]
    [InlineData(')', 'a', false)]
    [InlineData('"', 'a', false)]
    [InlineData('a', '(', false)]
    public void NeedsSeparator_ShouldOnlyAskForOneWhenTheTokensWouldMerge(char left, char right, bool expected)
    {
        Assert.Equal(expected, IWriter.NeedsSeparator(left, right));
    }

    [Theory]
    [InlineData("local function f(a, b) return a + b end return f(1, 2)")]
    [InlineData("local t = {} for k, v in pairs(t) do print(k, v) end")]
    [InlineData("local function f(...) return ... end return f(1)")]
    [InlineData("local s = 'abc' return s:upper(), #s, s .. s")]
    public void Emit_Minify_ShouldBeAFixpoint(string source)
    {
        // Compiling minified output again reproduces it byte for byte, so the mode
        // gives the same result whatever the input already looks like.
        string minified = Minify(source);

        Assert.Equal(minified, Minify(minified));
    }

    [Fact]
    public void Emit_Minify_ShouldAppendToATableWithASingleLengthOperator()
    {
        string minified = Minify("local t = { ... } return t");

        Assert.Contains("[#", minified, StringComparison.Ordinal);
        Assert.DoesNotContain("##", minified, StringComparison.Ordinal);

        AssertValidLuau(minified);
    }

    [Theory]
    [InlineData("return 4503599627370495 .. x", "return 0xfffffffffffff ..x")]
    [InlineData("x = 1 y = 2 return x", "x=1;y=2;return x")]
    [InlineData("return { 'a  b', 'x;y' }", "return{\"a  b\",\"x;y\"}")]
    [InlineData("if test() then x = 1 end return x", "if test()then x=1 end;return x")]
    public void Emit_Minify_ShouldPackOnlyStatementAndTokenBoundaries(string source, string expected)
    {
        Assert.Equal(expected, Minify(source));

        AssertValidLuau(expected);
    }

    [Theory]
    [InlineData("local x = read() return function() return x end", "local a=read()local b=function()return a end;return b")]
    [InlineData("local x, y = get() return x, y", "local a,b=get()return a,b")]
    [InlineData("local x={} local y={} print(x,y) return x,y", "local a,b;a={}b={}print(a,b)return a,b")]
    [InlineData("return function() print('hi') end", "local a=function()print(\"hi\")end;return a")]
    public void Emit_Minify_ShouldAvoidRepeatedKeywords(string source, string expected)
    {
        Assert.Equal(expected, Minify(source));

        AssertValidLuau(expected);
    }

    [Fact]
    public void Writer_Minify_ShouldNameStandaloneFunctionsAlphabetically()
    {
        var closure = new Closure(argumentCount: 1, variadicArgumentPresent: false, parent: null);
        var writer = new LuauWriter { Minify = true };

        writer.ReserveNames(["a"]);

        using (writer.WriteClosure(closure, [], new Variable("fn")))
        {
            writer.WriteLoadArgument(0, new Variable("value"));
        }

        Assert.Equal("local b=function(b)local c=b end", writer.ToString());
    }

    [Fact]
    public void Writer_Minify_ShouldRecycleInAlphabeticalOrder()
    {
        var ir = ParseAndLowerIr("return");
        var writer = new LuauWriter { Minify = true };

        using (writer.WriteClosure(ir.RootClosure, [ir.EntryBlock], destination: null))
        {
            for (int i = 0; i < 2; i++)
            {
                writer.WriteDoBlock();
                writer.PreDeclareVariables(Enumerable.Range(0, 54).Select(j => new Variable($"name{j}")));
                writer.WriteEndBlock();
            }
        }

        const string alphabet = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ";
        string names = string.Join(',', alphabet.ToCharArray()) + ",aa,ab";

        Assert.Equal($"do local {names} end;do local {names} end", writer.ToString());
    }

    [Fact]
    public void Emit_Minify_ShouldProtectCapturedNamesFromParametersAndGlobals()
    {
        string text = Minify("local x = 1 print(a) return function(n) x += n return x end");

        Assert.Equal("local b=1;print(a)local c=function(c)b=b+c;return b end;return c", text);
        Assert.Equal(text, Minify(text));
    }

    [Fact]
    public void Emit_Minify_ShouldNameVariadicHelpersFromTheAlphabet()
    {
        string text = Minify("local t = { ... } return t");

        Assert.Contains("for b,c in{...}do a[#a+1]=c end", text, StringComparison.Ordinal);

        AssertValidLuau(text);
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        return haystack.Split(needle, StringSplitOptions.None).Length - 1;
    }

    // The names a minified chunk declares, read back from its `local` lines.
    private static List<string> DeclaredNames(string minified)
    {
        return [.. minified
            .Split("local ", StringSplitOptions.None)
            .Skip(1)
            .Select(rest => rest[..rest.IndexOfAny(['=', ',', ' ', '(', ')', ';'])])
            .Where(name => name.Length > 0)];
    }
}