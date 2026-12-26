using Hydronium.Fuzzer;

// usage: Hydronium.Fuzzer [--count <n>] [--seed <n>] [--out <dir>] [--corpus] [--file <path>] [--emit]
int count = 100;
int seed = 0;
string? outputDirectory = null;
string? file = null;
bool corpus = false;
bool emit = false;

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--count" or "-c":
            count = int.Parse(args[++i]);
            break;

        case "--seed" or "-s":
            seed = int.Parse(args[++i]);
            break;

        case "--out" or "-o":
            outputDirectory = args[++i];
            break;

        case "--file" or "-f":
            file = args[++i];
            break;

        case "--corpus":
            corpus = true;
            break;

        case "--emit":
            emit = true;
            break;

        default:
            Console.Error.WriteLine($"unknown argument '{args[i]}'");
            Console.Error.WriteLine(
                "usage: Hydronium.Fuzzer [--count <n>] [--seed <n>] [--out <dir>] [--corpus] [--file <path>] [--emit]");
            return 1;
    }
}

if (outputDirectory is not null)
{
    Directory.CreateDirectory(outputDirectory);
}

int failures = 0;

if (corpus)
{
    foreach (var (name, source) in Corpus.Snippets)
    {
        if (Report(name, source))
        {
            failures++;
        }
    }

    Console.WriteLine($"done, {failures} failure(s) in {Corpus.Snippets.Count} snippet(s)");

    return failures == 0 ? 0 : 1;
}

if (file is not null)
{
    string name = Path.GetFileNameWithoutExtension(file);
    Report(name, File.ReadAllText(file));

    return 0;
}

for (int current = seed; current < seed + count; current++)
{
    string source = new Generator(new Random(current)).Program();

    if (Report($"seed {current}", source))
    {
        failures++;
    }
}

Console.WriteLine($"done, {failures} failure(s) in {count} program(s) from seed {seed}");

return failures == 0 ? 0 : 1;

// Checks one program and prints its verdict, writing the source and the emitted output out
// when the run produced one. Returns true when the program failed.
bool Report(string name, string source)
{
    var run = Fuzz.Check(source);
    var failure = run.Failure;

    if (failure is null && !emit)
    {
        Console.WriteLine($"{name} ok");
        return false;
    }

    if (failure is not null)
    {
        Console.WriteLine($"{name} [{failure.Stage}] {failure.Message}");
    }

    if (emit && run.Emitted is not null)
    {
        Console.WriteLine(run.Emitted);
    }

    if (failure is null)
    {
        Console.WriteLine($"{name} ok");
    }

    if (outputDirectory is null)
    {
        return failure is not null;
    }

    string safe = string.Concat(name.Select(@char => char.IsLetterOrDigit(@char) ? @char : '_'));
    string path = Path.Combine(outputDirectory, safe);
    File.WriteAllText($"{path}.luau", source);

    if (run.Emitted is not null)
    {
        File.WriteAllText($"{path}.emitted.luau", run.Emitted);
    }

    return failure is not null;
}