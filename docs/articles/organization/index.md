# Repository organization

The repository root contains:

- `Hydronium.slnx`: the solution file, referencing the five projects below.
- `docs/`: the DocFX documentation site: `docfx.json`, `index.md`, `toc.yml`, `articles/`, `docfx-template/`, and the Docker recipe that serves it (see [Documentation files](documentation.md)).
- `images/logo.svg`: the project logo, used by the README and the site header.
- `TestDir/`: sample `.luau` files for manual CLI runs.
- `README.md`, `LICENSE`.

The five solution projects are described in [Solution projects](projects.md), and each gets its own page:

- [Hydronium.Core](core.md)
- [Hydronium.Emitters](emitters.md)
- [Hydronium.CLI](cli.md)
- [Hydronium.Fuzzer](fuzzer.md)
- [Hydronium.Tests](tests.md)
