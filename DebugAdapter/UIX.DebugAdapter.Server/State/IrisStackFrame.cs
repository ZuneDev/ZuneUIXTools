using System;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Iris.Markup;

namespace Microsoft.Iris.DebugAdapter.Server.State;

public record IrisStackFrame(InterpreterContext InterpreterContext, long Id)
{
    private static long _currentId = 0;
    
    public IrisStackFrame(InterpreterContext interpreterContext)
        : this(interpreterContext, ++_currentId)
    {
        //Id = ComputeId();
    }

    public string InstructionReference => $"{InterpreterContext.LoadResult.Uri}@{CurrentOffset:X}";

    public uint CurrentOffset { get; set; } = InterpreterContext.InitialBytecodeOffset;
    
    private long ComputeId()
    {
        var irBytes = Encoding.UTF8.GetBytes(InstructionReference);
        var idBytes = SHA512.HashData(irBytes);
        return BitConverter.ToInt64(idBytes, 0);
    }
}