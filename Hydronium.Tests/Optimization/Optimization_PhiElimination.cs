using Hydronium.Core;
using Hydronium.Core.Instructions;

namespace Hydronium.Tests.Optimization;

public class Optimization_PhiElimination : TestBase
{
    // A loop carries `x` and `b` through two phis that only read each other: no
    // instruction ever reads them, so both are dead. Keeping them alive keeps the
    // stores feeding them alive too, and SSA destruction then prints a copy into a
    // local nothing reads.
    [Fact]
    public void Optimization_PhiElimination_ShouldRemovePhisNothingReads()
    {
        var ir = ParseLowerAndOptimizeIr(@"
            local function f(c)
                local a, b, x
                while c do
                    if c > 1 then
                        a = 1
                        if c > 5 then b = a else b = 2 end
                        x = b
                    else
                        x = 0
                    end
                    c = c - 1
                end
                return c
            end
            return f(3)
        ");

        var instructions = ir.GetAllClosures().SelectMany(closure => closure.GetAllInstructions()).ToList();

        Assert.DoesNotContain(instructions, instruction => instruction is PhiInstruction phi
            && phi.Destination.GetReadLocations().Count == 0);
        Assert.DoesNotContain(instructions, instruction => instruction is SetLocalInstruction store
            && store.Destination.Name is "x" or "b");
    }

    // The accumulator is read by the return, so the phis carrying it across the
    // iterations stay: only the values nothing reads may go.
    [Fact]
    public void Optimization_PhiElimination_ShouldKeepPhisThatAreRead()
    {
        var ir = ParseLowerAndOptimizeIr(@"
            local function f(c)
                local a, b
                while c do
                    b = a
                    a = b + 1
                    c = c - 1
                end
                return a
            end
            return f(3)
        ");

        var phis = ir.GetAllClosures()
            .SelectMany(closure => closure.GetAllInstructions())
            .OfType<PhiInstruction>()
            .ToList();

        Assert.NotEmpty(phis);
        Assert.All(phis, phi => Assert.NotEmpty(phi.Destination.GetReadLocations()));
        Assert.Contains(
            ir.GetAllClosures().SelectMany(closure => closure.GetAllInstructions()),
            instruction => instruction is SetLocalInstruction store && store.Destination.Name == "a");
    }
}