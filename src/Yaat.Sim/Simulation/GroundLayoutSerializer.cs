using System.Text;
using System.Text.Json;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;

namespace Yaat.Sim.Simulation;

/// <summary>
/// The one place an <see cref="AirportGroundLayout"/> is turned into bytes and back. The recording archive and the
/// precompute store both store a layout this way, so the two formats cannot drift apart. A layout parsed from a local
/// layout override (<see cref="LocalLayoutOverrides"/>) is written with a leading <c>"isLocalOverride": true</c> member, and
/// the layout read back from it is marked again; any other layout's bytes carry no such member.
/// </summary>
public static class GroundLayoutSerializer
{
    private const string LocalOverrideMember = "isLocalOverride";

    // What a marked layout's JSON opens with: the mark as its first member.
    private static readonly byte[] MarkedPrefix = Encoding.UTF8.GetBytes($"{{\"{LocalOverrideMember}\":true,");

    /// <summary>
    /// The serializer options every stored layout is written and read with: the recording options plus fields, since a
    /// layout's coordinates are value tuples, whose items are fields.
    /// </summary>
    public static JsonSerializerOptions Options { get; } = new(RecordingJsonOptions.Default) { IncludeFields = true };

    public static byte[] Serialize(AirportGroundLayout layout)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(layout, Options);
        if (!LocalLayoutOverrides.IsLocalOverride(layout))
        {
            return json;
        }

        // The layout is always a non-empty object (its airport id is required), so the mark goes in after its opening brace.
        return [.. MarkedPrefix, .. json.AsSpan(1)];
    }

    public static AirportGroundLayout Deserialize(Stream json, string airportId)
    {
        using var buffer = new MemoryStream();
        json.CopyTo(buffer);
        ReadOnlySpan<byte> bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        AirportGroundLayout layout =
            JsonSerializer.Deserialize<AirportGroundLayout>(bytes, Options)
            ?? throw new InvalidDataException($"Failed to deserialize the ground layout for {airportId}.");
        Repair(layout);
        if (HasLocalOverrideMark(bytes))
        {
            LocalLayoutOverrides.Mark(layout);
        }

        return layout;
    }

    // True when the layout object's first member is "isLocalOverride": true, where Serialize writes the mark.
    private static bool HasLocalOverrideMark(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json);
        bool firstIsMark =
            reader.Read()
            && (reader.TokenType == JsonTokenType.StartObject)
            && reader.Read()
            && (reader.TokenType == JsonTokenType.PropertyName)
            && reader.ValueTextEquals(LocalOverrideMember);
        return firstIsMark && reader.Read() && (reader.TokenType == JsonTokenType.True);
    }

    /// <summary>
    /// Restores what serialization leaves out: the node adjacency lists, over edges re-linked to the layout's own nodes.
    /// </summary>
    public static void Repair(AirportGroundLayout layout)
    {
        RelinkEdgeNodes(layout);
        layout.RebuildAdjacencyLists();
    }

    /// <summary>
    /// The serializer writes each edge's end nodes in full, so a read edge holds copies of them; points every edge at the
    /// layout's own node objects, whose adjacency lists the pathfinder and the arc taxiway-name resolution walk.
    /// </summary>
    private static void RelinkEdgeNodes(AirportGroundLayout layout)
    {
        foreach (IGroundEdge edge in layout.AllEdges)
        {
            for (int i = 0; i < edge.Nodes.Length; i++)
            {
                edge.Nodes[i] = layout.Nodes.TryGetValue(edge.Nodes[i].Id, out GroundNode? node)
                    ? node
                    : throw new InvalidDataException($"Layout {layout.AirportId} has an edge to node {edge.Nodes[i].Id}, which it lacks.");
            }
        }
    }
}
