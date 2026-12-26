using Hydronium.Core;
using Hydronium.Core.Exceptions;
using Hydronium.Core.Optimization;

using Loretta.CodeAnalysis;
using Loretta.CodeAnalysis.Lua;

namespace Hydronium.CLI;

public static class CliPipeline
{
    public static SyntaxTree ParseSource(string source)
    {
        var syntaxTree = LuaSyntaxTree.ParseText(source, LuauFrontend.ParseOptions);
        var diagnostics = syntaxTree.GetDiagnostics();

        return diagnostics.Any(diag => diag.Severity == DiagnosticSeverity.Error)
            ? throw new InvalidSourceException(
                "Loretta reported a parsing error.",
                diagnostics)
            : syntaxTree;
    }

    public static LuauIR LowerSource(string source)
    {
        var syntaxTree = ParseSource(source);

        return LuauFrontend.Lower(syntaxTree.GetCompilationUnitRoot());
    }

    public static void OptimizeIr(LuauIR ir)
    {
        OptimizationPipeline.CreateDefault().Run(ir);
    }
}