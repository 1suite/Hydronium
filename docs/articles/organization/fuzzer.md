# Hydronium.Fuzzer

Stress-tests the pipeline end to end:

```
Hydronium.Fuzzer/
├── Program.cs            CLI: --count, --seed, --out, --corpus, --file, --emit
├── Generator.cs          seeded random Luau program generator (352 lines)
├── Corpus.cs             34 hand-written snippets for constructs the generator rarely hits
└── Fuzz.cs               lower + optimize + emit + re-parse check per program
```

`Generator` builds random but valid programs from a seed, concentrating on the shapes that stress lowering: generalized iteration, `break`/`continue` at several nestings, compound assignments, if-expressions, shadowing declarations, string escapes and interpolation, and closures that capture and mutate locals.

`Corpus` holds one minimal snippet per documented Luau construct. Two are absent on purpose: `const` bindings and `@native` attributes, which the pinned Loretta parser (0.2.14-nightly.26) cannot parse.

`Fuzz.Check` runs one program through five stages and reports the first failure: `generator` (Loretta parse), `lower`, `optimize`, `emit`, `re-parse` (the emitted Luau must parse again). Exceptions are caught per stage and reported with the exception type, message, and first stack frames.

See [Fuzzer usage](../usage/fuzzer.md) for flags and examples.
