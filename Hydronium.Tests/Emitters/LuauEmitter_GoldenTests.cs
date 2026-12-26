using Hydronium.Emitters.Luau;

namespace Hydronium.Tests.Emitters;

/// Pins the exact source the emitter produces for a few programs. A behaviour
/// regression (a branch emitted in the wrong order, a lost copy, a loop that
/// stops guarding its exit) changes this text, while the structural checks in
/// <see cref="LuauEmitter_ControlFlowTests"/> only see the shape of it.
public class LuauEmitter_GoldenTests : TestBase
{
    private static string Emit(string source)
    {
        return new LuauEmitter().Emit(ParseLowerAndOptimizeIr(source).RootClosure);
    }

    private static void AssertEmits(string source, string expected)
    {
        var actual = Emit(source).ReplaceLineEndings("\n").TrimEnd();

        Assert.Equal(expected.ReplaceLineEndings("\n").TrimEnd(), actual);
    }

    // A generic `for` always materializes iterator/state/control, and the state and
    // control of a table are both `nil`. Common subexpression elimination merges the
    // two `nil` loads, and the table is rebuilt as a literal by its constructor.
    [Fact]
    public void Emit_GenericForOverATable_ShouldPrintNilStateAndControl()
    {
        AssertEmits(
            "for k, v in { 1, 2, 3 } do print(k, v) end",
            """
            --; B0
            --; B1
            for v0, v1 in { 1, 2, 3 }, nil, nil do
                --; B2
                print(v0, v1)
            end
            --; B3
            return
            """);
    }

    // The counter is declared by the header, the initial value is folded out of
    // the preheader and the increment the back edge needs is dead, so the whole
    // loop collapses to the source-level shape.
    [Fact]
    public void Emit_NumericForWithBreak_ShouldKeepTheExitAfterTheLoop()
    {
        AssertEmits(
            "local s = 0 for i = 1, 5 do if i == 3 then break end s = s + i end return s",
            """
            --; B0
            local v0 = 0
            --; B1
            for v1 = 1, 5 do
                --; B2
                if v1 == 3 then
                    break
                end
                --; B3
                v0 = v0 + v1
            end
            --; B4
            return v0
            """);
    }

    // `repeat ... until cond` is emitted as `while true`, and since the loop is the
    // last statement of the function, its exit condition returns directly.
    [Fact]
    public void Emit_RepeatUntil_ShouldRecheckTheConditionBeforeLooping()
    {
        AssertEmits(
            "local i = 0 repeat i = i + 1 until i >= 3 return i",
            """
            local v0
            --; B0
            local v1 = 0
            while true do
                --; B1
                v1 = v1 + 1
                v0 = v1
                if v1 >= 3 then
                    --; B2
                    return v1
                end
                --; B3
                v1 = v0
            end
            """);
    }

    // `#t` observes the contents of a table, so every append after a write has to
    // recompute the length instead of reusing the one taken before the write.
    [Fact]
    public void Emit_LengthReadAfterTableWrite_ShouldRecomputeTheLength()
    {
        AssertEmits(
            "local trace = {} trace[#trace + 1] = 'a' trace[#trace + 1] = 'b' return #trace",
            """
            --; B0
            local v0 = {}
            v0[#v0 + 1] = "a"
            v0[#v0 + 1] = "b"
            return #v0
            """);
    }

    // Captured locals become a box that both closures share, so a write in the
    // nested closure is visible to the enclosing one.
    [Fact]
    public void Emit_CapturedLocal_ShouldBeSharedThroughItsLocal()
    {
        // A Lua local is captured by reference, so the closure and the code around
        // it read the same variable: no box, and the source name survives. The
        // plain `f()` statement is inlined by the local function inliner; the tail
        // call `return f()` sets the variadic results and stays a call.
        AssertEmits(
            "local x = 0 local function f() x = x + 1 return x end f() return f()",
            """
            --; B0
            local x = 0
            local v0 = function()
                --; B0
                x = x + 1
                return x
            end
            x = x + 1
            return v0()
            """);
    }

    // Everything the emitter folds shows up here at once: the table constructor
    // becomes a literal, both loops keep their header, `ipairs` moves into the
    // generic for, the local `sum` is inlined as a loop, and no temporary is
    // declared at the top of the closure.
    [Fact]
    public void Emit_FoldedProgram_ShouldNotNeedHoistedTemporaries()
    {
        AssertEmits(
            """
            local function sum(n)
                local total = 0
                for i = 1, n do
                    total = total + i
                end
                return total
            end
            local t = { 1, 2, 3 }
            local s = 0
            for _, v in ipairs(t) do
                s = s + v
            end
            return sum(3) + s
            """,
            """
            local v0
            --; B0
            local v1 = 0
            --; B1
            for v2, v3 in ipairs({ 1, 2, 3 }) do
                --; B2
                v1 = v1 + v3
            end
            --; B3
            v0 = 0
            --; B4
            for v4 = 1, 3 do
                --; B5
                v0 = v0 + v4
            end
            --; B6
            return v0 + v1
            """);
    }

    // The `ipairs(t)` call is folded into the header of the second loop, so it
    // prints after the `s = 0` a preceding block ends with. `t` is read by that
    // header, which means the write to `s` cannot take the local holding `t`.
    [Fact]
    public void Emit_ValueReadByAForHeader_ShouldKeepItsOwnLocal()
    {
        AssertEmits(
            """
            local fs = {}
            for i = 1, 4 do
                local j = i * 2
                fs[i] = function() return j end
            end
            local s = 0
            for _, f in ipairs(fs) do
                s = s + f()
            end
            return s
            """,
            """
            local v0
            --; B0
            local v1 = {}
            --; B1
            for v2 = 1, 4 do
                --; B2
                local j = v2 * 2
                v0 = function()
                    --; B0
                    return j
                end
                v1[v2] = v0
            end
            --; B3
            v0 = 0
            --; B4
            for v3, v4 in ipairs(v1) do
                --; B5
                v0 = v0 + v4()
            end
            --; B6
            return v0
            """);
    }

    // A call whose single result is read once prints at that read: no temporary
    // local is stored for it.
    [Fact]
    public void Emit_SingleUseCallResult_ShouldInlineIntoTheRead()
    {
        AssertEmits(
            "return string.rep(\"ab\", 3)",
            """
            --; B0
            return string.rep("ab", 3)
            """);
    }

    [Fact]
    public void Emit_RepeatedParameter_ShouldNotNeedACopy()
    {
        AssertEmits(
            "return function(p) print(p) return p end",
            """
            --; B0
            local v0 = function(a0)
                --; B0
                print(a0)
                return a0
            end
            return v0
            """);
    }

    // A result read more than once keeps its local: the call must run only once.
    [Fact]
    public void Emit_MultiUseCallResult_ShouldKeepItsLocal()
    {
        AssertEmits(
            """
            local x = math.random(1, 10)
            print(x)
            return x
            """,
            """
            --; B0
            local v0 = math.random(1, 10)
            print(v0)
            return v0
            """);
    }

    // A multi-result call cannot become a single expression, so it stays an
    // assignment of its own.
    [Fact]
    public void Emit_MultiResultCall_ShouldStayAnAssignment()
    {
        AssertEmits(
            """
            local a, b = string.find("hello", "l")
            return a + b
            """,
            """
            --; B0
            local v0, v1 = string.find("hello", "l")
            return v0 + v1
            """);
    }
}