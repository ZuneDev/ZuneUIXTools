using System.Collections.Generic;

namespace Microsoft.Iris.Debug.SourceMap;

public sealed record SourceMapRecord(string File, List<SourceRecord> Sources, MappingRecordCollection Mappings);