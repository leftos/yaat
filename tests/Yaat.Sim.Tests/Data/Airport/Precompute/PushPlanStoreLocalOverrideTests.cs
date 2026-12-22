using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Data.Airport.Precompute;

/// <summary>
/// A layout parsed from a local layout override (<see cref="LocalLayoutOverrides"/>) never reads the shipped push-target
/// seed, which is keyed by airport id and was planned on the vNAS map: its stands are planned live on the override's own
/// map. The override mark survives the layout's serialization, so a layout read back from a recording or checkpoint keeps it.
/// </summary>
public class PushPlanStoreLocalOverrideTests
{
    private const string Stand = "S7";
    private const string MarkMember = "isLocalOverride";

    private static readonly AirplaneDesignGroup B738Group = AirplaneDesignGroups.GroupForType("B738");

    public PushPlanStoreLocalOverrideTests()
    {
        TestVnasData.EnsureInitialized();
    }

    /// <summary>
    /// OAK stand S7 turned 90 degrees in an edited copy of the real map: unmarked, the edited layout still reads the shipped
    /// seed planned on the vNAS map (the same plan as the unedited layout); marked as an override, it is planned live on the
    /// edited map, which pushes differently.
    /// </summary>
    [Fact]
    public void PlanFromShippedData_ForALocalOverride_PlansTheStandLive_NotFromTheShippedSeed()
    {
        string vnasMap = OakMap();
        AirportSidecarCatalog sidecars = NavigationDatabase.Instance.AirportSidecars;
        AirportGroundLayout vnas = Parse(vnasMap);
        AirportGroundLayout edited = Parse(WithStandTurned(vnasMap, Stand, 90));

        PushTargetEntry? seeded = PushPlanStore.PlanFromShippedData(vnas, Stand, B738Group, sidecars);
        PushTargetEntry? editedFromSeed = PushPlanStore.PlanFromShippedData(edited, Stand, B738Group, sidecars);
        LocalLayoutOverrides.Mark(edited);
        PushTargetEntry? live = PushPlanStore.PlanFromShippedData(edited, Stand, B738Group, sidecars);

        Assert.NotNull(seeded);
        Assert.Equal(Json(seeded), Json(editedFromSeed));
        Assert.NotNull(live);
        Assert.NotEqual(Json(seeded), Json(live));
    }

    [Fact]
    public void LocalOverrideMark_RoundTripsThroughTheLayoutSerializer()
    {
        AirportGroundLayout marked = Parse(OakMap());
        LocalLayoutOverrides.Mark(marked);
        AirportGroundLayout plain = Parse(OakMap());

        byte[] markedBytes = GroundLayoutSerializer.Serialize(marked);
        byte[] plainBytes = GroundLayoutSerializer.Serialize(plain);
        AirportGroundLayout readMarked = GroundLayoutSerializer.Deserialize(new MemoryStream(markedBytes), "OAK");
        AirportGroundLayout readPlain = GroundLayoutSerializer.Deserialize(new MemoryStream(plainBytes), "OAK");

        Assert.True(LocalLayoutOverrides.IsLocalOverride(readMarked));
        Assert.False(LocalLayoutOverrides.IsLocalOverride(readPlain));
        Assert.Equal(marked.Nodes.Keys.Order(), readMarked.Nodes.Keys.Order());
        Assert.Contains(MarkMember, Encoding.UTF8.GetString(markedBytes), StringComparison.Ordinal);
        Assert.DoesNotContain(MarkMember, Encoding.UTF8.GetString(plainBytes), StringComparison.Ordinal);
    }

    private static string OakMap() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "oak.geojson"));

    private static AirportGroundLayout Parse(string geoJson) =>
        GeoJsonParser.Parse("oak", geoJson, "OAK", new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None));

    // The map with the named parking stand's heading turned by degrees.
    private static string WithStandTurned(string geoJson, string stand, double degrees)
    {
        JsonNode map = JsonNode.Parse(geoJson)!;
        JsonObject properties = map["features"]!
            .AsArray()
            .Select(feature => feature!["properties"]!.AsObject())
            .Single(p => ((string?)p["type"] == "parking") && ((string?)p["name"] == stand));
        properties["heading"] = (properties["heading"]!.GetValue<double>() + degrees) % 360;
        return map.ToJsonString();
    }

    private static string Json(PushTargetEntry? entry) => JsonSerializer.Serialize(entry, GroundLayoutSerializer.Options);
}
