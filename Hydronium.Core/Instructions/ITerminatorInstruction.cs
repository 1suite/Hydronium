using System.Collections.ObjectModel;

namespace Hydronium.Core.Instructions;

/// <summary>
/// Marks an instruction as a block terminator: it must be the last instruction of its block.
/// </summary>
public interface ITerminatorInstruction { }