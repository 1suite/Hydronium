# Hydronium (H₃O)

Hydronium is an SSA IR compiler for Luau, written in C# on .NET 10. It parses Luau source with Loretta, lowers it into its own SSA-form intermediate representation, runs an optimization pipeline over that IR, and emits Luau source back out.

This site contains the project documentation. Start with the articles:

- [How Hydronium works internally](articles/internals/index.md)
- [Repository organization](articles/organization/index.md)
- [Usage: programmatic and CLI](articles/usage/index.md)
- [Tutorials](articles/tutorials/index.md)

The API Reference (in the site navigation) is generated from the XML doc comments of the library projects. The repository README has the quickstart for building, testing, and running the CLI.
