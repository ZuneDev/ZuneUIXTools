using System.Collections.Generic;

namespace Microsoft.Iris.Debug.SourceMap.Serialization;

internal sealed class JsonSourceMap
{
    public int Version { get; } = 3;
    public string File { get; set; }
    public string SourceRoot { get; set; }
    public string[] Sources { get; set; }
    public string[] SourcesContent { get; set; }
    public string[] Names { get; set; }
    public string Mappings { get; set; }
    public HashSet<int> IgnoreList { get; set; }
}