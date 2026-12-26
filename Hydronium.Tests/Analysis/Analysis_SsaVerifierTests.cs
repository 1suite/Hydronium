using Hydronium.Core;
using Hydronium.Core.Instructions;
using Hydronium.Core.Ssa;

namespace Hydronium.Tests.Analysis;

/// The verifier only knows the instructions the core ships with, so an instruction added by a
/// consumer (an obfuscation pass, for instance) has to be able to describe its own operands.
public class Analysis_SsaVerifierTests : TestBase
{
    private const string Source = """
        local a = someGlobal
        local b = a + 1
        return b
        """;

    [Fact]
    public void Verify_ShouldAcceptAnInstructionThatDescribesItsOperands()
    {
        var ir = ParseLowerAndOptimizeIr(Source);
        Insert(ir, (plaintext, destination, block) => new DescribedInstruction(plaintext, destination, block));

        SsaVerifier.Verify(ir.RootClosure, "after a foreign instruction was inserted");
    }

    [Fact]
    public void Verify_ShouldRejectAnInstructionThatHidesItsOperands()
    {
        var ir = ParseLowerAndOptimizeIr(Source);
        Insert(ir, (
            plaintext,
            destination,
            block) => new UndescribedInstruction(plaintext, destination, block));

        var errors = SsaVerifier.Check(ir.RootClosure);

        Assert.Contains(
            errors,
            error => error.Contains("verifier doesn't know instruction 'UndescribedInstruction'"));
    }

    // Mirrors what a pass does: the instruction produces a value that then replaces one of the
    // operands of the instruction that used to consume the plaintext.
    private static void Insert(LuauIR ir, Func<Variable, Variable, BasicBlock, Instruction> create)
    {
        var block = ir.EntryBlock;
        var binary = block.Instructions.OfType<BinaryInstruction>().Single();
        var plaintext = binary.Left;
        var destination = new Variable("temp_foreign_hash");
        var instruction = create(plaintext, destination, block);

        plaintext.AddReadLocation(instruction);
        destination.Finalize(instruction);

        block.Instructions.Insert(block.Instructions.IndexOf(binary), instruction);
        binary.PatchOperands(plaintext, destination);
    }

    private sealed class DescribedInstruction(Variable plaintext, Variable destination, BasicBlock block)
        : Instruction(block), IOperandsInstruction
    {
        public Variable Plaintext { get; set; } = plaintext;

        public Variable Destination { get; set; } = destination;

        public IReadOnlyList<Variable> DefinedVariables => [Destination];

        public IReadOnlyList<Variable> UsedVariables => [Plaintext];

        protected override Instruction CloneCore(
            Dictionary<Variable, Variable> variables,
            Dictionary<BasicBlock, BasicBlock> blocks,
            BasicBlock parent)
        {
            return new DescribedInstruction(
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

    private sealed class UndescribedInstruction(Variable plaintext, Variable destination, BasicBlock block)
        : Instruction(block)
    {
        public Variable Plaintext { get; set; } = plaintext;

        public Variable Destination { get; set; } = destination;

        protected override Instruction CloneCore(
            Dictionary<Variable, Variable> variables,
            Dictionary<BasicBlock, BasicBlock> blocks,
            BasicBlock parent)
        {
            return new UndescribedInstruction(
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
        }

        public override void RemoveAllReadLocations()
        {
            Plaintext.RemoveReadLocation(this);
        }
    }
}