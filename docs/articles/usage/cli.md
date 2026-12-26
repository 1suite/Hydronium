# CLI

```
dotnet run --project Hydronium.CLI -- <input.luau>
    [-d|--decompile] [-b|--blocks] [-m|--minify] [-o <output>]
```

| Flag | Effect |
| --- | --- |
| `-d`, `--decompile` | decompile mode: only the Luau output, prefixed with a two-line `--;` stats header (no IR dumps, no metrics sections) |
| `-b`, `--blocks` | add `--; Bn` block markers to the emitted Luau |
| `-m`, `--minify` | emit the smallest Luau: a single line, no comments, no indentation, and short single-letter names reused once the scope that declared them ends (see [minified output](#minified-output)) |
| `-o <output>` | write the report to a file instead of stdout (prints `wrote <path>` on stderr) |

Flags may appear before or after the input path. Exit codes: 0 on success, 1 on usage errors (no input, unexpected extra argument, `-o` without a value, input file not found). A syntax error in the input is not caught: `InvalidSourceException` escapes and the process aborts with a stack trace.

## Default output

For a sample with a captured variable and a loop, the default report looks like:

```
UNOPTIMIZED IR:

function Closure_C0(Args, VarArg)
    Args = 0
    VarArg = true
    Upvalues = {}
    --; Block B0 (Entry)
    do
        LoadNumber(0, temp_ExpressionSyntax_{...})
        SetCell(total, temp_ExpressionSyntax_{...})
        LoadClosure(Closure_C1, temp_LocalFunctionDeclarationStatementSyntax_{...})
        SetLocal(temp_..., add)
        ...
        Jump(B1)
    end
    --; Block B1 (Basic)
    do
        Phi({ B0:temp_..., B7:temp_NumericForIncrement_... }, temp_i_...)
        NumericForLoop(temp_i_..., ..., ..., B2, B3)
    end
    ...

function Closure_C1(Args, VarArg)
    Args = 1
    VarArg = false
    Upvalues = { total }
    ...

OPTIMIZED IR:
(same shape; the add closure is inlined away by LocalFunctionInliningPass)

LUAU OUTPUT:

local total
total = 0
for v0 = 1, 5, 1 do
    if v0 % 2 == 0 then
        total = total + v0
    else
        total = total - 1
    end
end
print(total)
return

=== COMPILATION METRICS ===
  Time: 44.01 ms
  Memory used: 4.36 MB
  Blocks: 9
  Instructions: 50

=== OPTIMIZATION METRICS ===
  Time: 27.66 ms
  Memory used: 2.34 MB
  Blocks: 7 (-2) [-22.22%]
  Instructions: 32 (-18) [-36.00%]

=== LUAU EMISSION METRICS ===
  Time: 24.69 ms
  Memory used: 148.70 KB
  Blocks: 7 (0)
  Instructions: 33 (+1)

=== SUMMARY ===
  Total compilation + optimization time: 96.36 ms
```

Notes on reading this output:

- The pseudo-IR dumps come from `PseudoEmitter`, which is read-only, so the same IR can be shown before and after optimization. `LuauEmitter` runs exactly once, last, because it destructs SSA; the emission metrics therefore report the post-destruction block/instruction counts.
- The captured variable `total` shows up as `SetCell`/`LoadCell` in the IR and as an upvalue of the nested closure; after inlining, the closure disappears and the Luau output uses a plain local.
- Metrics measure time with `Stopwatch` and memory with `GC.GetTotalAllocatedBytes` deltas per stage; the optimization section also shows deltas and percentages against the unoptimized counts.

## Decompile mode

```sh
dotnet run --project Hydronium.CLI -- input.luau -d
```

prints just:

```lua
--; Compiled in 99.84 ms using Hydronium
--; 50 -> 32 (-36%) instructions, 9 -> 7 (-22.22%) blocks, 2 closures, 1 locals, 6.84 MB allocated

local total
total = 0
for v0 = 1, 5, 1 do
    ...
end
print(total)
return
```

The header line reports instruction/block deltas, closure count, emitted `local` count, and total allocated bytes.

## Block markers

With `-b`, the Luau output annotates each basic block:

```
LUAU OUTPUT:

--; B0
local total
total = 0
--; B1
for v0 = 1, 5, 1 do
    --; B2
    if v0 % 2 == 0 then
        ...
```

## Minified output

With `-m` (alone or alongside `-d`), the emitted Luau is written for size rather than for reading:

```sh
dotnet run --project Hydronium.CLI -- input.luau -d -m
```

```lua
--; Compiled in 96.31 ms using Hydronium
--; 43 -> 31 (-27.91%) instructions, 8 -> 7 (-12.5%) blocks, 1 closures, 1 locals, 6.38 MB allocated

local a a=0 for b=1,5,1 do if b%2==0 then a=a+b else a=a-1 end end print(a)return
```

The same program with `-d` alone is the ten-line `local v0`/`v1` block shown above. Minifying changes the shape of the output, never its behaviour:

- Everything goes on **one line**: no indentation, no line ends, and only the separators two tokens actually need (`local a` keeps its space; `end end` keeps one; `)local` needs none). A statement that would start with `(` is prefixed with the `;` that closes the statement before it, which keeps `local a=f` + `(g)()` from reading as one call.
- **No comments**: `--; Bn` markers and block annotations are dropped even with `-b`, since a `--` comment would swallow the rest of the line.
- Punctuation tightens: `,` instead of `, `, `=` instead of ` = `, `{1,2}` instead of `{ 1, 2 }`, and no spaces around operators (`a+b`, `b%2==0`).
- **Names shrink and get reused**: locals come from a per-closure pool (`a`, `b`, …, `z`, `A`, …, `Z`, `aa`, `ab`, …), parameters are named from it too, and a name goes back to the pool when the scope that declared it ends, so sibling scopes reuse it. Names the program uses as globals, and keywords, are skipped, so no local shadows a global or reads as one; captured locals keep a program-wide `c0`, `c1`, … name because a nested closure refers to them by it.

Compiling minified output again reproduces it byte for byte, so `-m` is safe to run on already-minified input.

## Samples

`TestDir/` contains ready-made inputs: `controlflow.luau` (a control-flow-heavy sample), `controlflow-out.luau` (a saved `-d` run of it), and `fates.luau` (a large real-world script).
