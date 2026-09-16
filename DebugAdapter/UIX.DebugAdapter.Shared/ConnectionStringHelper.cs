using System;
using System.IO;
using System.IO.Pipes;
using System.Text;

namespace Microsoft.Iris.DebugAdapter;

public static class ConnectionStringHelper
{
    /// <summary>
    /// Passing this as the connection string tells the server to generate its own pipe
    /// name and report the resolved, OS-native path back over stdout (see <see cref="PipeReadyPrefix"/>)
    /// instead of requiring the caller to pick a name up front.
    /// </summary>
    private const string AutoPipeSentinel = "pipe";

    /// <summary>
    /// Stdout line prefix used to announce the named pipe's resolved OS path once it has been
    /// created (bound/listening) and is safe to connect to. A launcher (e.g. the VS Code
    /// extension) should read this line before attempting to connect.
    /// </summary>
    public const string PipeReadyPrefix = "DBGPIPE:";

    // vscode.DebugAdapterNamedPipeServer only supports a single full-duplex pipe, so that's
    // the transport the real client (the VS Code extension) speaks. The simplex two-pipe mode
    // is kept for the UIXC CLI test client (IrisDebugAdapterClient), which has no such
    // restriction.
    private static readonly bool _useDuplex = true;

    public static void CreateFromString(string connectionString, out Stream input, out Stream output)
    {
        if (connectionString.Equals(AutoPipeSentinel, StringComparison.InvariantCultureIgnoreCase))
        {
            connectionString = $@"\\.\pipe\{NamedPipeUtils.GenerateValidNamedPipeName()}";
        }

        // TODO: Support other transports
        if (NamedPipeUtils.TryGetPipeName(connectionString, out var pipeName))
        {
            if (_useDuplex)
            {
                var pipeStream = NamedPipeUtils.CreateNamedPipe(pipeName, PipeDirection.InOut);

                // The pipe is already created (bound/listening) at this point, so it's safe for
                // a reader of our stdout to connect as soon as it sees this line.
                Console.WriteLine($"{PipeReadyPrefix}{NamedPipeUtils.GetNamedPipePath(pipeName)}");
                Console.Out.Flush();
                Console.WriteLine($"Waiting for duplex pipe connection, {pipeName}");

                pipeStream.WaitForConnection();

                Console.WriteLine("Pipe connected!");

                var loggingStream = new LoggingStream(pipeStream, LoggingStream_OnRead, LoggingStream_OnWrite);

                input = loggingStream;
                output = loggingStream;
            }
            else
            {
                var pipeToClientName = pipeName + "_ToClient";
                var pipeToClient = NamedPipeUtils.CreateNamedPipe(pipeToClientName, PipeDirection.Out);

                var pipeFromClientName = pipeName + "_FromClient";
                var pipeFromClient = NamedPipeUtils.CreateNamedPipe(pipeFromClientName, PipeDirection.In);

                Console.WriteLine($"{PipeReadyPrefix}{NamedPipeUtils.GetNamedPipePath(pipeToClientName)}");
                Console.WriteLine($"{PipeReadyPrefix}{NamedPipeUtils.GetNamedPipePath(pipeFromClientName)}");
                Console.Out.Flush();
                Console.WriteLine($"Waiting for simplex pipe connections, {pipeToClientName} & {pipeFromClientName}");

                pipeToClient.WaitForConnection();
                pipeFromClient.WaitForConnection();

                Console.WriteLine("Pipes connected!");

                var loggingInputStream = new LoggingStream(pipeFromClient, LoggingStream_OnRead, LoggingStream_OnWrite);
                var loggingOutputStream = new LoggingStream(pipeToClient, LoggingStream_OnRead, LoggingStream_OnWrite);

                input = loggingInputStream;
                output = loggingOutputStream;
            }
            return;
        }
        else if (Uri.TryCreate(connectionString, UriKind.Absolute, out var connectionUri))
        {
            if (connectionUri.Scheme == "tcp")
            {

            }
        }
        else if (connectionString.Equals("std", StringComparison.InvariantCultureIgnoreCase))
        {
            input = Console.OpenStandardInput();
            output = Console.OpenStandardOutput();
            return;
        }

        throw new ArgumentException("Invalid connection string", nameof(connectionString));
    }

    private static void LoggingStream_OnWrite(object? sender, ArraySegment<byte> obj)
    {
        try
        {
            var str = Encoding.UTF8.GetString(obj.Array!, obj.Offset, obj.Count);
            System.Diagnostics.Debug.WriteLine($"Sent `{str}`");
        }
        catch
        {
            System.Diagnostics.Debug.WriteLine($"Sent {obj.Count} bytes");
        }
    }

    private static void LoggingStream_OnRead(object? sender, ArraySegment<byte> obj)
    {
        try
        {
            var str = Encoding.UTF8.GetString(obj.Array!, obj.Offset, obj.Count);
            System.Diagnostics.Debug.WriteLine($"Received `{str}`");
        }
        catch
        {
            System.Diagnostics.Debug.WriteLine($"Received {obj.Count} bytes");
        }
    }

    public static void ConnectToString(string connectionString, out Stream input, out Stream output)
    {
        var pipeName = NamedPipeUtils.GetPipeName(connectionString);

        if (_useDuplex)
        {
            var pipeStream = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            pipeStream.Connect();

            var loggingStream = new LoggingStream(pipeStream, LoggingStream_OnRead, LoggingStream_OnWrite);

            input = loggingStream;
            output = loggingStream;
        }
        else
        {
            var pipeToServer = new NamedPipeClientStream(".", pipeName + "_FromClient", PipeDirection.Out, PipeOptions.Asynchronous);
            var pipeFromServer = new NamedPipeClientStream(".", pipeName + "_ToClient", PipeDirection.In, PipeOptions.Asynchronous);

            pipeToServer.Connect();
            pipeFromServer.Connect();

            var loggingInputStream = new LoggingStream(pipeFromServer, LoggingStream_OnRead, LoggingStream_OnWrite);
            var loggingOutputStream = new LoggingStream(pipeToServer, LoggingStream_OnRead, LoggingStream_OnWrite);

            input = loggingInputStream;
            output = loggingOutputStream;
        }
    }
}
