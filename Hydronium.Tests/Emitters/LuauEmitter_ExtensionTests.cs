using Hydronium.Core;
using Hydronium.Core.Instructions;
using Hydronium.Emitters.Luau;

namespace Hydronium.Tests.Emitters;

/// An instruction the emitter does not ship with is written by the writer registered for its
/// type. These cover the registration itself: the text it produces, inheritance lookup, and the
/// error kept for an instruction nobody registered.
public class LuauEmitter_ExtensionTests : TestBase
{
    private const string Source = """
        local a = someGlobal
        local b = a + 1
        return b
        """;

    [Fact]
    public void Emit_ShouldWriteAnInstructionWhoseTypeWasRegistered()
    {
        var ir = ParseLowerAndOptimizeIr(Source);
        Insert(ir);

        var emitted = new LuauEmitter()
            .RegisterInstructionWriter<HashInstruction>((writer, instruction) =>
                writer.WriteCustomCall("__custom_hash", [instruction.Plaintext], [instruction.Destination]))
            .Emit(ir.RootClosure);

        Assert.Contains("__custom_hash(", emitted);
    }

    [Fact]
    public void Emit_ShouldWriteALiteralArgumentOfARegisteredInstruction()
    {
        var ir = ParseLowerAndOptimizeIr(Source);
        Insert(ir);

        var emitted = new LuauEmitter()
            .RegisterInstructionWriter<HashInstruction>((writer, instruction) =>
                writer.WriteCustomCall(
                    "__custom_hash",
                    [instruction.Plaintext, LuauArgument.Literal("\"key\"")],
                    [instruction.Destination]))
            .Emit(ir.RootClosure);

        Assert.Contains("__custom_hash(", emitted);
        Assert.Contains("\"key\"", emitted);
    }

    [Fact]
    public void Emit_ShouldUseTheWriterRegisteredForABaseType()
    {
        var ir = ParseLowerAndOptimizeIr(Source);
        Insert(ir);

        var emitted = new LuauEmitter()
            .RegisterInstructionWriter<Instruction>((
                writer,
                _) => writer.WriteCustomCall("__base_hash", [], []))
            .Emit(ir.RootClosure);

        Assert.Contains("__base_hash(", emitted);
    }

    [Fact]
    public void Emit_ShouldThrowAnInstructionNobodyRegistered()
    {
        var ir = ParseLowerAndOptimizeIr(Source);
        Insert(ir);

        var exception = Assert.Throws<NotSupportedException>(() => new LuauEmitter().Emit(ir.RootClosure));

        Assert.Contains("HashInstruction", exception.Message);
    }

    // Puts the instruction where a pass would: producing a value that an existing instruction then
    // reads, so SSA destruction has no reason to drop it.
    private static void Insert(LuauIR ir)
    {
        var block = ir.EntryBlock;
        var binary = block.Instructions.OfType<BinaryInstruction>().Single();
        var plaintext = binary.Left;
        var destination = new Variable("temp_custom_hash");
        var instruction = new HashInstruction(plaintext, destination, block);

        plaintext.AddReadLocation(instruction);
        destination.Finalize(instruction);

        block.Instructions.Insert(block.Instructions.IndexOf(binary), instruction);
        binary.PatchOperands(plaintext, destination);
    }

    private class HashInstruction(Variable plaintext, Variable destination, BasicBlock block)
        : Instruction(block)
    {
        public Variable Plaintext { get; set; } = plaintext;

        public Variable Destination { get; set; } = destination;

        protected override Instruction CloneCore(
            Dictionary<Variable, Variable> variables,
            Dictionary<BasicBlock, BasicBlock> blocks,
            BasicBlock parent)
        {
            return new HashInstruction(
                MapVariable(variables, Plaintext),
                MapVariable(variables, Destination),
                parent);
        }

        public override void PatchOperands(Variable old, Variable @new)
        {
            if (Plaintext != old)
            {
                return;
            }

            Plaintext = @new;
            @new.AddReadLocation(this);
            old.RemoveReadLocation(this);
        }

        public override void RemoveAllReadLocations()
        {
            Plaintext.RemoveReadLocation(this);
        }
    }
}