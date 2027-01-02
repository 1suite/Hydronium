using Hydronium.Core;
using Hydronium.Emitters.Luau;

namespace Hydronium.Tests.Emitters;

/// Drives <see cref="LuauWriter"/> directly, so the shapes it decides on its own stay
/// pinned: an arm that prints nothing loses its `else` line, and an if whose first arm
/// is the empty one reads better negated. A lowered program only reaches those arms
/// through large inputs, which is why they are checked here instead of the emitter.
public class LuauWriter_ShapeTests
{
    private sealed record Pieces(
        LuauWriter Writer,
        BasicBlock Entry,
        BasicBlock Other,
        Variable Condition,
        Variable Value);

    private static string Write(bool blockComments, Action<Pieces> body, Action<Pieces>? before = null)
    {
        var closure = new Closure(argumentCount: 0, variadicArgumentPresent: false, parent: null);
        var entry = new BasicBlock(closure, scope: null);
        var other = new BasicBlock(closure, scope: null);
        var condition = new Variable("condition");
        var value = new Variable("value");

        var writer = new LuauWriter { BlockComments = blockComments };

        using (writer.WriteClosure(closure, [entry, other], destination: null))
        {
            before?.Invoke(new Pieces(writer, entry, other, condition, value));

            using (writer.WriteBlock(entry))
            {
                body(new Pieces(writer, entry, other, condition, value));
            }
        }

        return writer.ToString().ReplaceLineEndings("\n").TrimEnd();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WriteBlock_AnnotatedBlock_ShouldCarryTheAnnotationOnlyUnderBlockComments(bool blockComments)
    {
        // A consumer marks the blocks it injected, and the writer prints the mark ahead of them so a
        // dump says which code came from where. The marker is the consumer's, not the writer's, and it
        // is a debugging aid: decompiled output carries none of them.
        string text = Write(
            blockComments,
            pieces => pieces.Writer.WriteLoadBoolean(true, pieces.Value),
            before: pieces => pieces.Entry.Comments.Add("<opaque:bogus>"));

        Assert.Equal(blockComments, text.Contains("-- <opaque:bogus>", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WriteEndBlock_EmptyElseArm_ShouldDropTheElseLine(bool blockComments)
    {
        // The arm the `else` opens writes nothing, so neither it nor its header stays.
        // With block markers on, the arm still carries nothing but a comment.
        string text = Write(
            blockComments,
            pieces =>
            {
                pieces.Writer.WriteJumpIf(pieces.Condition, pieces.Entry, pieces.Other);
                pieces.Writer.WriteLoadBoolean(true, pieces.Value);
                pieces.Writer.WriteElseHeader();
                pieces.Writer.WriteEndBlock();
            });

        Assert.DoesNotContain("else", text);
        Assert.Contains("end", text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WriteEndBlock_EmptyThenArm_ShouldNegateTheCondition(bool blockComments)
    {
        // The arm that prints takes the place of the empty one, under the negated
        // condition, so the `if` still guards the same statements.
        string text = Write(
            blockComments,
            pieces =>
            {
                pieces.Writer.WriteJumpIf(pieces.Condition, pieces.Entry, pieces.Other);
                pieces.Writer.WriteElseHeader();
                pieces.Writer.WriteLoadBoolean(true, pieces.Value);
                pieces.Writer.WriteEndBlock();
            });

        Assert.DoesNotContain("else", text);
        Assert.Contains("if not ", text);
        Assert.Contains("true", text);
    }

    [Fact]
    public void WriteEndBlock_BothArmsEmpty_ShouldDropTheWholeIf()
    {
        string text = Write(
            blockComments: false,
            pieces =>
            {
                pieces.Writer.WriteJumpIf(pieces.Condition, pieces.Entry, pieces.Other);
                pieces.Writer.WriteEndBlock();
            });

        Assert.DoesNotContain("if ", text);
        Assert.DoesNotContain("end", text);
    }

    [Fact]
    public void WriteEndBlock_ElseArmThatPrints_ShouldKeepTheElse()
    {
        string text = Write(
            blockComments: false,
            pieces =>
            {
                pieces.Writer.WriteJumpIf(pieces.Condition, pieces.Entry, pieces.Other);
                pieces.Writer.WriteLoadBoolean(false, pieces.Value);
                pieces.Writer.WriteElseHeader();
                pieces.Writer.WriteLoadBoolean(true, pieces.Value);
                pieces.Writer.WriteEndBlock();
            });

        Assert.Contains("else", text);
        Assert.DoesNotContain("if not ", text);
    }

    [Fact]
    public void WriteLoadInteger_ShouldEmitValidLuauLiteralWithoutSuffix()
    {
        string text = Write(
            blockComments: false,
            pieces =>
            {
                pieces.Writer.WriteLoadInteger(42, pieces.Value);
                pieces.Writer.WriteLoadInteger(-7, pieces.Condition);
            });

        Assert.Contains("= 42", text);
        Assert.Contains("= (-7)", text);
        Assert.DoesNotContain("42i", text);
        Assert.DoesNotContain("-7i", text);
    }
}