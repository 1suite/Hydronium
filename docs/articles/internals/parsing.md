# Parsing

Source text is parsed by [Loretta](https://github.com/microsoft/Loretta), Microsoft's Lua/Luau parser, configured for Luau:

```csharp
LuaParseOptions parseOptions = LuauFrontend.ParseOptions;
SyntaxTree syntaxTree = LuaSyntaxTree.ParseText(source, parseOptions);
```

`LuauFrontend.ParseOptions` is the `LuaSyntaxOptions.Luau` preset (plus the integer suffixes described below), so it accepts the full Luau syntax: generalized iteration (`for k, v in t do`), compound assignments (`+=`, `..=`), if-expressions, string interpolation (backticks), type annotations, and so on.

Syntax errors surface as Loretta diagnostics before any lowering happens. Consumers check them explicitly; the CLI's `CliPipeline.ParseSource` throws `InvalidSourceException` (in `Hydronium.Core/Exceptions/`) listing the diagnostics when any of them has error severity, and the test base throws `UnreachableException` in the same situation. A parse error never reaches the frontend: lowering always starts from a valid tree.

One parser limitation worth knowing: the pinned Loretta version (`0.2.14-nightly.26`) has no syntax node for `const` bindings and rejects the `@` of function attributes like `@native`, so those two constructs cannot be compiled. The fuzzer corpus documents this explicitly.

Integer literals with the `i` suffix (for example `5i`, which the emitter produces for integer constants) are not accepted by the plain Luau preset, so all parsing in the pipeline goes through `LuauFrontend.ParseOptions`, which is the Luau preset plus `acceptLuaJITNumberSuffixes`. Under those options `5i` parses as an integer literal (lowered to `LoadInteger`), while plain `5` still parses as a double.

## From tree to IR

Lowering consumes the compilation unit root:

```csharp
LuauIR ir = LuauFrontend.Lower(syntaxTree.GetCompilationUnitRoot());
```

The next page describes what `Lower` does with it.
