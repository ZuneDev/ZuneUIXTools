using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Iris.Data;
using Microsoft.Iris.Debug.SourceMap;
using Microsoft.Iris.Debug.SourceMap.Serialization;

using DapSource = OmniSharp.Extensions.DebugAdapter.Protocol.Models.Source;

namespace Microsoft.Iris.DebugAdapter;

public class DebugSymbolResolver(string symbolDir, string? sourceDir)
{
    private readonly DirectoryInfo _symbolDir = new(symbolDir);
    private readonly DirectoryInfo? _sourceDir = sourceDir is not null ? new(sourceDir) : null;
    private readonly Dictionary<string, SourceMapRecord> _sourceMapCache = new();

    public async Task<SourceMapRecord?> GetForFileAsync(DapSource? source, CancellationToken cancellationToken = default)
    {
        if (source is null)
            return null;
        
        return await GetForFileAsync(source.Path ?? source.Name, cancellationToken);
    }
    
    public async Task<SourceMapRecord?> GetForFileAsync(string? file, CancellationToken cancellationToken = default)
    {
        if (file is null)
            return null;
        
        if (_sourceMapCache.TryGetValue(file, out var sourceMap))
            return sourceMap;

        var fileName = $"{file}.map";
        var sourceMapFile = FindFile(fileName, _symbolDir);

        if (sourceMapFile is null)
            return null;
        
        sourceMap = await ReadSourceMap(sourceMapFile, cancellationToken);
        _sourceMapCache[file] = sourceMap;
        return sourceMap;
    }

    public async IAsyncEnumerable<SourceMapRecord> GetAllAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var symbolFile in _symbolDir.EnumerateFiles())
        {
            if (!symbolFile.FullName.EndsWith(".map", StringComparison.InvariantCultureIgnoreCase))
                continue;

            yield return await ReadSourceMap(symbolFile, cancellationToken);
        }
    }

    private async Task<SourceMapRecord> ReadSourceMap(FileInfo sourceMapFile, CancellationToken cancellationToken = default)
    {
        await using var stream = sourceMapFile.OpenRead();
        var sourceMap = await JsonSourceMapSerializer.DeserializeAsync(
            stream, _sourceDir?.FullName ?? "", cancellationToken);

        foreach (var sourceRecord in sourceMap.Sources.Where(s => s.Content is null && s.Url is not null))
        {
            var sourceFile = FindFile(sourceRecord.Url, _sourceDir);
            if (sourceFile is null)
                continue;
                
            await using var sourceStream = sourceFile.OpenRead();
            using var sourceReader = new StreamReader(sourceStream);
            sourceRecord.Content = await sourceReader.ReadToEndAsync(cancellationToken);
        }

        return sourceMap;
    }
    
    private static FileInfo? FindFile(string filePath, DirectoryInfo? dir)
    {
        var fileName = Resource.GetResourceFileName(filePath);
        
        return dir?
            .EnumerateFiles()
            .Select(f =>
            {
                var rank = int.MaxValue;
                if (AreEquivalentFileNames(f.FullName, filePath))
                    rank = 0;
                else if (AreEquivalentFileNames(f.Name, fileName))
                    rank = 1;
                return (f, rank);
            })
            .Where(a => a.rank != int.MaxValue)
            .OrderBy(a => a.rank)
            .FirstOrDefault().f;
    }

    private static bool AreEquivalentFileNames(string fileName1, string fileName2)
    {
        // NOTE: Assumes Windows. Should be trivial to support other filesystems later.
        return fileName1.Equals(fileName2, StringComparison.InvariantCultureIgnoreCase);
    }
}
