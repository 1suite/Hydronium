namespace Hydronium.Core;

// It's important to note that this is different from `IAssignationInstruction`, in a way that
// `IWriteLocation` gives the instruction an object has been written to, while `IAssignationInstruction`
// gives to what object it was written.
interface IWriteLocation
{
    public Instruction GetWriteLocation();
}