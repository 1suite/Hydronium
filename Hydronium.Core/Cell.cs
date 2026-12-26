namespace Hydronium.Core;

/// <summary>
/// A captured upvalue storage location, shared by the closures that read or write it.
/// </summary>
public class Cell(string name, Closure declaringClosure)
{
    /// <summary>
    /// The cell's source-level name.
    /// </summary>
    public string Name = name;

    /// <summary>
    /// The closure that owns this captured local.
    /// </summary>
    public Closure DeclaringClosure = declaringClosure;

    private readonly List<Instruction> _references = [];

    /// <summary>
    /// Registers <paramref name="instruction"/> as a reference to this cell.
    /// </summary>
    /// <param name="instruction">The instruction now referencing the cell.</param>
    public void AddReference(Instruction instruction)
    {
        _references.Add(instruction);
    }

    /// <summary>
    /// Unregisters <paramref name="instruction"/> as a reference to this cell.
    /// </summary>
    /// <param name="instruction">The instruction that no longer references the cell.</param>
    public void RemoveReference(Instruction instruction)
    {
        if (!_references.Remove(instruction))
        {
            throw new ArgumentException("Failed to remove the cell reference for an unknown reason.");
        }
    }

    /// <summary>
    /// Every instruction currently referencing this cell.
    /// </summary>
    /// <returns>Every instruction referencing this cell.</returns>
    public IReadOnlyList<Instruction> GetReferences()
    {
        return _references;
    }
}