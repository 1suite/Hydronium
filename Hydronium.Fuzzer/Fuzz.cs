using System.Diagnostics;

using Hydronium.Core;
using Hydronium.Core.Optimization;
using Hydronium.Emitters.Luau;

using Loretta.CodeAnalysis;
using Loretta.CodeAnalysis.Lua;

namespace Hydronium.Fuzzer;

internal sealed record Failure(string Stage, string Message);

// The emitted source when the run got that far, and the first stage that rejected the program.
internal sealed record Run(string? Emitted, Failure? Failure);

// One run per generated program: the pipeline has to lower, optimize and emit it, and
// what it emits has to parse again. A stage that throws is a failure of that stage.
internal static class Fuzz
{
    private static readonly LuaParseOptions Options = LuauFrontend.ParseOptions;

    public static Run Check(string source)
    {
        var tree = LuaSyntaxTree.ParseText(source, Options);

        var errors = Errors(tree);

        if (errors.Count > 0)
        {
            return new Run(null, new Failure("generator", string.Join("; ", errors.Take(3))));
        }

        LuauIR ir;

        try
        {
            ir = LuauFrontend.Lower(tree.GetCompilationUnitRoot());
        }
        catch (Exception exception)
        {
            return new Run(null, new Failure("lower", Describe(exception)));
        }

        try
        {
            Pipeline().Run(ir);
        }
        catch (Exception exception)
        {
            return new Run(null, new Failure("optimize", Describe(exception)));
        }

        string emitted;

        try
        {
            emitted = new LuauEmitter().Emit(ir.RootClosure);
        }
        catch (Exception exception)
        {
            return new Run(null, new Failure("emit", Describe(exception)));
        }

        var reparsed = Errors(LuaSyntaxTree.ParseText(emitted, Options));

        return reparsed.Count > 0
            ? new Run(emitted, new Failure("re-parse", string.Join("; ", reparsed.Take(3))))
            : new Run(emitted, null);
    }

    private static OptimizationPipeline Pipeline()
    {
        return OptimizationPipeline.CreateDefault();
    }

    private static List<string> Errors(SyntaxTree tree)
    {
        return [.. tree.GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(diagnostic => diagnostic.ToString())];
    }

    // The first frames are what identifies a failure inside the pipeline.
    private static string Describe(Exception exception)
    {
        var frames = (exception.StackTrace ?? string.Empty)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Take(3)
            .Select(frame => frame.Trim());

        return $"{exception.GetType().Name}: {exception.Message}\n    {string.Join("\n    ", frames)}";
    }
}