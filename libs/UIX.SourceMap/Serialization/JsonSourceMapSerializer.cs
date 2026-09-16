using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Iris.Debug.SourceMap.Serialization.Vlq;

namespace Microsoft.Iris.Debug.SourceMap.Serialization;

public static class JsonSourceMapSerializer
{
    private static readonly JsonSerializerOptions _jsonSerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };
    
    public static async Task<SourceMapRecord> DeserializeAsync(Stream jsonStream, string baseUrl,
        CancellationToken cancellationToken = default)
    {
        var sourceMap = await JsonSerializer.DeserializeAsync<JsonSourceMap>(jsonStream,
            _jsonSerializerOptions, cancellationToken);
        
        return Decode(sourceMap, baseUrl);
    }

    public static async Task SerializeAsync(Stream jsonStream, SourceMapRecord sourceMap, string baseUrl,
        CancellationToken cancellationToken = default)
    {
        var jsonSourceMap = Encode(sourceMap, baseUrl);
        await JsonSerializer.SerializeAsync(jsonStream, jsonSourceMap, _jsonSerializerOptions, cancellationToken);
    }
    
    internal static SourceMapRecord Decode(JsonSourceMap sourceMap, string baseUrl)
    {
        SourceMapRecord decodedSourceMap = new(sourceMap.File, [], []);

        var sourceUrlPrefix = "";
        if (sourceMap.SourceRoot != null)
        {
            sourceUrlPrefix = sourceMap.SourceRoot;
            
            if (sourceUrlPrefix.Length >= 1 && sourceUrlPrefix[^1] != '/')
                sourceUrlPrefix += '/';
        }

        for (var sourceIndex = 0; sourceIndex < sourceMap.Sources.Length; sourceIndex++)
        {
            var source = sourceMap.Sources[sourceIndex];
            
            SourceRecord decodedSource = new()
            {
                Url = source is not null
                    ? baseUrl + sourceUrlPrefix + source
                    : null,
                Content = sourceMap.SourcesContent.Length > sourceIndex
                    ? sourceMap.SourcesContent[sourceIndex]
                    : null,
                Ignored = sourceMap.IgnoreList.Contains(sourceIndex),
            };

            decodedSourceMap.Sources.Add(decodedSource);
        }

        int currentSourceIndex = 0, currentNameIndex = 0;
        long currentGeneratedLine = 0, currentGeneratedColumn = 0;
        long currentSourceLine = 0, currentSourceColumn = 0;
        foreach (var mapGroup in sourceMap.Mappings.Split(';'))
        {
            foreach (var mapSegment in mapGroup.Split(','))
            {
                var mapFields = Base64VlqDecoder.Decode(mapSegment);

                currentGeneratedColumn += mapFields[0];

                MappingRecord decodedMappingRecord = new()
                {
                    GeneratedPosition = new((uint)currentGeneratedLine, (uint)currentGeneratedColumn)
                };

                if (mapFields.Count < 4)
                    goto nextMapSegment;

                currentSourceIndex += mapFields[1];
                currentSourceLine += mapFields[2];
                currentSourceColumn += mapFields[3];

                decodedMappingRecord.OriginalPosition = new OriginalPositionRecord(
                    (uint)currentSourceLine, (uint)currentSourceColumn,
                    decodedSourceMap.Sources[currentSourceIndex]);

                if (mapFields.Count < 5)
                    goto nextMapSegment;
                
                currentNameIndex += mapFields[4];
                decodedMappingRecord.Name = sourceMap.Names[currentNameIndex];
                
                if (mapFields.Count < 7)
                    goto nextMapSegment;
                
                // Custom Iris extension
                var sourceEndLine = currentSourceLine + mapFields[5];
                var sourceEndColumn = currentSourceColumn + mapFields[6];
                decodedMappingRecord.OriginalPosition = new OriginalSpanRecord(
                    decodedMappingRecord.OriginalPosition,
                    (uint)sourceEndLine, (uint)sourceEndColumn);

            nextMapSegment:
                decodedSourceMap.Mappings.Add(decodedMappingRecord);
            }

            ++currentGeneratedLine;
            currentGeneratedColumn = 0;
        }

        return decodedSourceMap;
    }

    internal static JsonSourceMap Encode(SourceMapRecord sourceMap, string baseUrl, string sourceRoot = "")
    {
        if (sourceRoot.Length > 0 && !sourceRoot.EndsWith("/"))
            sourceRoot += "/";
        
        if (baseUrl.Length > 0 && !baseUrl.EndsWith("/"))
            baseUrl += "/";
        
        JsonSourceMap jsonSourceMap = new()
        {
            File = sourceMap.File,
            SourceRoot = sourceRoot,
            Sources = new string[sourceMap.Sources.Count],
            SourcesContent = new string[sourceMap.Sources.Count],
            IgnoreList = new(),
        };
        
        Dictionary<string, int> sourceUrlIndexMap = new(sourceMap.Sources.Count);
        for (var s = 0; s < sourceMap.Sources.Count; ++s)
        {
            var sourceRecord = sourceMap.Sources[s];                   
            
            var relativeSourceUrl = sourceRecord.Url.StartsWith(baseUrl)
                ? sourceRecord.Url[baseUrl.Length..]
                : sourceRecord.Url;
            
            if (!sourceUrlIndexMap.ContainsKey(sourceRecord.Url))
                sourceUrlIndexMap[sourceRecord.Url] = s;
            
            jsonSourceMap.Sources[s] = relativeSourceUrl;
            jsonSourceMap.SourcesContent[s] = sourceRecord.Content;
            
            if (sourceRecord.Ignored)
                jsonSourceMap.IgnoreList.Add(s);
        }

        StringBuilder completeMappingsStringBuilder = new(), mappingStringBuilder = new();
        Dictionary<string, int> nameMap = new();
        int availableNameIndex = 0, currentNameIndex = 0, currentSourceIndex = 0;
        long currentGeneratedLine = 0, currentGeneratedColumn = 0,
            currentOriginalLine = 0, currentOriginalColumn = 0;
        
        foreach (var mappingRecord in sourceMap.Mappings.OrderBy(m => m.GeneratedPosition))
        {
            // Skip to the correct generated line if we're not already on it
            var relativeGeneratedLine = mappingRecord.GeneratedPosition.Line - currentGeneratedLine;
            if (relativeGeneratedLine > 0)
            {
                mappingStringBuilder.Append(';', (int)relativeGeneratedLine);
                currentGeneratedLine = mappingRecord.GeneratedPosition.Line;
            }
            
            // Encode field 1 (required), generated column
            var relativeGeneratedColumn = mappingRecord.GeneratedPosition.Column - currentGeneratedColumn;
            Base64VlqEncoder.Encode(mappingStringBuilder, (int)relativeGeneratedColumn);
            currentGeneratedColumn = mappingRecord.GeneratedPosition.Column;
            
            if (mappingRecord.OriginalPosition is null)
                goto finishMapping;
            
            if (mappingRecord.OriginalPosition.Source is null)
                throw new InvalidOperationException("A mapping record with a source position must specify a source file.");
            
            // Encode field 2 (optional), original source index
            var sourceIndex = sourceUrlIndexMap[mappingRecord.OriginalPosition.Source.Url];
            Base64VlqEncoder.Encode(mappingStringBuilder, currentSourceIndex - sourceIndex);
            currentSourceIndex = sourceIndex;
            
            // Encode field 3 (required if field 2 is present), original source line
            var relativeOriginalLine = mappingRecord.OriginalPosition.Line - currentOriginalLine;
            Base64VlqEncoder.Encode(mappingStringBuilder, (int)relativeOriginalLine);
            currentOriginalLine = mappingRecord.OriginalPosition.Line;
            
            // Encode field 4 (required if field 2 is present), original source column
            var relativeOriginalColumn = mappingRecord.OriginalPosition.Column - currentOriginalColumn;
            Base64VlqEncoder.Encode(mappingStringBuilder, (int)relativeOriginalColumn);
            currentOriginalColumn = mappingRecord.OriginalPosition.Column;
            
            if (mappingRecord.Name is null)
                goto finishMapping;
            
            if (!nameMap.TryGetValue(mappingRecord.Name, out var nameIndex))
            {
                nameIndex = availableNameIndex++;
                nameMap.Add(mappingRecord.Name, nameIndex);
            }
            
            // Encode field 5 (optional), name index
            Base64VlqEncoder.Encode(mappingStringBuilder, nameIndex - currentNameIndex);
            currentNameIndex = nameIndex;
            
            // Custom extension to ECMA426 for Iris: source spans
            if (mappingRecord.OriginalPosition is not OriginalSpanRecord spanRecord)
                goto finishMapping;
            
            // These fields are relative but do not update the current line & column.
            // This allows ECMA426-compliant tools to decode the source map without errors,
            // even if they don't know about or understand these fields.

            // Encode field 6 (optional), original span end line
            var relativeOriginalEndLine = spanRecord.EndLine - currentOriginalLine;
            Base64VlqEncoder.Encode(mappingStringBuilder, (int)relativeOriginalEndLine);

            // Encode field 7 (required if field 6 is present), original span end column
            var relativeOriginalEndColumn = spanRecord.EndColumn - currentOriginalColumn;
            Base64VlqEncoder.Encode(mappingStringBuilder, (int)relativeOriginalEndColumn);

            finishMapping:
            mappingStringBuilder.Append(',');
            completeMappingsStringBuilder.Append(mappingStringBuilder);
            mappingStringBuilder.Clear();
        }
        
        // Remove trailing comma
        if (completeMappingsStringBuilder.Length > 0)
            completeMappingsStringBuilder.Remove(completeMappingsStringBuilder.Length - 1, 1);
        
        jsonSourceMap.Names = [.. nameMap.Keys];
        jsonSourceMap.Mappings = completeMappingsStringBuilder.ToString();

        return jsonSourceMap;
    }
}