namespace Yaat.LoggerMessageCodemod;

/// <summary>Every site converted or skipped, in file order, and the totals.</summary>
internal sealed class RunReport
{
    private readonly List<string> _lines = [];
    private int _converted;
    private int _skipped;
    private int _guardsDropped;
    private int _dynamicLevel;
    private int _files;

    public void Convert(string location, string detail, string guard, bool dynamicLevel)
    {
        _converted++;
        if (dynamicLevel)
        {
            _dynamicLevel++;
        }

        if (guard == "dropped")
        {
            _guardsDropped++;
        }

        _lines.Add($"CONVERT {location} {detail} [guard: {guard}]");
    }

    public void Skip(string location, string reason)
    {
        _skipped++;
        _lines.Add($"SKIP {location} {reason}");
    }

    public void FileChanged(string path) => _files++;

    public void Print(TextWriter writer, bool dryRun)
    {
        foreach (string line in _lines)
        {
            writer.WriteLine(line);
        }

        string mode = dryRun ? "dry run, nothing written" : "written";
        writer.WriteLine(
            $"TOTAL converted {_converted}, skipped {_skipped}, guards dropped {_guardsDropped}, "
                + $"dynamic level {_dynamicLevel}, files {_files} ({mode})"
        );
    }
}
