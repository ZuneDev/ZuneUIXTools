using System;
using System.Collections.Generic;

namespace Microsoft.Iris.Debug.SourceMap;

public record PositionRecord(uint Line, uint Column) : IComparable<PositionRecord>, IComparable
{
    public virtual int CompareTo(PositionRecord other)
    {
        if (ReferenceEquals(this, other)) return 0;
        if (other is null) return 1;
        var lineComparison = Line.CompareTo(other.Line);
        if (lineComparison != 0) return lineComparison;
        return Column.CompareTo(other.Column);
    }

    public static bool operator <(PositionRecord left, PositionRecord right) => Comparer<PositionRecord>.Default.Compare(left, right) < 0;

    public static bool operator >(PositionRecord left, PositionRecord right) => Comparer<PositionRecord>.Default.Compare(left, right) > 0;

    public static bool operator <=(PositionRecord left, PositionRecord right) => Comparer<PositionRecord>.Default.Compare(left, right) <= 0;

    public static bool operator >=(PositionRecord left, PositionRecord right) => Comparer<PositionRecord>.Default.Compare(left, right) >= 0;

    public int CompareTo(object obj)
    {
        if (obj is null) return 1;
        if (ReferenceEquals(this, obj)) return 0;
        return obj is PositionRecord other ? CompareTo(other) : throw new ArgumentException($"Object must be of type {nameof(PositionRecord)}");
    }
}

public record OriginalPositionRecord(uint Line, uint Column, SourceRecord Source)
    : PositionRecord(Line, Column)
{
    public OriginalPositionRecord(PositionRecord position, SourceRecord source)
        : this(position.Line, position.Column, source)
    {
    }
    
    public override int CompareTo(PositionRecord other)
    {
        if (other is OriginalPositionRecord otherOriginal
            && Source.Url is not null && otherOriginal.Source.Url is not null)
            return string.Compare(Source.Url, otherOriginal.Source.Url, StringComparison.Ordinal);
        
        return base.CompareTo(other);
    }
}

public record OriginalSpanRecord(uint Line, uint Column, uint EndLine, uint EndColumn, SourceRecord Source)
    : OriginalPositionRecord(Line, Column, Source)
{
    public OriginalSpanRecord(PositionRecord startPosition, PositionRecord endPosition, SourceRecord source)
        : this(startPosition.Line, startPosition.Column, endPosition.Line, endPosition.Column, source)
    {
    }
    
    public OriginalSpanRecord(OriginalPositionRecord position, uint endLine, uint endColumn)
        : this(position.Line, position.Column, endLine, endColumn, position.Source)
    {
    }
    
    public uint StartLine => Line;
    public uint StartColumn => Column;
    
    public PositionRecord Start => new(StartLine, StartColumn);
    public PositionRecord End => new(EndLine, EndColumn);
    
    public bool Contains(PositionRecord position) => Start <= position && position < End;

    public bool Overlaps(PositionRecord start, PositionRecord end) => start <= End && Start <= end;
    
    public bool Overlaps(OriginalSpanRecord span) => Overlaps(span.Start, span.End);

    public bool Overlaps(PositionRecord position)
    {
        return position is OriginalSpanRecord span
            ? Overlaps(span.Start, span.End)
            : Contains(position);
    }

    public long EstimateLength()
    {
        if (StartLine == EndLine)
            return EndColumn - StartColumn;

        return 100 * (StartLine - EndLine) - StartColumn + EndColumn;
    }
}