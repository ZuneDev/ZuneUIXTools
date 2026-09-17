using Microsoft.Extensions.DependencyInjection;
using Microsoft.Iris.Debug;
using Microsoft.Iris.Debug.Data;
using Microsoft.Iris.DebugAdapter.Server.Handlers;
using OmniSharp.Extensions.DebugAdapter.Protocol.Events;
using OmniSharp.Extensions.DebugAdapter.Server;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Iris.DebugAdapter.Server.State;
using Microsoft.Iris.Markup;
using Microsoft.Iris.Session;

namespace Microsoft.Iris.DebugAdapter.Server;

public class IrisDebugAdapterServer : IDebuggerServer, IRemoteDebuggerState, IDisposable
{
    private readonly TaskCompletionSource<bool> _serverStopped;
    private readonly ManualResetEventSlim _continueSignal = new(initialState: false);
    private readonly ManualResetEventSlim _serverStarted = new(initialState: false);
    private Stream _inputStream, _outputStream;
    private InterpreterCommand _debuggerCommand;
    
    private readonly DebugSymbolResolver _symbolResolver;
    private readonly ApplicationState _applicationState;

    public IrisDebugAdapterServer(IrisDebugServerOptions options)
    {
        _serverStopped = new();
        
        _symbolResolver = new(options.SymbolDir, options.SourceDir);
        _applicationState = new();

        Options = options;
        ConnectionString = options.ConnectionString;
    }

    internal IrisDebugServerOptions Options { get; }

    internal DebugAdapterServer? Server { get; private set; }

    public InterpreterCommand DebuggerCommand
    {
        get => _debuggerCommand;
        set
        {
            var previousCommand = _debuggerCommand;
            _debuggerCommand = value;

            if (value != previousCommand && value is not InterpreterCommand.Break)
                _continueSignal.Set();
        }
    }

    public string ConnectionString { get; }

    /// <summary>
    /// Start the debug server listening.
    /// </summary>
    /// <returns>A task that completes when the server is ready.</returns>
    public async Task StartAsync()
    {
        Server = DebugAdapterServer.Create(options =>
        {
            options
                .WithInput(_inputStream)
                .WithOutput(_outputStream)
                .WithServices(serviceCollection =>
                    serviceCollection
                        .AddOptions()
                        .AddSingleton<IDebuggerServer>(this)
                        .AddSingleton(_symbolResolver)
                        .AddSingleton(_applicationState)
                )
                // TODO: Consider replacing all WithHandler with AddSingleton
                .WithHandler<AttachHandler>()
                //.WithHandler<DisconnectHandler>()
                .WithHandler<BreakpointHandler>()
                //.WithHandler<ConfigurationDoneHandler>()
                .WithHandler<ThreadsHandler>()
                .WithHandler<StackTraceHandler>()
                //.WithHandler<ScopesHandler>()
                //.WithHandler<VariablesHandler>()
                .WithHandler<ContinueHandler>()
                .WithHandler<NextHandler>()
                .WithHandler<PauseHandler>()
                .WithHandler<StepInHandler>()
                //.WithHandler<StepOutHandler>()
                .WithHandler<SourceHandler>()
                //.WithHandler<SetVariableHandler>()
                //.WithHandler<DebugEvaluateHandler>()
                // The OnInitialize delegate gets run when we first receive the _Initialize_ request:
                // https://microsoft.github.io/debug-adapter-protocol/specification#Requests_Initialize
                .OnInitialize(async (server, _, cancellationToken) =>
                {
                    System.Diagnostics.Debug.WriteLine("SERVER: OnInitialize called");
                    Console.WriteLine("SERVER: OnInitialize called");
                })
                .OnInitialized((_, _, response, _) =>
                {
                    System.Diagnostics.Debug.WriteLine("SERVER: OnInitialized called");
                    Console.WriteLine("SERVER: OnInitialized called");
                    return Task.CompletedTask;
                })
            ;
        });
        
        _serverStarted.Set();
        await Server.Initialize(CancellationToken.None).ConfigureAwait(false);

        Connected?.Invoke(this, EventArgs.Empty);

        await WaitForShutdownAsync().ConfigureAwait(false);
    }

    public void Dispose()
    {
        // Note that the lifetime of the DebugContext is longer than the debug server;
        // It represents the debugger on the PowerShell process we're in,
        // while a new debug server is spun up for every debugging session
        //_psesHost.DebugContext.IsDebugServerActive = false;
        Server?.Dispose();
        _inputStream.Dispose();
        _outputStream.Dispose();
        _serverStopped.SetResult(true);
    }

    public async Task WaitForShutdownAsync() => await _serverStopped.Task.ConfigureAwait(false);

    public event EventHandler? SessionEnded;
    public event Action<IDebuggerState, object>? Connected;

    internal void OnSessionEnded() => SessionEnded?.Invoke(this, EventArgs.Empty);

    public MarkupLineNumberEntry[] OnLineNumberTableRequested(string uri)
    {
        return [];
    }

    public void LogInterpreterEnter(InterpreterContext interpreterContext)
    {
        _applicationState.StackFrames.Push(new(interpreterContext));
    }

    public void LogInterpreterExit(InterpreterContext interpreterContext)
    {
        var completedStackFrame = _applicationState.StackFrames.Pop();
        // if (!interpreterContext.LoadResult.Uri.Equals(completedStackFrame.InterpreterContext.LoadResult.Uri))
        //     throw new UnreachableException($"Completed stack frame didn't match: {completedStackFrame.InterpreterContext.LoadResult.Uri} != {interpreterContext.LoadResult.Uri}");
    }

    public void LogInterpreterDecode(object context, InterpreterInstruction instruction)
    {
        var currentStackFrame = _applicationState.StackFrames.Peek();
        // if (!currentStackFrame.InterpreterContext.LoadResult.Uri.Equals(instruction.LoadUri))
        //     throw new UnreachableException($"Completed stack frame didn't match: {currentStackFrame.InterpreterContext.LoadResult.Uri} != {instruction.LoadUri}");
        
        currentStackFrame.CurrentOffset = instruction.Offset;
    }

    public void LogInterpreterExecute(object context, InterpreterEntry entry)
    {
    }

    public void LogInterpreterException(ErrorRecord errorRecord)
    {
        // TODO: Break on exceptions
    }

    public void LogDispatcher(string message)
    {
    }

    public void WaitForContinue()
    {
        if (DebuggerCommand is InterpreterCommand.Break)
        {
            _continueSignal.Reset();
            
            _serverStarted.Wait();
            if (Server is null)
                return;
            
            Server.SendStopped(new()
            {
                Reason = new("pause"),
                ThreadId = 0,
            });

            _continueSignal.Wait();
            
            Server.SendContinued(new()
            {
                ThreadId = 0,
            });
        }
    }

    public void Start()
    {
        ConnectionStringHelper.CreateFromString(ConnectionString, out _inputStream, out _outputStream);

        Thread serverThread = new(() =>
        {
            _ = StartAsync()
                .ContinueWith(t =>
                {
                    if (t.Exception is not null)
                        System.Diagnostics.Debug.WriteLine(t.Exception);
                });
        });
        serverThread.Name = "DebugAdapterServerThread";
        serverThread.IsBackground = true;
        serverThread.Start();
    }
}
