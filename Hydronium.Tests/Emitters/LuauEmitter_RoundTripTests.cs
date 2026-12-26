using Hydronium.Emitters.Luau;

using Loretta.CodeAnalysis;
using Loretta.CodeAnalysis.Lua;

namespace Hydronium.Tests.Emitters;

/// Emits lowered + optimized closures back to Luau and checks that the result is
/// accepted by Loretta, which is what proves the emitter produced valid source.
public class LuauEmitter_RoundTripTests : TestBase
{
    private static string Emit(string source)
    {
        return new LuauEmitter().Emit(ParseLowerAndOptimizeIr(source).RootClosure);
    }

    private static string EmitMinified(string source)
    {
        return new LuauEmitter { Minify = true }.Emit(ParseLowerAndOptimizeIr(source).RootClosure);
    }

    private static void AssertValidLuau(string source)
    {
        var syntaxTree = LuaSyntaxTree.ParseText(source, Core.LuauFrontend.ParseOptions);
        var errors = syntaxTree
            .GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        Assert.Empty(errors);
    }

    private static void AssertRoundTrips(string source)
    {
        var emitted = Emit(source);

        Assert.False(string.IsNullOrWhiteSpace(emitted));

        AssertValidLuau(emitted);

        // Emitting must produce Luau the whole pipeline accepts again, so a second
        // round-trip has to work too.
        AssertValidLuau(Emit(emitted));

        // The same program written for size is one line of Luau that still parses,
        // both as emitted and after going through the pipeline again.
        var minified = EmitMinified(source);

        Assert.DoesNotContain('\n', minified);

        AssertValidLuau(minified);
        AssertValidLuau(EmitMinified(minified));
    }

    // The `local` lines of an emission, trimmed: the names the writer picked for the
    // captured locals are what these checks read.
    private static List<string> EmitDeclarations(string source)
    {
        return [.. Emit(source)
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("local ", StringComparison.Ordinal))
            .Select(line => line.Split(" = ", StringSplitOptions.None)[0])];
    }

    [Theory]
    [InlineData("return")]
    [InlineData("return 1, 2, 3")]
    [InlineData("local a = 1 return a")]
    [InlineData("local a, b = 1, 2 a, b = b, a return a, b")]
    [InlineData("local a a = a or 2 return a")]
    [InlineData("local a = 1 + 2 * 3 - 4 / 2 return a")]
    [InlineData("print('hi')")]
    [InlineData("local s = 'abc' local t = { s } return t, s:upper(), s[1]")]
    [InlineData("local a = -1 local b = not a return a, b")]
    [InlineData("local a = 'hello' .. ' ' .. 'world' return a")]
    [InlineData("local a = #{ 1, 2, 3 } return a")]
    [InlineData("local t = { a = 1, [2] = 3, 4 } return t.a")]
    [InlineData("local t = { 1, 2 } t[1] = t[2] return t")]
    [InlineData("local function f(a, b) return a + b end return f(1, 2)")]
    [InlineData("local function f(...) return ... end return f(1, 2)")]
    [InlineData("local function f(...) return select('#', ...) end return f(1)")]
    [InlineData("local t = {} t.n = 1 return t:n()")]
    [InlineData("local t = {} function t.m(self, a) return a end return t:m(1)")]
    [InlineData("local function f() return 1, 2 end local a, b = f() return a, b")]
    [InlineData("local function f() return 1 end f() return 'done'")]
    [InlineData("local a = 0 if true then a = 1 else a = 2 end return a")]
    [InlineData("local a = 0 if a == 0 then a = 1 elseif a == 1 then a = 2 else a = 3 end return a")]
    [InlineData("local a = 0 if a > 1 then a = 1 end return a")]
    [InlineData("local i = 0 while i < 5 do i = i + 1 end return i")]
    [InlineData("local i = 0 while true do i = i + 1 if i > 3 then break end end return i")]
    [InlineData("local i = 0 while i < 5 do i = i + 1 if i == 3 then continue end end return i")]
    [InlineData("local i = 0 repeat i = i + 1 until i >= 3 return i")]
    [InlineData("local i = 0 repeat i = i + 1 if i == 2 then continue end until i >= 4 return i")]
    [InlineData("local s = 0 for i = 1, 5 do s = s + i end return s")]
    [InlineData("local s = 0 for i = 10, 1, -2 do s = s + i end return s")]
    [InlineData("local s = 0 for i = 1, 10 do if i == 4 then break end s = s + i end return s")]
    [InlineData("local s = 0 for i = 1, 10 do if i % 2 == 0 then continue end s = s + i end return s")]
    [InlineData("local s = 0 for _, v in ipairs({ 1, 2, 3 }) do s = s + v end return s")]
    [InlineData("local s = 0 for k, v in pairs({ a = 1 }) do s = s + k + v end return s")]
    [InlineData("local s = 0 for _, v in ipairs({ 1, 2, 3 }) do if v == 2 then break end s = s + v end return s")]
    [InlineData("local s = 0 for _, v in ipairs({ 1, 2, 3 }) do if v == 2 then continue end s = s + v end return s")]
    [InlineData("local function f() return 1 end local g = function() return f() end return g()")]
    [InlineData("local x = 0 local function f() x = x + 1 return x end f() return f()")]
    [InlineData("local x = 1 local function f() local function g() return x end return g() end return f()()")]
    [InlineData("local fs = {} for i = 1, 3 do fs[i] = function() return i end end return fs[1]()")]
    [InlineData("local t = { f = function() return 1 end } return t.f()")]
    [InlineData("local a = 1 do local b = 2 a = a + b end return a")]
    [InlineData("local a = 1 local b = 2 return (a == 1 and b or a)")]
    [InlineData("local a = 1 local b = a > 0 and 'p' or 'n' return b")]
    [InlineData("local function f(a) if a then return 1 else return 2 end end return f(true)")]
    [InlineData("local function f(n) local s = 0 for i = 1, n do s = s + i end return s end return f(3)")]
    [InlineData("local i = 0 while i < 3 do local j = i i = i + 1 if j == 1 then break end end return i")]
    [InlineData("local s = 0 for i = 1, 3 do for j = 1, 3 do s = s + i * j end end return s")]
    [InlineData("local s = 0 for i = 1, 3 do if i == 2 then break end if i == 3 then s = 1 end s = s + i end return s")]
    [InlineData("local i = 0 repeat i = i + 1 if i == 3 then break end until false return i")]
    [InlineData("local i = 0 repeat for j = 1, 2 do end i = i + 1 until i >= 3 return i")]
    [InlineData("local total = 0 local trace = {} for i = 1, 5 do if i == 3 then break end total = total + i end trace[#trace + 1] = 'after' trace[#trace + 1] = total return table.concat(trace, ':')")]
    [InlineData("local a = 0 local b = 0 local done = false while not done do a = a + 1 for i = 1, 3 do b = b + i if b > 20 then done = true break end end end return a, b, done")]
    [InlineData("local m = '' for i = 1, 3 do for j = 1, 3 do if i == j then continue end m = m .. i * 10 + j end end return m")]
    [InlineData("local i = 0 while i < 10 do i = i + 1 if i == 3 then break end end local j = i * 2 return j")]
    [InlineData("local t = { 3, 4, 5 } local s = 0 local x repeat x = table.remove(t) if x then s = s + x end until x == nil return s")]
    public void Emit_SupportedSource_ShouldRoundTrip(string source)
    {
        AssertRoundTrips(source);
    }

    [Fact]
    public void Emit_EmptyProgram_ShouldStillProduceValidLuau()
    {
        AssertValidLuau(Emit(string.Empty));
    }

    [Fact]
    public void Emit_CapturedUpvalue_ShouldCompileToACapturedLocal()
    {
        const string source = "local x = 0 local function f() x = x + 1 return x end return f()";

        var emitted = Emit(source);

        // The closure mutates the local it captures, so both sides print the same
        // name and the box a lower-level capture would need never appears.
        Assert.Contains("local x", emitted, StringComparison.Ordinal);
        Assert.Contains("x = x + 1", emitted, StringComparison.Ordinal);
        Assert.DoesNotContain("[1]", emitted, StringComparison.Ordinal);

        AssertValidLuau(emitted);
    }

    // The lowering keeps the source name of a captured local, so the closure reads
    // `total` rather than a numbered box.
    [Fact]
    public void Emit_CapturedLocal_ShouldKeepItsSourceName()
    {
        const string source =
            "local total = 0 local function add(n) total = total + n return total end return add(2) + add(3)";

        var emitted = Emit(source);

        Assert.Contains("local total", emitted, StringComparison.Ordinal);
        Assert.Contains("total = total + ", emitted, StringComparison.Ordinal);

        AssertRoundTrips(source);
    }

    // Two `local x` at different depths are two variables, so the second one cannot
    // take the name of the first: the closure reading the outer `x` still has to
    // print the outer one.
    [Fact]
    public void Emit_CapturedLocalsSharingASourceName_ShouldKeepDistinctNames()
    {
        // `outer` is routed through a table so the inliner cannot resolve its
        // call site to the local closure and the closure survives optimization.
        const string source =
            "local x = 1 local fs = {} for i = 1, 2 do local x = i * 10 "
            + "fs[i] = function() return x end end "
            + "local function outer() return x end local os = { outer } return fs[1]() + fs[2]() + os[1]()";

        var declarations = EmitDeclarations(source);

        Assert.Contains("local x", declarations);
        Assert.Contains("local x_", declarations);

        AssertRoundTrips(source);
    }

    // `vN` and `aN` belong to the writer, so a captured local carrying one of those
    // source names keeps a numbered name instead of shadowing a temporary.
    [Fact]
    public void Emit_CapturedLocalNamedLikeATemporary_ShouldNotTakeTheWriterName()
    {
        const string source = "local v3 = 7 local function f() return v3 end return f()";

        var declarations = EmitDeclarations(source);

        Assert.DoesNotContain("local v3", declarations);
        Assert.Contains("local c0", declarations);

        AssertRoundTrips(source);
    }

    [Fact]
    public void Emit_Loops_ShouldUseStructuredControlFlow()
    {
        const string source = "local t = {} local s = 0 for i = 1, t[1] do s = s + i end while s > 0 do s = s - 1 end return s";

        var emitted = Emit(source);

        Assert.Contains("for ", emitted, StringComparison.Ordinal);
        Assert.Contains("while ", emitted, StringComparison.Ordinal);

        AssertValidLuau(emitted);
    }

    // A literal is bytes, so anything outside printable ASCII is escaped: written raw, a byte in
    // 0x7f..0xff is re-encoded as two when the source reaches the disk, and no longer reads back.
    [Fact]
    public void Emit_StringWithBytesOutsideAscii_ShouldEscapeThem()
    {
        const string source = "local s = \"\\255\\x01\" return s";

        var emitted = Emit(source);

        AssertValidLuau(emitted);

        Assert.Contains("\\xff", emitted, StringComparison.Ordinal);

        var loads = ParseLowerAndOptimizeIr(emitted).RootClosure.Blocks
            .SelectMany(block => block.Instructions)
            .OfType<Hydronium.Core.Instructions.LoadStringInstruction>()
            .Select(load => load.Value)
            .ToList();

        Assert.Contains("\u00ff\u0001", loads);
    }

    [Fact]
    public void Emit_NestedClosures_ShouldEmitOneFunctionPerClosure()
    {
        const string source =
            "local function a() local function b() return 1 end return b() end return function() return a() end";

        var emitted = Emit(source);

        Assert.Equal(3, CountOccurrences(emitted, "function"));

        AssertValidLuau(emitted);
    }

    [Fact]
    public void Emit_ClosedBranches_ShouldEmitElseInsteadOfDuplicatedCondition()
    {
        // The condition has to survive constant folding for the branch to be emitted.
        const string source = "local function f(c) local a if c then a = 1 else a = 2 end return a end return f(true)";

        var emitted = Emit(source);

        Assert.Equal(1, CountOccurrences(emitted, "if "));
        Assert.Contains("else", emitted, StringComparison.Ordinal);

        AssertValidLuau(emitted);
    }

    [Fact]
    public void Emit_ReusedEmitter_ShouldNotLeakStateBetweenClosures()
    {
        var emitter = new LuauEmitter();

        var first = emitter.Emit(ParseLowerAndOptimizeIr("local a = 1234 return a").RootClosure);
        var second = emitter.Emit(ParseLowerAndOptimizeIr("local a = 5678 return a").RootClosure);

        Assert.Contains("1234", first, StringComparison.Ordinal);
        Assert.DoesNotContain("1234", second, StringComparison.Ordinal);
        Assert.Contains("5678", second, StringComparison.Ordinal);

        AssertValidLuau(second);
    }

    [Fact]
    public void Emit_SingleUseLiterals_ShouldFoldIntoTheirUse()
    {
        const string source = "local t = {} t[1] = 'x' t.y = 3 return t";

        var emitted = Emit(source);

        // The stores fold back into the constructor, so the table is one literal.
        Assert.Contains("{ \"x\", y = 3 }", emitted, StringComparison.Ordinal);

        AssertValidLuau(emitted);
    }

    [Fact]
    public void Emit_SingleUseCalleeAndArgument_ShouldFoldIntoTheCall()
    {
        var emitted = Emit("print('hi')");

        Assert.Contains("print(\"hi\")", emitted, StringComparison.Ordinal);

        AssertValidLuau(emitted);
    }

    // A value read out of a table is an expression like any other: printing the
    // read where it is stored leaves the copy chain a local per statement behind.
    [Fact]
    public void Emit_ReadChain_ShouldFoldIntoTheStoreItFeeds()
    {
        var emitted = Emit("local u = { 10, 20, 30 } local t = {} t[u[2]] = u[3] print(t[20])");

        Assert.Contains("v1[v0[2]] = v0[3]", emitted, StringComparison.Ordinal);
        Assert.Contains("print(v1[20])", emitted, StringComparison.Ordinal);

        // The two tables get the two locals the closure declares: every read is
        // printed at its own use instead of in a local of its own.
        Assert.Contains("local v0 = { 10, 20, 30 }", emitted, StringComparison.Ordinal);
        Assert.Contains("local v1 = {}", emitted, StringComparison.Ordinal);
        Assert.Equal(2, CountOccurrences(emitted, "local "));

        AssertValidLuau(emitted);
    }

    [Fact]
    public void Emit_LiteralReceiver_ShouldStayInATemporary()
    {
        // `"abc":upper()` is not valid Luau, so a literal must never be folded
        // into a prefix position.
        var emitted = Emit("local s = 'abc' return s:upper()");

        Assert.DoesNotContain("\"abc\":", emitted, StringComparison.Ordinal);

        AssertValidLuau(emitted);
    }

    [Fact]
    public void Emit_GlobalRead_ShouldNotFoldAcrossACall()
    {
        // `hijack` reassigns `print`, so reading the global at the call site
        // would call the function the callee was not captured from.
        const string source =
            "local function hijack() print = function() end return 'hijacked' end print(hijack())";

        var emitted = Emit(source);

        Assert.Contains("= print", emitted, StringComparison.Ordinal);

        AssertValidLuau(emitted);
    }

    // The header declares the counter, so the value the preheader copied into it is
    // its initial value and the increment the back edge would need is dead.
    [Fact]
    public void Emit_NumericFor_ShouldFoldTheInitialValueIntoTheHeader()
    {
        var emitted = Emit("local t = {} local s = 0 for i = 1, t[1] do s = s + i end return s");

        Assert.Contains("for v2 = 1, v0 do", emitted, StringComparison.Ordinal);
        Assert.DoesNotContain("v2 = v2 + 1", emitted, StringComparison.Ordinal);

        AssertValidLuau(emitted);
    }

    // `local i, s, c = ipairs(t)` + `for k, v in i, s, c` is one header, and the
    // argument of the call is a table no one else reads, so it prints as a literal.
    [Fact]
    public void Emit_GenericFor_ShouldMoveTheIteratorIntoTheHeader()
    {
        var emitted = Emit("local s = 0 for _, v in ipairs({ 1, 2 }) do s = s + v end return s");

        Assert.Contains("in ipairs({ 1, 2 }) do", emitted, StringComparison.Ordinal);

        AssertValidLuau(emitted);
    }

    // A constructor whose table is only read once does not need a local: the table
    // is the expression the read consumes.
    [Fact]
    public void Emit_SingleUseConstructor_ShouldPrintAtItsRead()
    {
        var emitted = Emit("local t = { 1, 2 } return t");

        Assert.Contains("return { 1, 2 }", emitted, StringComparison.Ordinal);

        AssertValidLuau(emitted);
    }

    // The table a `for` iterates is a value like any other: nothing has to be
    // declared before the loop to hold it.
    [Fact]
    public void Emit_GenericForOverAConstructor_ShouldNotDeclareATemporary()
    {
        var emitted = Emit("for k, v in { 1, 2, 3 } do print(k, v) end");

        Assert.Contains("in { 1, 2, 3 }, nil, nil do", emitted, StringComparison.Ordinal);
        Assert.DoesNotContain("local ", emitted, StringComparison.Ordinal);

        AssertValidLuau(emitted);
    }

    // A string key that is an identifier prints as a field, and one that is not
    // (like a keyword) stays bracketed.
    [Fact]
    public void Emit_TableKey_ShouldPrintAsAFieldWhenItCan()
    {
        var emitted = Emit("local t = { a = 1, b = 2 } return t.a");

        Assert.Contains("{ a = 1, b = 2 }", emitted, StringComparison.Ordinal);

        var keyword = Emit("local t = { ['end'] = 1, ['two words'] = 2 } return t['end']");

        Assert.Contains("[\"end\"] = 1", keyword, StringComparison.Ordinal);
        Assert.Contains("[\"two words\"] = 2", keyword, StringComparison.Ordinal);

        AssertValidLuau(keyword);
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        var count = 0;

        for (var index = haystack.IndexOf(needle, StringComparison.Ordinal); index >= 0;
            index = haystack.IndexOf(needle, index + needle.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}