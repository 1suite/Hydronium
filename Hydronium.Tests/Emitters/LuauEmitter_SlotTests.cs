using Hydronium.Emitters.Luau;

using Loretta.CodeAnalysis;
using Loretta.CodeAnalysis.Lua;
using Loretta.CodeAnalysis.Lua.Syntax;

namespace Hydronium.Tests.Emitters;

/// Pins the locals the emitter declares. Luau allows 200 of them at a time, so a
/// function has to reuse the local a value no longer needs, while two values alive
/// at once keep one each.
public class LuauEmitter_SlotTests : TestBase
{
    private static readonly LuaParseOptions ParseOptions = Core.LuauFrontend.ParseOptions;

    private static string Emit(string source)
    {
        return new LuauEmitter().Emit(ParseLowerAndOptimizeIr(source).RootClosure);
    }

    private static CompilationUnitSyntax ParseLuau(string code)
    {
        return LuaSyntaxTree.ParseText(code, ParseOptions).GetCompilationUnitRoot();
    }

    private static List<string> DeclaredNames(CompilationUnitSyntax tree)
    {
        return [.. tree
            .DescendantNodes()
            .OfType<LocalVariableDeclarationStatementSyntax>()
            .SelectMany(declaration => declaration.Names)
            .Select(name => name.Name)];
    }

    // A block full of values that are dead as soon as they are read needs one
    // local, not one per value: 80 statements would otherwise declare 81.
    [Fact]
    public void Emit_ValuesThatAreDoneWith_ShouldShareOneLocal()
    {
        var source = "local u = {} "
            + string.Join(" ", Enumerable.Range(0, 80).Select(i => $"local x{i} = u[{i}] print(x{i}) print(x{i})"))
            + " return";

        var emitted = Emit(source);
        var names = DeclaredNames(ParseLuau(emitted));

        Assert.InRange(names.Count, 1, 3);
        Assert.Equal(160, CountOccurrences(emitted, "print("));

        AssertValidLuau(emitted);
    }

    // The value a loop carries outlives every value inside its body, so it cannot
    // take the local of one that is only alive while the body runs.
    [Fact]
    public void Emit_ValuesAliveTogether_ShouldEachHaveTheirOwnLocal()
    {
        const string source =
            "local u = {} local acc, n = '', 0 "
            + "while n < 3 do local x = u[n] print(x) print(x) acc = acc .. n n = n + 1 end return acc";

        var emitted = Emit(source);
        var names = DeclaredNames(ParseLuau(emitted));

        // The table, the counter, the accumulator and the value the body reads.
        Assert.Equal(4, names.Count);
        Assert.Equal(4, names.Distinct().Count());

        AssertValidLuau(emitted);
    }

    // Nothing is declared where the text holds no value at all.
    [Fact]
    public void Emit_ProgramWithoutValues_ShouldDeclareNoLocal()
    {
        var emitted = Emit("for k, v in { 1, 2, 3 } do print(k, v) end");

        Assert.Empty(DeclaredNames(ParseLuau(emitted)));

        AssertValidLuau(emitted);
    }

    // Luau caps a closure at 200 active locals, so going over has to fail loudly
    // instead of emitting code Luau would refuse to load. 199 values alive at once,
    // plus the two tables, make 201.
    [Fact]
    public void Emit_MoreThan200LocalsInAClosure_ShouldThrow()
    {
        var source = ManyLiveValues(199);
        var tree = LuaSyntaxTree.ParseText(source, ParseOptions).GetCompilationUnitRoot();
        var ir = Core.LuauFrontend.Lower(tree);

        var exception = Assert.Throws<InvalidOperationException>(() => new LuauEmitter().Emit(ir.RootClosure));

        Assert.Contains("200", exception.Message);
    }

    // The cap is inclusive: exactly 200 active locals is still loadable.
    [Fact]
    public void Emit_Exactly200LocalsInAClosure_ShouldEmit()
    {
        var source = ManyLiveValues(198);
        var tree = LuaSyntaxTree.ParseText(source, ParseOptions).GetCompilationUnitRoot();
        var ir = Core.LuauFrontend.Lower(tree);

        var emitted = new LuauEmitter().Emit(ir.RootClosure);

        Assert.Equal(200, DeclaredNames(ParseLuau(emitted)).Count);

        AssertValidLuau(emitted);
    }

    // The cap applies per closure: a nested function over the limit throws too.
    [Fact]
    public void Emit_MoreThan200LocalsInANestedClosure_ShouldThrow()
    {
        var source = $"local function f() {ManyLiveValues(199)} end return f";
        var tree = LuaSyntaxTree.ParseText(source, ParseOptions).GetCompilationUnitRoot();
        var ir = Core.LuauFrontend.Lower(tree);

        Assert.Throws<InvalidOperationException>(() => new LuauEmitter().Emit(ir.RootClosure));
    }

    // Locals pop when their scope ends, so hundreds of captured locals each declared
    // in their own `if` arm stay well under the cap.
    [Fact]
    public void Emit_ManyLocalsInSeparateScopes_ShouldEmit()
    {
        var source = "local u = {} local fs = {} "
            + string.Join(
                " ",
                Enumerable.Range(0, 249).Select(i => $"if u[{i % 2}] then local x{i} = u[{i}] fs[{i}] = function() return x{i} end end"))
            + " return fs";
        var tree = LuaSyntaxTree.ParseText(source, ParseOptions).GetCompilationUnitRoot();
        var ir = Core.LuauFrontend.Lower(tree);

        var emitted = new LuauEmitter().Emit(ir.RootClosure);

        Assert.Empty(ParseLuau(emitted).DescendantNodes().OfType<DoStatementSyntax>());

        AssertValidLuau(emitted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Emit_CapturesWithTheSameLifetime_ShouldShareScopes(bool minify)
    {
        // 220 captures need early releases, but each pair dies at the same closure load.
        var source = "local fs = {} " + string.Join(" ", Enumerable.Range(0, 110).Select(i =>
            $"local x{i} = read() local y{i} = read() fs[{i}] = function() return x{i}, y{i} end")) + " return fs";
        var emitted = new LuauEmitter { Minify = minify }.Emit(ParseLowerAndOptimizeIr(source).RootClosure);
        var tree = ParseLuau(emitted);
        var scopes = tree.DescendantNodes().OfType<DoStatementSyntax>().ToList();

        // One group of at most 198 cells has to close before declaring the rest.
        Assert.Single(scopes);
        Assert.All(scopes, scope => Assert.Empty(scope.Ancestors().OfType<DoStatementSyntax>()));
        Assert.Equal(110, tree.DescendantNodes().OfType<AnonymousFunctionExpressionSyntax>().Count());

        AssertValidLuau(emitted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Emit_WideCallOrVariadicHelper_ShouldNotKeepEarlierCapturesActive(bool variadic)
    {
        // A 60-argument call needs 61 registers. The variadic helper declares
        // two loop variables. Neither fits behind 197 active cells and two slots.
        string call = variadic ? "foo({...})" : $"foo({string.Join(',', Enumerable.Repeat(1, 60))})";
        var source = "local fs = {} " + string.Join(" ", Enumerable.Range(0, 201).Select(i =>
            $"do local x = read() {(i == 196
                ? call
                : "")} fs[{i}] = function() return x end end")) + " return fs";
        var emitted = Emit(source);
        var scopes = ParseLuau(emitted).DescendantNodes().OfType<DoStatementSyntax>();

        Assert.Contains(scopes, scope => scope.Span.End < emitted.IndexOf("foo(", StringComparison.Ordinal));

        AssertValidLuau(emitted);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Emit_BranchCaptures_ShouldLeaveRoomForTemporaries(bool variadic, bool minify)
    {
        // Each arm fits the local budget alone, but not with the helper or call frame.
        string call = variadic ? "foo({...})" : $"foo({string.Join(',', Enumerable.Repeat(1, 60))})";
        string arm = string.Join(" ", Enumerable.Range(0, 197).Select(i =>
            $"do local x = read() {(i == 196 ? call : "")} fs[{i}] = function() return x end end"));
        string source = $"local fs = {{}} if cond then {arm} else {arm} end return fs";
        var emitted = new LuauEmitter { Minify = minify }.Emit(ParseLowerAndOptimizeIr(source).RootClosure);

        var scopes = ParseLuau(emitted).DescendantNodes().OfType<DoStatementSyntax>().ToList();
        int first = emitted.IndexOf("foo(", StringComparison.Ordinal);
        int second = emitted.LastIndexOf("foo(", StringComparison.Ordinal);

        Assert.Contains(scopes, scope => scope.Span.End < first);
        Assert.Contains(scopes, scope => scope.Span.Start > first && scope.Span.End < second);

        AssertValidLuau(emitted);
    }

    [Fact]
    public void Writer_VariadicAppend_ShouldCountBothLoopLocals()
    {
        var closure = new Core.Closure(0, false, null);
        var writer = new LuauWriter();
        var locals = Enumerable.Range(0, 199).Select(i => new Core.Variable($"x{i}")).ToArray();

        var exception = Assert.Throws<InvalidOperationException>(() =>
        {
            using var frame = writer.WriteClosure(closure, [closure.AssociatedBlock], destination: null);
            writer.PreDeclareVariables(locals);
            writer.WriteAppendListVariadic(locals[0]);
        });

        Assert.Contains("201", exception.Message);
    }

    // Captured locals are the hard case: each one keeps its register until the
    // scope that declared it ends, so 201 of them alive at once cannot be scoped
    // away and have to fail loudly.
    [Fact]
    public void Emit_MoreThan200CapturedLocalsInAClosure_ShouldThrow()
    {
        var source = ManyCapturedValues(201);
        var tree = LuaSyntaxTree.ParseText(source, ParseOptions).GetCompilationUnitRoot();
        var ir = Core.LuauFrontend.Lower(tree);

        var exception = Assert.Throws<InvalidOperationException>(() => new LuauEmitter().Emit(ir.RootClosure));

        Assert.Contains("200", exception.Message);
    }

    // `count` values alive at the same time, plus the two tables around them.
    // Each value is read twice (once printed, once returned) so the emitter
    // cannot fold it away, and indexing a table keeps it off the constant path.
    private static string ManyLiveValues(int count)
    {
        return "local u = {} local t = {} t[1] = 1 "
            + string.Join(" ", Enumerable.Range(0, count).Select(i => $"local x{i} = u[{i}] print(x{i})"))
            + " return { t, " + string.Join(", ", Enumerable.Range(0, count).Select(i => $"x{i}")) + " }";
    }

    // `count` locals read by a nested closure, so each is captured as an upvalue.
    private static string ManyCapturedValues(int count)
    {
        return "local u = {} "
            + string.Join(" ", Enumerable.Range(0, count).Select(i => $"local x{i} = u[{i}]"))
            + " local function cap() return "
            + string.Join(" + ", Enumerable.Range(0, count).Select(i => $"x{i}"))
            + " end return cap";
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

    private static void AssertValidLuau(string source)
    {
        var syntaxTree = LuaSyntaxTree.ParseText(source, ParseOptions);
        var errors = syntaxTree
            .GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        Assert.Empty(errors);
    }
}