namespace Microsoft.Iris.DebugAdapter.Server;

public class IrisDebugServerOptions
{
    public required string ConnectionString { get; set; }

    public required string SymbolDir { get; set; }

    public string? SourceDir { get; set; }
}
