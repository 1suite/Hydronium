# Orphaned closure cleanup

`Optimization/Passes/OrphanedClosureCleanupPass.cs` (65 lines).

A closure with `IsOrphaned` (no `LoadClosureInstruction` reads it anymore, typically because inlining consumed the only reference) is recursively torn down: set `IsTornDown`, remove the read locations of every instruction, clear instructions, terminators, and blocks, and recurse into its nested closures. This frees the memory and keeps `GetAllClosures()` walks small for later passes.
