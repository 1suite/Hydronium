using System.Diagnostics;
using System.Globalization;

using Hydronium.Core;
using Hydronium.Core.Optimization.Passes;
using Hydronium.Emitters;
using Hydronium.Emitters.IR;
using Hydronium.Emitters.Luau;

namespace Hydronium.CLI;

internal class Program
{
    // usage: hydronium <input.luau> [-d|--decompile] [-b|--blocks] [-m|--minify] [-o <output>]
    public static int Main(string[] args)
    {
        if (args.Length < 1)
        {
            WriteUsage();
            return 1;
        }

        string? inputPath = null;
        string? outputPath = null;
        bool decompile = false;
        bool blockComments = false;
        bool minify = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "-d" or "--decompile":
                    decompile = true;
                    break;

                case "-b" or "--blocks":
                    blockComments = true;
                    break;

                case "-m" or "--minify":
                    minify = true;
                    break;

                case "-o":
                    if (++i >= args.Length)
                    {
                        Console.Error.WriteLine("error: -o expects an output path");
                        return 1;
                    }

                    outputPath = args[i];
                    break;

                default:
                    if (inputPath is not null)
                    {
                        Console.Error.WriteLine($"error: unexpected argument: {args[i]}");
                        WriteUsage();
                        return 1;
                    }

                    inputPath = args[i];
                    break;
            }
        }

        if (inputPath is null)
        {
            WriteUsage();
            return 1;
        }

        if (!File.Exists(inputPath))
        {
            Console.Error.WriteLine($"error: file not found: {inputPath}");
            return 1;
        }

        string source = File.ReadAllText(inputPath);

        // Compilation / lowering phase
        var compilationStopwatch = Stopwatch.StartNew();
        var compilationMemoryBefore = GC.GetTotalAllocatedBytes(true);

        LuauIR ir = CliPipeline.LowerSource(source);

        var compilationMemoryAfter = GC.GetTotalAllocatedBytes(true);
        compilationStopwatch.Stop();

        var unoptimizedBlocks = CountBlocks(ir);
        var unoptimizedInstructions = CountInstructions(ir);

        // PseudoEmitter is read-only w.r.t. the IR (unlike LuauEmitter, which
        // destructs SSA as a side effect), so it's the only safe way to preview
        // the IR both before and after optimization without mutating it. The
        // decompiled output carries no IR dump, so it is not emitted there.
        var pseudoEmitter = new PseudoEmitter();
        string emittedUnoptimized = decompile ? string.Empty : pseudoEmitter.Emit(ir.RootClosure);

        // Optimization phase
        var optimizationStopwatch = Stopwatch.StartNew();
        var optimizationMemoryBefore = GC.GetTotalAllocatedBytes(true);

        CliPipeline.OptimizeIr(ir);

        var optimizationMemoryAfter = GC.GetTotalAllocatedBytes(true);
        optimizationStopwatch.Stop();

        var optimizedBlocks = CountBlocks(ir);
        var optimizedInstructions = CountInstructions(ir);

        var blocksDelta = optimizedBlocks - unoptimizedBlocks;
        var instructionsDelta = optimizedInstructions - unoptimizedInstructions;

        var blocksPercentage = unoptimizedBlocks > 0
            ? (double)blocksDelta / unoptimizedBlocks * 100
            : 0;

        var instructionsPercentage = unoptimizedInstructions > 0
            ? (double)instructionsDelta / unoptimizedInstructions * 100
            : 0;

        string emittedOptimized = decompile ? string.Empty : pseudoEmitter.Emit(ir.RootClosure);

        // Luau emission phase. LuauEmitter destructs SSA internally as part of
        // Emit(), so it must run exactly once, on real (still-SSA) IR, and
        // last: this is the only call that consumes the IR destructively.
        var luauStopwatch = Stopwatch.StartNew();
        var luauMemoryBefore = GC.GetTotalAllocatedBytes(true);

        var luauEmitter = new LuauEmitter { BlockComments = blockComments, Minify = minify };
        string emittedLuau = luauEmitter.Emit(ir.RootClosure);

        var luauMemoryAfter = GC.GetTotalAllocatedBytes(true);
        luauStopwatch.Stop();

        var destructedBlocks = CountBlocks(ir);
        var destructedInstructions = CountInstructions(ir);

        var totalElapsed = compilationStopwatch.Elapsed + optimizationStopwatch.Elapsed + luauStopwatch.Elapsed;
        var totalMemory =
            (compilationMemoryAfter - compilationMemoryBefore)
            + (optimizationMemoryAfter - optimizationMemoryBefore)
            + (luauMemoryAfter - luauMemoryBefore);

        string output = decompile && minify
            ? emittedLuau
            : decompile
            ? $"""
                --; Compiled in {FormatTimeSpan(totalElapsed)} using Hydronium
                --; {FormatStats(ir, emittedLuau, unoptimizedInstructions, optimizedInstructions, unoptimizedBlocks, optimizedBlocks, instructionsPercentage, blocksPercentage, totalMemory)}

                {emittedLuau}
                """
            : $"""
                UNOPTIMIZED IR:

                {emittedUnoptimized}

                OPTIMIZED IR:

                {emittedOptimized}

                LUAU OUTPUT:

                {emittedLuau}

                === COMPILATION METRICS ===
                  Time: {FormatTimeSpan(compilationStopwatch.Elapsed)}
                  Memory used: {FormatBytes(compilationMemoryAfter - compilationMemoryBefore)}
                  Blocks: {unoptimizedBlocks}
                  Instructions: {unoptimizedInstructions}

                === OPTIMIZATION METRICS ===
                  Time: {FormatTimeSpan(optimizationStopwatch.Elapsed)}
                  Memory used: {FormatBytes(optimizationMemoryAfter - optimizationMemoryBefore)}
                  Blocks: {optimizedBlocks} ({blocksDelta:+#;-#;0}) [{string.Create(CultureInfo.InvariantCulture, $"{blocksPercentage:F2}")}%]
                  Instructions: {optimizedInstructions} ({instructionsDelta:+#;-#;0}) [{string.Create(CultureInfo.InvariantCulture, $"{instructionsPercentage:F2}")}%]

                === LUAU EMISSION METRICS ===
                  Time: {FormatTimeSpan(luauStopwatch.Elapsed)}
                  Memory used: {FormatBytes(luauMemoryAfter - luauMemoryBefore)}
                  Blocks: {destructedBlocks} ({destructedBlocks - optimizedBlocks:+#;-#;0})
                  Instructions: {destructedInstructions} ({destructedInstructions - optimizedInstructions:+#;-#;0})

                === SUMMARY ===
                  Total compilation + optimization time: {FormatTimeSpan(totalElapsed)}
                  Total memory used: {FormatBytes(totalMemory)}
                """;

        if (outputPath is null)
        {
            Console.Out.Write(output);
        }
        else
        {
            File.WriteAllText(outputPath, output);
            Console.Error.WriteLine($"wrote {outputPath}");
        }

        return 0;
    }

    private static void WriteUsage()
    {
        Console.Error.WriteLine(
            "usage: hydronium <input.luau> [-d|--decompile] [-b|--blocks] [-m|--minify] [-o <output>]");
    }

    // One line, kept short: this is what a reader of the emitted file sees first.
    private static string FormatStats(
        LuauIR ir,
        string emittedLuau,
        int unoptimizedInstructions,
        int optimizedInstructions,
        int unoptimizedBlocks,
        int optimizedBlocks,
        double instructionsPercentage,
        double blocksPercentage,
        long memory)
    {
        static string FormatDelta(int from, int to, double percentage)
        {
            return $"{from.ToString(CultureInfo.InvariantCulture)} -> {to.ToString(CultureInfo.InvariantCulture)}"
                + (percentage == 0
                    ? string.Empty
                    : $" ({percentage.ToString("+0.##;-0.##", CultureInfo.InvariantCulture)}%)");
        }

        return string.Join(
            ", ",
            $"{FormatDelta(unoptimizedInstructions, optimizedInstructions, instructionsPercentage)} instructions",
            $"{FormatDelta(unoptimizedBlocks, optimizedBlocks, blocksPercentage)} blocks",
            $"{ir.GetAllClosures().Count().ToString(CultureInfo.InvariantCulture)} closures",
            $"{CountOccurrences(emittedLuau, "local ").ToString(CultureInfo.InvariantCulture)} locals",
            $"{FormatBytes(memory)} allocated");
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        int count = 0;

        for (int index = haystack.IndexOf(needle, StringComparison.Ordinal); index >= 0;
            index = haystack.IndexOf(needle, index + needle.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private static int CountInstructions(LuauIR ir)
    {
        int count = 0;

        foreach (var block in ir.GetAllBlocks())
        {
            count += block.Instructions.Count;

            // Also count the terminator if present.
            if (block.Terminator is not null)
            {
                count++;
            }
        }

        return count;
    }

    private static int CountBlocks(LuauIR ir)
    {
        return ir.GetAllBlocks().Count();
    }

    private static string FormatBytes(long bytes)
    {
        return bytes < 1024
            ? $"{bytes.ToString(CultureInfo.InvariantCulture)} B"
            : bytes < 1024 * 1024
                ? string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:F2} KB")
                : string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0):F2} MB");
    }

    private static string FormatTimeSpan(TimeSpan span)
    {
        return span.TotalMilliseconds < 1
            ? string.Create(CultureInfo.InvariantCulture, $"{span.TotalMicroseconds:F2} us")
            : span.TotalSeconds < 1
                ? string.Create(CultureInfo.InvariantCulture, $"{span.TotalMilliseconds:F2} ms")
                : string.Create(CultureInfo.InvariantCulture, $"{span.TotalSeconds:F2} s");
    }
}