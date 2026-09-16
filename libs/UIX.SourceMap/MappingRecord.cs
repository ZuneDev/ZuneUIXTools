using System;
using System.Collections.Generic;

namespace Microsoft.Iris.Debug.SourceMap;

public class MappingRecord : IComparable<MappingRecord>, IComparable
{
    public PositionRecord GeneratedPosition { get; set; }
    public OriginalPositionRecord OriginalPosition { get; set; }
    public string Name { get; set; }

    public int CompareTo(MappingRecord other)
    {
        if (ReferenceEquals(this, other)) return 0;
        if (other is null) return 1;
        return Comparer<PositionRecord>.Default.Compare(GeneratedPosition, other.GeneratedPosition);
    }

    public int CompareTo(object obj)
    {
        if (obj is null) return 1;
        if (ReferenceEquals(this, obj)) return 0;
        return obj is MappingRecord other ? CompareTo(other) : throw new ArgumentException($"Object must be of type {nameof(MappingRecord)}");
    }

    public static bool operator <(MappingRecord left, MappingRecord right) => Comparer<MappingRecord>.Default.Compare(left, right) < 0;

    public static bool operator >(MappingRecord left, MappingRecord right) => Comparer<MappingRecord>.Default.Compare(left, right) > 0;

    public static bool operator <=(MappingRecord left, MappingRecord right) => Comparer<MappingRecord>.Default.Compare(left, right) <= 0;

    public static bool operator >=(MappingRecord left, MappingRecord right) => Comparer<MappingRecord>.Default.Compare(left, right) >= 0;
}