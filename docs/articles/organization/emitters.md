# Hydronium.Emitters

Turns IR back into text. Both emitters implement `IEmitter<TContext>` (`string Emit(TContext)`):

```
Hydronium.Emitters/
├── IEmitter.cs               emitter interface
├── IWriter.cs                shared writer base: indentation, literal formatting, escaping
├── IR/
│   ├── PseudoEmitter.cs      read-only pseudo-Lua dump of the IR, for debugging and previews
│   └── PseudoWriter.cs       the pseudo format: closures, --; Block Bn markers, Op(args) lines
└── Luau/
    ├── LuauEmitter.cs        destructs SSA, structures the CFG, plans, prints Luau (~3000 lines)
    ├── LuauWriter.cs         the Luau writer: names, frames, 200-active-locals cap
    ├── LuauExpression.cs     expression parts: atoms, references, folded calls, table literals
    ├── LuauArgument.cs       argument records for custom call writing
    ├── LuauBuiltInNames.cs   BuiltIn enum to source name (math.floor, ...)
    └── LuauFieldNames.cs     keyword set for dot-form indexing and table keys
```

Key facts:

- `PseudoEmitter.Emit` is read-only with respect to the IR; `LuauEmitter.Emit` is destructive (it runs `SsaDestructor` internally) and must run once, last.
- `LuauEmitter.BlockComments` (default `true`) controls the `--; Bn` block markers in the output.
- `LuauEmitter.Minify` (default `false`) writes for size: the writer turns indentation off, drops comment lines, narrows `, `/` = ` to `,`/`=`, joins everything onto one line with only the separators the tokens need, and hands out short pooled names (`a`, `b`, …, `aa`) that a scope releases for the next one to reuse. A statement that would start with `(` gets the `;` that closes the statement before it, since Luau would otherwise read it as one call. Names the program uses as a global, and keywords, are never handed out, so no local of the output shadows a global or reads as one.
- `LuauWriter.MaxLocalsPerClosure = 200`: the emitter plans extra `do ... end` scopes so no closure exceeds Luau's active-local cap, and throws rather than emit invalid Luau.

See [SSA destruction and emission](../internals/emission.md) for the full emission pipeline.
