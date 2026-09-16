using OmniSharp.Extensions.DebugAdapter.Protocol.Requests;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Microsoft.Iris.DebugAdapter.Server.Handlers;

internal class SourceHandler(DebugSymbolResolver symbolResolver) : ISourceHandler, ILoadedSourcesHandler
{
    private const string MIME_IRIS_UIX_XML = "application/vnd.microsoft.iris.uix+xml";

    public async Task<SourceResponse> Handle(SourceArguments request, CancellationToken cancellationToken)
    {
        Debugger.Launch();
        Debugger.Break();

        var sourceMap = await symbolResolver.GetForFile(request.Source?.Name, cancellationToken);
        if (sourceMap is null)
            return new SourceResponse();

        var source = sourceMap.Sources.FirstOrDefault();

        if (source?.Content is { } content)
            return new()
            {
                Content = content,
                MimeType = MIME_IRIS_UIX_XML
            };

        if (source?.Url is { } url && File.Exists(url))
            return new()
            {
                Content = await File.ReadAllTextAsync(url, cancellationToken),
                MimeType = MIME_IRIS_UIX_XML
            };

        return new();
    }

    public async Task<LoadedSourcesResponse> Handle(LoadedSourcesArguments request, CancellationToken cancellationToken)
    {
        Debugger.Launch();
        Debugger.Break();

        return new()
        {
            Sources = []
        };
    }
}
