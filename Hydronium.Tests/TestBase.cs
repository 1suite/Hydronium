using System.Diagnostics;
using System.Globalization;

using Hydronium.Core;
using Hydronium.Core.Instructions;
using Hydronium.Core.Optimization;
using Hydronium.Core.Optimization.Passes;

using Loretta.CodeAnalysis;
using Loretta.CodeAnalysis.Lua;

namespace Hydronium.Tests;

/// This is designed to facilitate the implementation of helpers.
public abstract class TestBase
{
    // A culture whose decimal separator is a comma, as fr-FR and de-DE have. Cloned from the
    // invariant culture so a test reproduces that formatting without depending on which
    // cultures the host happens to have installed.
    public static CultureInfo CommaDecimalCulture()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberDecimalSeparator = ",";
        return culture;
    }

    private static SyntaxTree Parse(string source)
    {
        var syntaxTree = LuaSyntaxTree.ParseText(source, Core.LuauFrontend.ParseOptions);
        var diagnostics = syntaxTree.GetDiagnostics();

        return diagnostics.Any(diag => diag.Severity == DiagnosticSeverity.Error)
            ? throw new UnreachableException("Loretta reported a parsing error inside one of the tests.")
            : syntaxTree;
    }

    private static void OptimizeIr(LuauIR ir)
    {
        var optimizationPipeline = new OptimizationPipeline();

        optimizationPipeline.Passes.Add(new ConstantFoldingPass());
        optimizationPipeline.Passes.Add(new BuiltInOptimizationPass());
        optimizationPipeline.Passes.Add(new LoopUnrollingPass());
        optimizationPipeline.Passes.Add(new CopyPropagationPass());
        optimizationPipeline.Passes.Add(new LocalFunctionInliningPass());
        optimizationPipeline.Passes.Add(new DeadStoreEliminationPass());
        optimizationPipeline.Passes.Add(new DeadCodeEliminationPass());
        optimizationPipeline.Passes.Add(new OrphanedClosureCleanupPass());
        optimizationPipeline.Passes.Add(new CellDeadStoreEliminationPass());
        optimizationPipeline.Passes.Add(new BlockFoldingPass());
        optimizationPipeline.Passes.Add(new ConstantSubstitutionPass());
        optimizationPipeline.Passes.Add(new UnreachableBlockEliminationPass());
        optimizationPipeline.Passes.Add(new CellPromotionPass());
        optimizationPipeline.Passes.Add(new PhiEliminationPass());
        optimizationPipeline.Passes.Add(new CommonSubexpressionEliminationPass());

        optimizationPipeline.Run(ir);
    }

    public static LuauIR ParseAndLowerIr(string source)
    {
        var tree = Parse(source);

        return Core.LuauFrontend.Lower(tree.GetCompilationUnitRoot());
    }

    public static BasicBlock ParseAndLower(string source)
    {
        // This should honestly return the LuauIR, however
        // i'm way too lazy to refactor the entire tests just for closures.
        // ^ GG evann!!! -Alexis
        return ParseAndLowerIr(source).EntryBlock;
    }

    public static LuauIR ParseLowerAndOptimizeIr(string source)
    {
        var tree = Parse(source);
        var ir = Core.LuauFrontend.Lower(tree.GetCompilationUnitRoot());

        OptimizeIr(ir);

        return ir;
    }

    public static BasicBlock ParseLowerAndOptimize(string source)
    {
        var tree = Parse(source);
        var ir = Core.LuauFrontend.Lower(tree.GetCompilationUnitRoot());

        OptimizeIr(ir);

        return ir.EntryBlock;
    }

    /// This functions gets the underlying variable hiding behind a temporary, if possible.
    public static Variable GetUnderlyingVariable(Variable variable)
    {
        return variable.Name.StartsWith("temp_")
            && variable.GetWriteLocation() is SetLocalInstruction setLocalInstruction
            ? GetUnderlyingVariable(setLocalInstruction.Source)
            : variable;
    }
}