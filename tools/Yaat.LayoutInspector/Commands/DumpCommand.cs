using System.Text.Json;

namespace Yaat.LayoutInspector.Commands;

/// <summary>
/// Implements the --dump mode: serializes the entire airport layout (nodes,
/// taxiways, runways, exits) as indented JSON to stdout. Used for grepping
/// layout state from the command line.
/// </summary>
public sealed class DumpCommand : ICommand
{
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    public int Execute(LayoutAnalyzer analyzer, CliOptions options)
    {
        FullDumpResult dump = analyzer.GetFullDump();
        string json = JsonSerializer.Serialize(dump, IndentedJson);
        Console.Write(json);
        return 0;
    }
}
