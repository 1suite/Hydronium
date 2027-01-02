using Hydronium.Core;
using Hydronium.Core.Instructions;
using Hydronium.Emitters.Luau;

namespace Hydronium.Tests.Emitters;

public sealed class LuauEmitter_ReadabilityTests : TestBase
{
    [Fact]
    public void Emit_BlockCommentsFalse_ShouldOmitBlockMarkers()
    {
        var ir = ParseLowerAndOptimizeIr("local x = 1 + 2 return x");
        var emitted = new LuauEmitter { BlockComments = false }.Emit(ir.RootClosure);

        Assert.DoesNotContain("--; B", emitted);
        Assert.Contains("return 3", emitted);
    }

    [Fact]
    public void Emit_ReuseRegisterSlotsFalse_ShouldKeepDistinctLocals()
    {
        var ir = ParseLowerAndOptimizeIr("""
            local a = foo()
            g1 = a
            g2 = a
            local b = bar()
            g3 = b
            g4 = b
            return
            """);

        var packed = new LuauEmitter { BlockComments = false, ReuseRegisterSlots = true }.Emit(ir.RootClosure);
        var unpacked = new LuauEmitter { BlockComments = false, ReuseRegisterSlots = false }.Emit(ir.RootClosure);

        Assert.Contains("v0 = bar()", packed);
        Assert.Contains("local v0 = foo()", unpacked);
        Assert.Contains("local v1 = bar()", unpacked);
    }

    [Fact]
    public void Emit_PreserveVariableNamesTrue_ShouldKeepSemanticNamesAndDeduplicate()
    {
        var closure = new Closure(argumentCount: 0, variadicArgumentPresent: false, parent: null);
        var block = closure.AssociatedBlock;
        var first = block.CreateVariable("tweenService");
        var second = block.CreateVariable("tweenService");
        var keyword = block.CreateVariable("end");

        block.InstructionEmitter.GetGlobal("a", first);
        block.InstructionEmitter.GetGlobal("b", second);
        block.InstructionEmitter.GetGlobal("c", keyword);
        block.InstructionEmitter.SetGlobal(first, "g1");
        block.InstructionEmitter.SetGlobal(second, "g2");
        block.InstructionEmitter.SetGlobal(keyword, "g3");
        block.InstructionEmitter.Return([first, second, keyword], usesVariadic: false);

        var emitted = new LuauEmitter { BlockComments = false, PreserveVariableNames = true, ReuseRegisterSlots = false }.Emit(closure);

        Assert.Contains("local tweenService = a", emitted);
        Assert.Contains("local tweenService_2 = b", emitted);
        Assert.DoesNotContain("local end ", emitted);
    }

    [Fact]
    public void Emit_PreferLocalFunctionsTrue_ShouldEmitLocalFunctionDeclaration()
    {
        var ir = ParseLowerAndOptimizeIr("""
            local f = function(x)
                return x + 1
            end
            return f
            """);

        var emitted = new LuauEmitter { BlockComments = false, PreferLocalFunctions = true, ReuseRegisterSlots = false }.Emit(ir.RootClosure);

        Assert.Contains("local function v0(a0)", emitted);
        Assert.DoesNotContain("local v0 = function(", emitted);
    }

    [Fact]
    public void Emit_CleanNegativeLiteralsTrue_ShouldOmitParensOnDirectAssignment()
    {
        var closure = new Closure(argumentCount: 0, variadicArgumentPresent: false, parent: null);
        var block = closure.AssociatedBlock;
        var num = block.CreateVariable("offset");
        block.InstructionEmitter.LoadNumber(-250, num);
        block.InstructionEmitter.SetGlobal(num, "offset");
        block.InstructionEmitter.SetGlobal(num, "offset2");
        block.InstructionEmitter.Return([], usesVariadic: false);

        var emitted = new LuauEmitter { BlockComments = false, CleanNegativeLiterals = true }.Emit(closure);

        Assert.Contains("-250", emitted);
        Assert.DoesNotContain("(-250)", emitted);
    }

    [Fact]
    public void Emit_SimplifyNegatedConditions_CollapsesDoubleNegationInFlippedIf()
    {
        const string source = """
            if not check() then
            else
                print("ok")
            end
            """;

        var defaultIr = ParseLowerAndOptimizeIr(source);
        var defaultEmitted = new LuauEmitter { BlockComments = false }.Emit(defaultIr.RootClosure);

        var simplifiedIr = ParseLowerAndOptimizeIr(source);
        var simplifiedEmitted = new LuauEmitter { BlockComments = false, SimplifyNegatedConditions = true }.Emit(simplifiedIr.RootClosure);

        Assert.Contains("if not (not check()) then", defaultEmitted);
        Assert.Contains("if check() then", simplifiedEmitted);
        Assert.DoesNotContain("not (not", simplifiedEmitted);
    }

    [Fact]
    public void Emit_InlineVariadicCalls_FoldsCalleeAndChainedVariadicCall()
    {
        static Closure BuildClosure()
        {
            var closure = new Closure(argumentCount: 0, variadicArgumentPresent: false, parent: null);
            var block = closure.AssociatedBlock;
            var loadstring = block.CreateVariable("loadstring");
            var game = block.CreateVariable("game");
            var url = block.CreateVariable("url");
            var chunk = block.CreateVariable("chunk");

            block.InstructionEmitter.GetGlobal("loadstring", loadstring);
            block.InstructionEmitter.GetGlobal("game", game);
            block.InstructionEmitter.LoadString("https://example.com/a.lua", url);
            block.InstructionEmitter.NameCall(game, "HttpGet", [url], [], usesVariadic: false, setsVariadic: true);
            block.InstructionEmitter.Call(loadstring, [], [chunk], usesVariadic: true, setsVariadic: false);
            block.InstructionEmitter.Call(chunk, [], [], usesVariadic: false, setsVariadic: false);
            block.InstructionEmitter.Return([], usesVariadic: false);
            return closure;
        }

        var defaultEmitted = new LuauEmitter { BlockComments = false }.Emit(BuildClosure());
        var inlinedEmitted = new LuauEmitter
        {
            BlockComments = false,
            ReuseRegisterSlots = false,
            InlineVariadicCalls = true,
        }.Emit(BuildClosure());

        Assert.Contains("v0 = loadstring", defaultEmitted);
        Assert.Contains("loadstring(game:HttpGet(\"https://example.com/a.lua\"))()", inlinedEmitted);
        Assert.DoesNotContain("v0 = loadstring", inlinedEmitted);
    }

    [Fact]
    public void Emit_WriteStatement_PrependsSemicolonForNonMinifiedParenCall()
    {
        var closure = new Closure(argumentCount: 0, variadicArgumentPresent: false, parent: null);
        var block = closure.AssociatedBlock;
        var a = block.CreateVariable("a");
        var writer = new LuauWriter { Minify = false };

        using (writer.WriteClosure(closure, [block], destination: null))
        {
            writer.WriteGetGlobal("a", a);
            writer.WriteCustomCall("(f)", [], []);
        }

        var emitted = writer.ToString();
        Assert.Contains(";(f)()", emitted);
    }

    [Fact]
    public void Emit_UnifyCellNames_UsesUnifiedVPoolInsteadOfUnderscoreStacking()
    {
        var root = new Closure(argumentCount: 0, variadicArgumentPresent: false, parent: null);
        var c1 = new Cell("c0", root);
        var c2 = new Cell("c0", root);
        var block = root.AssociatedBlock;
        var v1 = block.CreateVariable("x");
        var v2 = block.CreateVariable("y");
        var r1 = block.CreateVariable("r1");
        var r2 = block.CreateVariable("r2");

        block.InstructionEmitter.LoadNumber(1, v1);
        block.InstructionEmitter.SetCell(c1, v1);
        block.InstructionEmitter.LoadNumber(2, v2);
        block.InstructionEmitter.SetCell(c2, v2);
        block.InstructionEmitter.LoadCell(c1, r1);
        block.InstructionEmitter.LoadCell(c2, r2);
        block.InstructionEmitter.Return([r1, r2], usesVariadic: false);

        var defaultEmitted = new LuauEmitter { BlockComments = false, ReuseRegisterSlots = false }.Emit(root);
        var unifiedEmitted = new LuauEmitter
        {
            BlockComments = false,
            ReuseRegisterSlots = false,
            UnifyCellNames = true,
        }.Emit(root);

        Assert.Contains("c0_", defaultEmitted);
        Assert.DoesNotContain("c0", unifiedEmitted);
        Assert.DoesNotContain("c0_", unifiedEmitted);
        Assert.Contains("v0", unifiedEmitted);
        Assert.Contains("v1", unifiedEmitted);
    }

    [Fact]
    public void Emit_InlineCellDeclarations_InlinesFirstStoreAndGroupsPreDeclaredCells()
    {
        var root = new Closure(argumentCount: 0, variadicArgumentPresent: false, parent: null);
        var c1 = new Cell("c0", root);
        var block = root.AssociatedBlock;
        var initVal = block.CreateVariable("initVal");
        var child = new Closure(argumentCount: 0, variadicArgumentPresent: false, parent: null);
        child.Upvalues.Add(c1);
        var childRead = child.AssociatedBlock.CreateVariable("cr");
        child.AssociatedBlock.InstructionEmitter.LoadCell(c1, childRead);
        child.AssociatedBlock.InstructionEmitter.Return([childRead], usesVariadic: false);
        var fnVar = block.CreateVariable("fn");

        block.InstructionEmitter.LoadBoolean(false, initVal);
        block.InstructionEmitter.SetCell(c1, initVal);
        block.InstructionEmitter.LoadClosure(child, fnVar);
        block.InstructionEmitter.Return([fnVar], usesVariadic: false);

        var emitted = new LuauEmitter
        {
            BlockComments = false,
            ReuseRegisterSlots = false,
            UnifyCellNames = true,
            InlineCellDeclarations = true,
        }.Emit(root);

        Assert.Contains("local v0 = false", emitted);
        Assert.DoesNotContain("local v0\n", emitted);
    }

    [Fact]
    public void Emit_SimplifyNegatedConditions_FlipsEqualityOperators()
    {
        const string source = """
            if a == b then
            else
                print("neq")
            end
            if a ~= b then
            else
                print("eq")
            end
            """;

        var ir = ParseLowerAndOptimizeIr(source);
        var emitted = new LuauEmitter { BlockComments = false, SimplifyNegatedConditions = true }.Emit(ir.RootClosure);

        Assert.Contains("if a ~= b then", emitted);
        Assert.Contains("if a == b then", emitted);
        Assert.DoesNotContain("not (a == b)", emitted);
        Assert.DoesNotContain("not (a ~= b)", emitted);
    }

    [Fact]
    public void Emit_OmitTrailingBareReturn_OmitsVoidTailReturnOnlyWhenEnabled()
    {
        const string source = """
            print("hello")
            """;

        var defaultIr = ParseLowerAndOptimizeIr(source);
        var defaultEmitted = new LuauEmitter { BlockComments = false }.Emit(defaultIr.RootClosure);

        var trimmedIr = ParseLowerAndOptimizeIr(source);
        var trimmedEmitted = new LuauEmitter { BlockComments = false, OmitTrailingBareReturn = true }.Emit(trimmedIr.RootClosure);

        Assert.Contains("return", defaultEmitted);
        Assert.DoesNotContain("return", trimmedEmitted);
    }
}