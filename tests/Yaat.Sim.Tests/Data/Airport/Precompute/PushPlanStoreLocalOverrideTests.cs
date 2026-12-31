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

    /// <summary>The shipped ARTCC sidecars the seed's sidecar hash is taken over, as the shipped seed's.</summary>
    private static readonly string ArtccsDir = Path.Combine(AppContext.BaseDirectory, "Data", "ARTCCs");

    private static readonly AirplaneDesignGroup B738Group = AirplaneDesignGroups.GroupForType("B738");

    public PushPlanStoreLocalOverrideTests()
    {
        TestVnasData.EnsureInitialized();
    }

    /// <summary>
    /// OAK stand S7 turned 90 degrees in an edited copy of the real map: unmarked, the edited layout still reads the seed
    /// planned on the vNAS map (the same plan as the unedited layout); marked as an override, it is planned live on the
    /// edited map, which pushes differently. The seed is planned here and keyed current for the running sources, so the
    /// test does not depend on whether the shipped cache is current.
    /// </summary>
    [Fact]
    public void PlanFromShippedData_ForALocalOverride_PlansTheStandLive_NotFromTheShippedSeed()
    {
        string vnasMap = OakMap();
        AirportSidecarCatalog sidecars = NavigationDatabase.Instance.AirportSidecars;
        AirportGroundLayout vnas = Parse(vnasMap);
        AirportGroundLayout edited = Parse(WithStandTurned(vnasMap, Stand, 90));

        string root = Path.Combine(Path.GetTempPath(), "push-plan-store-override-" + Guid.NewGuid());
        try
        {
            PushTargetSeed seed = CurrentSeed(root, vnas, sidecars);
            PushTargetEntry? seeded = PushPlanStore.PlanFromShippedData(vnas, Stand, B738Group, sidecars, seed);
            PushTargetEntry? editedFromSeed = PushPlanStore.PlanFromShippedData(edited, Stand, B738Group, sidecars, seed);
            LocalLayoutOverrides.Mark(edited);
            PushTargetEntry? live = PushPlanStore.PlanFromShippedData(edited, Stand, B738Group, sidecars, seed);

            Assert.NotNull(seeded);
            Assert.Equal(Json(seed.Find("OAK", Stand, B738Group)), Json(seeded));
            Assert.Equal(Json(seeded), Json(editedFromSeed));
            Assert.NotNull(live);
            Assert.NotEqual(Json(seeded), Json(live));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    /// <summary>
    /// A seed under <paramref name="root"/> holding S7's B738-group plan made on <paramref name="vnas"/>, keyed the way a
    /// client over the shipped sidecars keys a current seed (<see cref="PrecomputeKey.CurrentOffline"/>).
    /// </summary>
    private static PushTargetSeed CurrentSeed(string root, AirportGroundLayout vnas, AirportSidecarCatalog sidecars)
    {
        PushTargetEntry planned =
            PushTargetPlanner.ComputeStand(vnas, DesignGroupEnvelopes.LoadShipped(), sidecars, Stand, B738Group)
            ?? throw new InvalidOperationException($"OAK stand {Stand} has no plan for design group {B738Group}");
        var store = new PrecomputeStore(root);
        store.Write(new PrecomputeEntry("OAK", PrecomputeKey.CurrentOffline(AirportSidecarHash.For(ArtccsDir, "OAK")), vnas, [planned]));
        return new PushTargetSeed(store, ArtccsDir);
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
        GeoJsonParser.Parse(
            "oak",
            geoJson,
            "OAK",
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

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
