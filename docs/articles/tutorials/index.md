# Tutorials

Step-by-step guides for the two most common things you build on top of Hydronium:

- [Compile and optimize a snippet](compile-snippet.md): parse, lower, optimize, and emit a Luau snippet from your own code.
- [Edit instructions manually](edit-instructions.md): walk the IR and replace, remove, or insert instructions while keeping SSA bookkeeping consistent.
- [Write a custom optimization pass](custom-pass.md): implement `IMutationPass`, register it on an `OptimizationPipeline` you create, and make sure it terminates.
