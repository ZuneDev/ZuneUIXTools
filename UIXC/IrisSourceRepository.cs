using Errata;
using Microsoft.Iris;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Iris.Data;
using Microsoft.Iris.Markup;

namespace UIXC;

public class IrisSourceRepository(IEnumerable<string?> compilands) : ISourceRepository
{
    private readonly Dictionary<string, Source> _sourceCache = compilands
        .Where(c => c is not null).Cast<string>()
        .Where(c => !c.Contains(Uri.SchemeDelimiter))
        .Select(c => (c, CreateSource(c)))
        .ToDictionary();

    public IrisSourceRepository(CompilerInput[] compilands, CompilerInput? sharedBinaryDataTable)
        : this(compilands.Select(c => c.SourceFileName).Append(sharedBinaryDataTable?.SourceFileName))
    {
    }

    public bool TryGet(string uri, [NotNullWhen(true)] out Source? source)
    {
        if (_sourceCache.TryGetValue(uri, out source))
            return true;
        
        try
        {
            _sourceCache[uri] = source = CreateSource(uri);
        }
        catch
        {
            return false;
        }
        
        return true;
    }
    
    private static Source CreateSource(string uri)
    {
        var resource = ResourceManager.AcquireResource(uri);
        var loadResult = MarkupLoadResult.Create(uri, resource);
        if (!loadResult.IsSource)
            throw new InvalidOperationException($"Resource '{uri}' is not source: {loadResult.GetType().FullName}");
        
        var sourceText = System.Text.Encoding.UTF8.GetString(resource.Span);
        return new Source(uri, sourceText);
    }
}
