using Hydronium.Core;
using Hydronium.Core.Instructions;

namespace Hydronium.Tests.Optimization;

public class Optimization_CellDeadStoreElimination : TestBase
{
    [Fact]
    public void Optimization_CellDeadStoreElimination_ShouldRemoveClobberedStore()
    {
        var entry = ParseLowerAndOptimize(@"
        local p
        local function capture()
            return p
        end
        p = ""wow""
    ");

        var allInstructions = entry.GetAllInstructions().ToList();

        // Cell promotion is cleaning everything.
        Assert.DoesNotContain(allInstructions, i => i is SetCellInstruction sc && sc.Cell.Name == "p");
        Assert.DoesNotContain(allInstructions, i => i is LoadCellInstruction lc && lc.Cell.Name == "p");

        Assert.DoesNotContain(allInstructions, i => i is LoadNilInstruction);

        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));

        Assert.Empty(returnInstruction.Arguments);
    }

    [Fact]
    public void Optimization_CellDeadStoreElimination_ShouldNotRemoveStoreObservedByLoad()
    {
        var entry = ParseLowerAndOptimize(@"
        local p = ""first""
        local function capture()
            return p
        end
        print(p)
        p = ""second""
    ");

        var allInstructions = entry.GetAllInstructions().ToList();

        var setCellInstructions = allInstructions.OfType<SetCellInstruction>()
            .Where(s => s.Cell.Name == "p")
            .ToList();

        // Both stores must survive
        Assert.Equal(2, setCellInstructions.Count);

        var loadCellInstruction = allInstructions.OfType<LoadCellInstruction>()
            .Single(l => l.Cell.Name == "p" && l.Parent.AssociatedClosure == entry.AssociatedClosure);

        var firstStoreValue = Assert.IsType<LoadStringInstruction>(setCellInstructions[0].Value.GetWriteLocation());

        Assert.Equal("first", firstStoreValue.Value);
    }

    [Fact]
    public void Optimization_CellDeadStoreElimination_CallActsAsObservationBarrier()
    {
        var entry = ParseLowerAndOptimize(@"
        local p = 1
        local function capture()
            return p
        end
        someFunctionThatMightReadP()
        p = 2
    ");

        var allInstructions = entry.GetAllInstructions().ToList();

        var setCellInstructions = allInstructions.OfType<SetCellInstruction>()
            .Where(s => s.Cell.Name == "p")
            .ToList();

        Assert.Equal(2, setCellInstructions.Count);
    }

    [Fact]
    public void Optimization_CellDeadStoreElimination_DoesNotCrossCellBoundaries()
    {
        var entry = ParseLowerAndOptimize(@"
        local p = 1
        local q = 2
        local function capture()
            return p, q
        end
        p = 3
        return p, q
    ");

        var allInstructions = entry.GetAllInstructions().ToList();

        Assert.DoesNotContain(
            allInstructions,
            i => i is SetCellInstruction sc && (sc.Cell.Name == "p" || sc.Cell.Name == "q"));
        Assert.DoesNotContain(
            allInstructions,
            i => i is LoadCellInstruction lc && (lc.Cell.Name == "p" || lc.Cell.Name == "q"));

        var returnInstruction = Assert.IsType<ReturnInstruction>(allInstructions.Single(i => i is ReturnInstruction));

        Assert.Equal(2, returnInstruction.Arguments.Count);

        var pValue = Assert.IsType<LoadNumberInstruction>(returnInstruction.Arguments[0].GetRootWriteLocation());

        Assert.Equal(3d, pValue.Value);

        var qValue = Assert.IsType<LoadNumberInstruction>(returnInstruction.Arguments[1].GetRootWriteLocation());

        Assert.Equal(2d, qValue.Value);
    }
}