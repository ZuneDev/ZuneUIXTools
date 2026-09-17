using System.Collections.Generic;
using System.Linq;

namespace Microsoft.Iris.Debug.SourceMap;

public class MappingRecordCollection : List<MappingRecord>
{
    public MappingRecord GetNearestMappingToSource(PositionRecord generatedPosition)
    {
        return this
            .Where(m => m.OriginalPosition is not null)
            .OrderBy(m => m.GeneratedPosition)
            .SkipWhile(m => m.GeneratedPosition < generatedPosition)
            .FirstOrDefault();
    }
    
    public MappingRecord GetNearestMappingToGenerated(PositionRecord originalPosition)
    {
        return this
            .OrderBy(m => m.OriginalPosition)
            .ThenBy(m => m.OriginalPosition is OriginalSpanRecord originalSpanRecord
                ? originalSpanRecord.EstimateLength()
                : long.MaxValue)
            .SkipWhile(m => m.OriginalPosition < originalPosition)
            .FirstOrDefault(m => m.OriginalPosition is not OriginalSpanRecord originalSpanRecord
                || originalSpanRecord.Contains(originalPosition));
    }
    
    public void AddSpan(uint generatedLine, uint generatedColumn,
        uint sourceStartLine, uint sourceStartColumn,
        uint sourceEndLine, uint sourceEndColumn,
        SourceRecord sourceRecord)
    {
        Add(new MappingRecord
        {
            GeneratedPosition = new PositionRecord(generatedLine, generatedColumn),
            OriginalPosition = new OriginalSpanRecord(
                sourceStartLine, sourceStartColumn, sourceEndLine, sourceEndColumn, sourceRecord),
            Name = "",
        });
    }
    
    public void AddSpan(uint generatedLine, uint generatedColumn,
        PositionRecord sourceStart, PositionRecord sourceEnd, SourceRecord sourceRecord)
    {
        Add(new MappingRecord
        {
            GeneratedPosition = new PositionRecord(generatedLine, generatedColumn),
            OriginalPosition = new OriginalSpanRecord(sourceStart, sourceEnd, sourceRecord),
            Name = "",
        });
    }
}