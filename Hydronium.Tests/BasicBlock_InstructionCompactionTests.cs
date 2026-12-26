using Hydronium.Core;
using Hydronium.Core.Instructions;

namespace Hydronium.Tests;

public class BasicBlock_InstructionCompactionTests : TestBase
{
    [Fact]
    public void RemoveInstruction_DropsInstructionAndPreservesOrder()
    {
        var entry = ParseAndLower(@"
            local a = 1
            local b = 2
            local c = 3
        ");

        var original = entry.Instructions.ToList();
        var loads = original.OfType<LoadNumberInstruction>().ToList();

        Assert.True(loads.Count >= 3);

        var removed = loads[1];
        entry.RemoveInstruction(removed);

        var after = entry.Instructions;

        Assert.DoesNotContain(removed, after);
        Assert.Equal(original.Count - 1, after.Count);

        List<Instruction> expected = [.. original.Where(instruction => instruction != removed)];

        Assert.Equal(expected, after);
    }

    [Fact]
    public void RemoveInstruction_BatchedRemovals_AllDroppedInOrder()
    {
        var entry = ParseAndLower(@"
            local a = 1
            local b = 2
            local c = 3
            local d = 4
        ");

        var original = entry.Instructions.ToList();
        var loads = original.OfType<LoadNumberInstruction>().ToList();

        // Remove several before reading Instructions again so they collapse
        // into a single compaction.
        var removed = new[] { loads[0], loads[2] };

        foreach (var instruction in removed)
        {
            entry.RemoveInstruction(instruction);
        }

        var after = entry.Instructions;

        Assert.All(removed, instruction => Assert.DoesNotContain(instruction, after));
        Assert.Equal(original.Count - removed.Length, after.Count);

        List<Instruction> expected = [.. original.Where(instruction => !removed.Contains(instruction))];

        Assert.Equal(expected, after);
    }

    [Fact]
    public void RemoveInstruction_CalledTwice_Throws()
    {
        var entry = ParseAndLower(@"local a = 1");
        var target = entry.Instructions.OfType<LoadNumberInstruction>().First();

        entry.RemoveInstruction(target);

        Assert.Throws<ArgumentException>(() => entry.RemoveInstruction(target));
    }

    [Fact]
    public void CompactInstructions_ForcesRemovalOfTombstonedInstruction()
    {
        var entry = ParseAndLower(@"
            local a = 1
            local b = 2
        ");

        var target = entry.Instructions.OfType<LoadNumberInstruction>().First();

        entry.RemoveInstruction(target);
        entry.CompactInstructions();

        Assert.DoesNotContain(target, entry.Instructions);
    }
}