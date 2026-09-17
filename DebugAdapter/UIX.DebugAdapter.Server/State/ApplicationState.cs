using System.Collections.Generic;

namespace Microsoft.Iris.DebugAdapter.Server.State;

public class ApplicationState
{
    public Stack<IrisStackFrame> StackFrames { get; } = new();
}