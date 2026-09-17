using System.Collections.Generic;
using OmniSharp.Extensions.DebugAdapter.Protocol.Requests;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OmniSharp.Extensions.DebugAdapter.Protocol.Models;

namespace Microsoft.Iris.DebugAdapter.Server.Handlers;

internal class SourceHandler(DebugSymbolResolver symbolResolver) : ISourceHandler, ILoadedSourcesHandler
{
    private const string MIME_IRIS_UIX_XML = "application/vnd.microsoft.iris.uix+xml";
    private static readonly SourceResponse EmptySourceResponse = new()
    {
        Content = ""
    };

    public async Task<SourceResponse> Handle(SourceArguments request, CancellationToken cancellationToken)
    {
        var sourceMap = await symbolResolver.GetForFile(request.Source?.Path ?? request.Source?.Name, cancellationToken);
        if (sourceMap is null)
        {
            System.Diagnostics.Debug.WriteLine($"Source not found for file: {request.Source?.Name}");
            return EmptySourceResponse;
        }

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

        return EmptySourceResponse;
    }

    public async Task<LoadedSourcesResponse> Handle(LoadedSourcesArguments request, CancellationToken cancellationToken)
    {
        List<Source> sources = [];

        await foreach (var sourceMap in symbolResolver.GetAllAsync(cancellationToken))
        {
            Source source = new()
            {
                // TODO: Swap these properties in the decompiler
                Name = sourceMap.Sources.First().Url,
                Path = sourceMap.File
            };
            sources.Add(source);
        }
        
        return new()
        {
            Sources = sources
        };
    }
}
