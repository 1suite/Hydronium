# Solution projects

`Hydronium.slnx` references five projects, all targeting .NET 10:

```mermaid
flowchart BT
    CLI[Hydronium.CLI - executable] --> Core
    CLI --> Emitters
    Fuzzer[Hydronium.Fuzzer - executable] --> Core
    Fuzzer --> Emitters
    Tests[Hydronium.Tests - xUnit] --> Core
    Tests --> Emitters
    Emitters[Hydronium.Emitters] --> Core[Hydronium.Core - library]
    Core -.->|Loretta.CodeAnalysis.Lua| Loretta[(Loretta NuGet package)]
```

- **Hydronium.Core** is the compiler library; its only external dependency is the Loretta parser package. Everything else references it.
- **Hydronium.Emitters** references Core and turns IR into text.
- **Hydronium.CLI** and **Hydronium.Fuzzer** are executables referencing Core and Emitters.
- **Hydronium.Tests** references Core and Emitters.

Details per project:

- [Hydronium.Core](core.md)
- [Hydronium.Emitters](emitters.md)
- [Hydronium.CLI](cli.md)
- [Hydronium.Fuzzer](fuzzer.md)
- [Hydronium.Tests](tests.md)
