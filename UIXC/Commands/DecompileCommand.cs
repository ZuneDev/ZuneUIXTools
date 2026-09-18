using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Iris.Asm;
using Microsoft.Iris.Data;
using Microsoft.Iris.Debug;
using Microsoft.Iris.Debug.SourceMap.Serialization;
using Microsoft.Iris.DecompXml;
using Microsoft.Iris.Markup;
using Spectre.Console;
using Spectre.Console.Cli;

namespace UIXC.Commands;

public class DecompileCommand : CompilerCommandBase<DecompileCommand.Settings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings)
    {
        if (settings.Inputs is null || settings.Inputs.Length <= 0)
        {
            AnsiConsole.MarkupLine("[red]Missing arguments: must specify a UIB file to decompile.[/]");
            return -1;
        }

        if (settings.Verbose)
        {
            // Configure error and warning messages
            TraceSettings.Current.SetCategoryLevel(TraceCategory.Markup, byte.MaxValue);
            TraceSettings.Current.SetCategoryLevel(TraceCategory.MarkupCompiler, byte.MaxValue);
            TraceSettings.Current.SetCategoryLevel(TraceCategory.MarkupDebug, byte.MaxValue);
            TraceSettings.Current.OnWriteLine += (line) =>
            {
                AnsiConsole.MarkupLineInterpolated($"[grey]{line}[/]");
            };
        }
        
        foreach (var redirectOption in settings.ImportRedirects)
        {
            var parts = redirectOption.Split('>');
            ResourceManager.Instance.AddUriRedirect(parts[0], parts[1]);
        }

        MarkupSystem.Startup(true);
        Assembler.RegisterLoader();
        
        var loadAssembliesResult = LoadAssemblies(settings);
        if (loadAssembliesResult < 0)
            return loadAssembliesResult;
        
        var inputPaths = settings.Inputs
            .Select(p => p.Contains("://") ? p : $"file://{p}")
            .ToList();

        List<string> enumeratedInputs = new(inputPaths.Count);
        foreach (var inputPath in inputPaths)
        {
            var enumeratedResources = ResourceManager.Instance.EnumerateResources(inputPath, false);
            if (enumeratedResources is not null)
            {
                var compilableResourceUris = enumeratedResources
                    .Select(r => r.Uri)
                    .Where(r =>
                    {
                        var ext = Path.GetExtension(r).ToUpperInvariant();
                        return ext.EndsWith(".UIX") || ext.EndsWith(".UIB");
                    });
                
                enumeratedInputs.AddRange(compilableResourceUris);
                continue;
            }
            
            enumeratedInputs.Add(inputPath);
        }

        var repoSources = enumeratedInputs.ToList();
        if (settings.DataTable is not null)
            repoSources.Add(settings.DataTable);
        BeginErrorReporting(new IrisSourceRepository(repoSources));
        
        bool success = false;

        // Load the shared data table if one was specified
        LoadResult? dataTableLoadResult = null;
        if (settings.DataTable is not null)
        {
            dataTableLoadResult = LoadIrisFile(settings.DataTable, settings);
            if (dataTableLoadResult.Status != LoadResultStatus.Success)
            {
                AnsiConsole.MarkupLineInterpolated($"[red]Failed to load shared data table from {dataTableLoadResult.ErrorContextUri}[/]");
                goto done;
            }
        }

        Func<LoadResult, Task<string>> decompilerMethod; 

        if (settings.Language == SourceLanguage.Asm)
        {
            decompilerMethod = loadResult =>
            {
                var disassembler = Disassembler.Load(loadResult);
                return Task.FromResult(disassembler.Write());
            };
        }
        else if (settings.Language == SourceLanguage.Xml)
        {
            var saveDebugSymbols = false;

            if (settings.SymbolDir is not null)
            {
                saveDebugSymbols = true;
                Directory.CreateDirectory(settings.SymbolDir);
            }

            decompilerMethod = async loadResult =>
            {
                var decompiler = Decompiler.Load(loadResult,
                    traceLevel: settings.Verbose ? TraceLevel.Verbose : TraceLevel.Error,
                    logCallback: AnsiConsole.WriteLine);
                
                var source = decompiler.DecompileToSource(saveDebugSymbols);

                if (saveDebugSymbols && decompiler.DebugSymbols is not null)
                {
                    var sourceName = Resource.GetResourceFileName(loadResult.Uri);
                    AnsiConsole.WriteLine($"Writing source map for {sourceName}...");
                    
                    // Figure out suitable base URL
                    var parentDirectory = inputPaths.FirstOrDefault(i => loadResult.Uri.StartsWith(i) && loadResult.Uri.Length > i.Length);
                    var baseUrl = parentDirectory ?? "";
                    
                    var mapPath = Path.Combine(settings.SymbolDir!, $"{sourceName}.map");
                    await using var mapStream = File.Create(mapPath);
                    await JsonSourceMapSerializer.SerializeAsync(mapStream, decompiler.DebugSymbols, baseUrl);
                }

                return source;
            };
        }
        else
        {
            AnsiConsole.MarkupLine($"[red]{settings.Language} is not currently a supported decompilation target.[/]");
            goto done;
        }

        foreach (var inputPath in enumeratedInputs)
        {
            try
            {
                var outputPath = GetOutputPath(settings, inputPath);

                if (!settings.Force && File.Exists(outputPath))
                {
                    AnsiConsole.MarkupLineInterpolated($"[yellow]Skipping '{inputPath}' because '{outputPath}' already exists.[/]");
                    continue;
                }
                
                var uibLoadResult = LoadIrisFile(inputPath, settings);
                if (uibLoadResult.Status is not LoadResultStatus.Success)
                    throw new Exception($"Failed to load UIB from {uibLoadResult.ErrorContextUri}");
                
                var decompiledSource = await decompilerMethod(uibLoadResult);

                await File.WriteAllTextAsync(outputPath, decompiledSource);

                AnsiConsole.MarkupLineInterpolated($"[green]Decompiled to '{outputPath}'[/]");
                success = true;
            }
            catch (Exception ex)
            {
                AnsiConsole.MarkupLineInterpolated($"[red]Decompilation failed for '{inputPath}'[/]");
                AnsiConsole.WriteException(ex);
                success = false;
            }
        }

    done:
        StopErrorReporting();
        Report?.Render(AnsiConsole.Console);
        AnsiConsole.WriteLine();
        AnsiConsole.WriteLine();

        if (!success)
        {
            AnsiConsole.MarkupLine("[red]Decompilation failed.[/]");
            return -1;
        }

        AnsiConsole.MarkupLine("[green]Decompilation finished.[/]");
        AnsiConsole.MarkupLineInterpolated($"[green]Output saved to '{settings.OutputDir}'.[/]");
            
        if (settings.SymbolDir is not null)
            AnsiConsole.MarkupLineInterpolated($"[green]Source maps saved to '{settings.SymbolDir}'.[/]");
        return 0;
    }

    private static string GetOutputPath(Settings settings, string inputFilePath)
    {
        var fileName = Path.GetFileNameWithoutExtension(Resource.GetResourceFileName(inputFilePath));//.Replace('!', '/');
        var newFileName = $"{fileName}{settings.Language.GetExtension()}";
        var outputFile = Path.Combine(settings.OutputDir, newFileName);

        var outputDir = Path.GetDirectoryName(outputFile)!;
        Directory.CreateDirectory(outputDir);

        return outputFile;
    }

    private LoadResult LoadIrisFile(string input, Settings settings)
    {
        if (!TryResolvePath(input, GetSearchPaths(settings), out var inputPath))
            inputPath = input;

        var uibLoadResult = MarkupSystem.Load(inputPath, MarkupSystem.RootIslandId);
        uibLoadResult.FullLoad();
        return uibLoadResult;
    }

    public sealed class Settings : CompilerSettings
    {
        [Description("The UIB files to decompile.")]
        [CommandArgument(0, "[inputs]")]
        public required string[] Inputs { get; init; }

        [Description("The language to decompile to.")]
        [CommandOption("-l|--lang <lang>")]
        public SourceLanguage Language { get; init; } = SourceLanguage.Asm;

        [Description("The directory to write file symbols to.")]
        [CommandOption("--symbols <symbolOutDir>")]
        public string? SymbolDir { get; init; }

        [Description("Whether to decompile the inputs even if a decompilation result already exists.")]
        [CommandOption("--force")]
        public bool Force { get; init; } = false;
    }
}
