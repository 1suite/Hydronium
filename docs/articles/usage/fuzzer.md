# Fuzzer

```
dotnet run --project Hydronium.Fuzzer -- [--count <n>] [--seed <n>]
    [--out <dir>] [--corpus] [--file <path>] [--emit]
```

| Flag | Effect |
| --- | --- |
| `--count` / `-c` | how many programs to generate (default 100) |
| `--seed` / `-s` | first seed (default 0); program `i` uses seed `seed + i` |
| `--corpus` | run the 34 hand-written snippet corpus instead of generating |
| `--file` / `-f` | check a single file (always exits 0, just prints the verdict) |
| `--emit` | also print the emitted Luau for each program |
| `--out` / `-o` | write source and emitted output files (only for runs that failed or when `--emit` is set) |

Exit code is 0 when nothing failed, 1 on any failure or unknown flag.

## What a run checks

Each program goes through five stages (`Fuzz.Check`), and the first failing stage is reported: `generator` (the generated source must parse), `lower`, `optimize`, `emit`, and `re-parse` (the emitted Luau must parse again with Loretta). Exceptions are caught per stage and reported as `{ExceptionType}: {message}` plus the first three stack frames.

Example output:

```console
$ dotnet run --project Hydronium.Fuzzer -- --count 3 --seed 0
seed 0 ok
seed 1 ok
seed 2 ok
done, 0 failure(s) in 3 program(s) from seed 0

$ dotnet run --project Hydronium.Fuzzer -- --corpus
done, 0 failure(s) in 34 snippet(s)
```

With `--out`, a run writes `<name>.luau` (the source) and `<name>.emitted.luau` (the emitted Luau) for inspection.

The generator targets the constructs that stress lowering: generalized iteration, `break`/`continue` at several nestings, compound assignments, if-expressions, shadowing, closures that capture and mutate locals, string escapes and interpolation. The corpus adds one minimal snippet per documented Luau construct; `const` bindings and `@native` attributes are absent because the pinned Loretta parser cannot parse them.
