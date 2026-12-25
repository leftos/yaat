using System.Text.Json;

namespace Yaat.LayoutInspector;

public sealed class JsonFormatter(TextWriter writer) : IFormatter
{
    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public void WriteOverview(OverviewResult result) => writer.WriteLine(JsonSerializer.Serialize(result, Opts));

    public void WriteTaxiway(TaxiwayResult result) => writer.WriteLine(JsonSerializer.Serialize(result, Opts));

    public void WriteRunway(RunwayResult result) => writer.WriteLine(JsonSerializer.Serialize(result, Opts));

    public void WriteNode(NodeInfo node) => writer.WriteLine(JsonSerializer.Serialize(node, Opts));

    public void WriteNodeAngles(NodeAnglesResult result) => writer.WriteLine(JsonSerializer.Serialize(result, Opts));

    public void WriteExits(ExitsResult result) => writer.WriteLine(JsonSerializer.Serialize(result, Opts));

    public void WriteBfsPath(BfsPathResult result) => writer.WriteLine(JsonSerializer.Serialize(result, Opts));

    public void WriteNodeList(string title, List<NodeInfo> nodes) => writer.WriteLine(JsonSerializer.Serialize(new { title, nodes }, Opts));

    public void WriteIntersection(IntersectionResult result) => writer.WriteLine(JsonSerializer.Serialize(result, Opts));

    public void WriteNodeDistance(NodeDistanceResult result) => writer.WriteLine(JsonSerializer.Serialize(result, Opts));

    public void WritePathDistance(PathDistanceResult result) => writer.WriteLine(JsonSerializer.Serialize(result, Opts));

    public void WriteValidation(ValidationResult result) => writer.WriteLine(JsonSerializer.Serialize(result, Opts));

    public void WritePathfinder(PathfinderResult result) => writer.WriteLine(JsonSerializer.Serialize(result, Opts));
}
