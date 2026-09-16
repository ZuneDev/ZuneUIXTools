using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Iris.Debug.SourceMap;
using Microsoft.Iris.Debug.SourceMap.Serialization;

namespace Microsoft.Iris.DebugAdapter;

public class DebugSymbolResolver(string symbolDir, string? sourceDir)
{
    private readonly DirectoryInfo _symbolDir = new(symbolDir);
    private readonly DirectoryInfo? _sourceDir = sourceDir is not null ? new(sourceDir) : null;

    public async Task<SourceMapRecord?> GetForFile(string? file, CancellationToken cancellationToken = default)
    {
        if (file is null)
            return null;

        var fileName = $"{file}.sourcemap";
        var sourceMapFile = FindFile(fileName, _symbolDir);

        if (sourceMapFile is null)
            return null;
        
        await using var stream = sourceMapFile.OpenRead();
        var sourceMap = await JsonSourceMapSerializer.DeserializeAsync(
            stream, _sourceDir?.FullName ?? "", cancellationToken);

        foreach (var sourceRecord in sourceMap.Sources.Where(s => s.Content is null && s.Url is not null))
        {
            var sourceFile = FindFile(file, _sourceDir);
            if (sourceFile is null)
                continue;
                
            await using var sourceStream = sourceFile.OpenRead();
            using var sourceReader = new StreamReader(sourceStream);
            sourceRecord.Content = await sourceReader.ReadToEndAsync(cancellationToken);
        }

        return sourceMap;
    }

    private static FileInfo? FindFile(string fileName, DirectoryInfo? dir)
    {
        return dir?
            .EnumerateFiles()
            .FirstOrDefault(f => AreEquivalentFileNames(f.Name, fileName));
    }

    private static bool AreEquivalentFileNames(string fileName1, string fileName2)
    {
        // NOTE: Assumes Windows. Should be trivial to support other filesystems later.
        return fileName1.Equals(fileName2, StringComparison.InvariantCultureIgnoreCase);
    }
}
