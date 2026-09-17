using Spectre.Console;
using Spectre.Console.Cli;
using System.ComponentModel;
using Microsoft.Iris.Debug.SourceMap;
using Microsoft.Iris.DebugAdapter;

namespace UIXC.Commands;

public class ResolveSymbolCommand : AsyncCommand<ResolveSymbolCommand.Settings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings)
    {
        DebugSymbolResolver symbolResolver = new(settings.SymbolDir, settings.SourceDir);
        var sourceMap = await symbolResolver.GetForFileAsync(settings.FileName);
        if (sourceMap is null)
        {
            AnsiConsole.MarkupLineInterpolated($"[red]No source map found for '{settings.FileName}'.[/]");
            return 1;
        }

        OriginalPositionRecord? sourcePosition;

        if (settings.Position.StartsWith("0x"))
        {
            // Resolve offset to source position
            var offset = uint.Parse(settings.Position[2..], System.Globalization.NumberStyles.HexNumber);
            
            var mappingRecord = sourceMap.Mappings.GetNearestMappingToSource(new(0, offset));
            sourcePosition = mappingRecord?.OriginalPosition;
            
            if (sourcePosition is null)
            {
                AnsiConsole.MarkupLineInterpolated($"[red]No source position found for offset 0x{offset:X8}.[/]");
                return -1;
            }
            
            AnsiConsole.MarkupLineInterpolated($"[green]Offset 0x{mappingRecord!.GeneratedPosition.Column:X8} maps to source position line {sourcePosition.Line + 1}, column {sourcePosition.Column + 1}[/]");
        }
        else
        {
            // Resolve source position to offset
            uint line, column;
            var separatorIndex = settings.Position.IndexOf(':');
            if (separatorIndex > -1)
            {
                line = uint.Parse(settings.Position[..separatorIndex]);
                column = uint.Parse(settings.Position[(separatorIndex + 1)..]);
            }
            else
            {
                line = uint.Parse(settings.Position);
                column = uint.MaxValue;
            }

            var mappingRecord = sourceMap.Mappings.GetNearestMappingToGenerated(new(line - 1, column - 1));
            sourcePosition = mappingRecord?.OriginalPosition;
            
            if (sourcePosition is null)
            {
                AnsiConsole.MarkupLineInterpolated($"[red]No offset found for source position line {line}, column {column}.[/]");
                return -1;
            }

            AnsiConsole.MarkupLineInterpolated($"[green]Source position line {line}, column {column} maps to offset 0x{mappingRecord!.GeneratedPosition.Column:X8}[/]");
        }

        if (settings.ShowSnippet && sourcePosition is OriginalSpanRecord sourceSpan)
        {
            var actualStartLine = (int)sourceSpan.Start.Line;
            var actualStartColumn = (int)sourceSpan.Start.Column;
            var actualEndLine = (int)sourceSpan.End.Line;
            var actualEndColumn = (int)sourceSpan.End.Column;
            
            var source = sourceMap.Sources.First().Content;
            var sourceLines = source.Split('\n');
            
            // Highlight relevant segment
            
            // Code snippet may include characters that need to be escaped, but escaping them might mess up the
            // character offsets. This keeps calculates how much we need to adjust the column offsets.
            var startLineBefore = sourceLines[actualStartLine][..actualStartColumn];
            var startLineAfter = sourceLines[actualStartLine][actualStartColumn..];
            
            var escapedStartLineBefore = startLineBefore.EscapeMarkup();
            var escapedStartLineAfter = startLineAfter.EscapeMarkup();
            sourceLines[actualStartLine] = escapedStartLineBefore
                .Insert(actualStartColumn - startLineBefore.Length + escapedStartLineBefore.Length, "[black on yellow]")
                + escapedStartLineAfter;

            var adjustedEndColumn = (int)sourceSpan.End.Column;
            if (actualStartLine == actualEndLine)
                adjustedEndColumn += "[black on yellow]".Length;
            sourceLines[actualEndLine] = sourceLines[actualEndLine].Insert(adjustedEndColumn, "[/]");
            
            var sourceSnippetLines = sourceLines[actualStartLine..(actualEndLine + 1)];
            var sourceSnippet = string.Join("\n", sourceSnippetLines);
            AnsiConsole.Write(new Panel(sourceSnippet).Header($"{sourceMap.File}:{actualStartLine + 1}:{actualStartColumn + 1} - {actualEndLine + 1}:{actualEndColumn + 1}"));
        }

        return 0;
    }

    public sealed class Settings : CommandSettings
    {
        [Description("The file to resolve symbols for.")]
        [CommandArgument(0, "<file>")]
        public required string FileName { get; init; }
        
        [Description("The source position or offset to map. To map an offset, use the format '0x<offset>'. To map a source position, use the format '<line>' or '<line>:<column>'.")]
        [CommandArgument(1, "<position>")]
        public required string Position { get; init; }
        
        [Description("The directory containing pre-generated symbols.")]
        [CommandOption("-s|--symbols <symbolDir>")]
        public required string SymbolDir { get; init; }

        [Description("The directory containing source code.")]
        [CommandOption("--sources <sourceDir>")]
        public string? SourceDir { get; init; }

        [Description("Print the relevant source code snippet.")]
        [CommandOption("--showSnippet")]
        public bool ShowSnippet { get; init; }
    }
}
