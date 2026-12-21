using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Oracle;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Simulation.Strips;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Simulation.Oracle;

/// <summary>
/// The oracle's per-second gate. An equal hash skips the tree diff for that second, so the one property that matters is
/// that equal state hashes equal and any difference the diff would see hashes differently.
/// </summary>
public class SnapshotStateHashTests
{
    private static readonly StripInk Ink = new([new StripInkStroke(2, 15, true, [new StripInkPoint(40, 30), new StripInkPoint(44, 20)], [0, 3])]);

    private static ulong Hash(string json) => SnapshotStateHash.Compute(JsonNode.Parse(json));

    [Fact]
    public void EqualNodes_HashEqual()
    {
        const string Json = """{"Scenario":{"ElapsedSeconds":12,"Nested":{"A":1.25,"B":[1,2,3],"C":"x","D":true,"E":null}}}""";

        Assert.Equal(Hash(Json), Hash(Json));
    }

    [Fact]
    public void PropertyInsertionOrder_DoesNotChangeTheHash() =>
        Assert.Equal(Hash("""{"A":1,"B":{"X":"x","Y":[1,{"P":1,"Q":2}]}}"""), Hash("""{"B":{"Y":[1,{"Q":2,"P":1}],"X":"x"},"A":1}"""));

    [Theory]
    [InlineData("""{"A":1}""", """{"A":2}""")]
    [InlineData("""{"A":1.5}""", """{"A":1.25}""")]
    [InlineData("""{"A":"x"}""", """{"A":"y"}""")]
    [InlineData("""{"A":true}""", """{"A":false}""")]
    [InlineData("""{"A":null}""", """{}""")]
    [InlineData("""{"A":null}""", """{"A":0}""")]
    [InlineData("""{"A":{"B":1}}""", """{"A":{"B":"1"}}""")]
    public void OneChangedLeaf_ChangesTheHash(string left, string right) => Assert.NotEqual(Hash(left), Hash(right));

    [Fact]
    public void ReorderedArrayElement_ChangesTheHash() => Assert.NotEqual(Hash("""{"A":[1,2,3]}"""), Hash("""{"A":[2,1,3]}"""));

    /// <summary>
    /// Pins the canonical text and its hash to literals computed outside this code (FNV-1a 64 over the UTF-8 text), so
    /// a per-process hash, a culture-sensitive key order or a change of number format fails here. "Zulu" before "alpha"
    /// is the ordinal order; a culture-aware sort would put it last.
    /// </summary>
    [Fact]
    public void FixedTree_HashesToAPinnedLiteralOverItsCanonicalText()
    {
        var tree = new JsonObject
        {
            ["alpha"] = new JsonArray(3, -42, 1.5, "x"),
            ["Zulu"] = new JsonObject { ["b"] = true, ["a"] = null },
            ["Mid"] = "text",
        };

        Assert.Equal(
            """{"Mid":"text","Zulu":{"a":null,"b":true},"alpha":[3,-42,1.5,"x"]}""",
            Encoding.UTF8.GetString(SnapshotStateHash.CanonicalUtf8(tree))
        );
        Assert.Equal(6401434053270028732UL, SnapshotStateHash.Compute(tree));
    }

    [Fact]
    public void RealSnapshot_HashesStablyAcrossCallsAndSerializations()
    {
        TestVnasData.EnsureInitialized();
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        engine.LoadScenario(AiTestFixture.ParkedAtOak, 1, MagneticDeclination.EvaluationDateUtc);
        StateSnapshotDto snapshot = engine.CaptureSnapshot();

        JsonNode? first = SnapshotTreeDiff.ToComparableNode(snapshot, "first");
        JsonNode? second = SnapshotTreeDiff.ToComparableNode(snapshot, "second");
        ulong hash = SnapshotStateHash.Compute(first);

        Assert.Equal(hash, SnapshotStateHash.Compute(first));
        Assert.Equal(hash, SnapshotStateHash.Compute(second));
        Assert.NotEqual(Hash("{}"), hash);
    }

    /// <summary>
    /// A strip's ink reaches the hash as its decoded strokes, never as the codec's DEFLATE bytes: the same strokes
    /// compressed another way (another zlib build, another level) hash equal, and the decoded form is integers and a
    /// flag in a fixed order. Different strokes still hash differently.
    /// </summary>
    [Fact]
    public void InkedStrip_HashesItsDecodedStrokes_NotItsCompressedBytes()
    {
        StateSnapshotDto baseline = CapturedAtOak();
        byte[] optimal = StripInkCodec.Encode(Ink);
        byte[] stored = Recompress(optimal, CompressionLevel.NoCompression);
        Assert.NotEqual(optimal, stored);
        Assert.Equal(Ink, StripInkCodec.Decode(stored).Ink);

        JsonNode? optimalNode = SnapshotTreeDiff.ToComparableNode(WithInk(baseline, optimal), "optimal");
        ulong storedHash = SnapshotStateHash.Compute(SnapshotTreeDiff.ToComparableNode(WithInk(baseline, stored), "stored"));
        StripInk other = Ink.Append(new StripInkStroke(1, 20, false, [new StripInkPoint(8, 16)], []));
        ulong otherHash = SnapshotStateHash.Compute(SnapshotTreeDiff.ToComparableNode(WithInk(baseline, StripInkCodec.Encode(other)), "other"));

        Assert.Equal(SnapshotStateHash.Compute(optimalNode), storedHash);
        Assert.NotEqual(storedHash, otherHash);
        Assert.Contains(
            """"Annotations":[{"BaseWidthTenths":15,"ColourIndex":2,"Points":[[40,30],[44,20]],"VaryingWidth":true,"WidthDeltas":[0,3]}]"""",
            Encoding.UTF8.GetString(SnapshotStateHash.CanonicalUtf8(optimalNode)),
            StringComparison.Ordinal
        );
    }

    /// <summary>
    /// Annotations that do not decode reach the hash as their base64 text, unchanged: two different unreadable payloads
    /// still hash differently rather than collapsing to one placeholder.
    /// </summary>
    [Fact]
    public void UndecodableInk_HashesAsItsBase64Bytes()
    {
        StateSnapshotDto baseline = CapturedAtOak();
        JsonNode? first = SnapshotTreeDiff.ToComparableNode(WithInk(baseline, [0x01, 0x02]), "first");
        JsonNode? second = SnapshotTreeDiff.ToComparableNode(WithInk(baseline, [0x01, 0x03]), "second");

        Assert.NotEqual(SnapshotStateHash.Compute(first), SnapshotStateHash.Compute(second));
        Assert.Contains("\"Annotations\":\"AQI=\"", Encoding.UTF8.GetString(SnapshotStateHash.CanonicalUtf8(first)), StringComparison.Ordinal);
    }

    private static StateSnapshotDto CapturedAtOak()
    {
        TestVnasData.EnsureInitialized();
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        engine.LoadScenario(AiTestFixture.ParkedAtOak, 1, MagneticDeclination.EvaluationDateUtc);
        return engine.CaptureSnapshot();
    }

    private static StateSnapshotDto WithInk(StateSnapshotDto snapshot, byte[] annotations) =>
        new()
        {
            ElapsedSeconds = snapshot.ElapsedSeconds,
            Rng = snapshot.Rng,
            Aircraft = snapshot.Aircraft,
            Scenario = snapshot.Scenario,
            Server = new ServerSnapshotDto
            {
                Strips = new FlightStripSnapshotDto
                {
                    Items =
                    [
                        new StripItemSnapshotDto
                        {
                            Id = "STRIP_AAL100",
                            AircraftId = "AAL100",
                            Type = 0,
                            IsOffset = false,
                            FieldValues = ["AAL100"],
                            FacilityId = "OAK",
                            BayId = "bay1",
                            Rack = 0,
                            Index = 0,
                            Annotations = annotations,
                        },
                    ],
                    BayRacks = [],
                    DeparturePrinterQueue = [],
                    ArrivalPrinterQueue = [],
                    NextBlankId = 0,
                },
            },
        };

    /// <summary>The same raw payload as <paramref name="deflated"/>, DEFLATEd again at <paramref name="level"/>.</summary>
    private static byte[] Recompress(byte[] deflated, CompressionLevel level)
    {
        using var raw = new MemoryStream();
        using (var inflate = new DeflateStream(new MemoryStream(deflated), CompressionMode.Decompress))
        {
            inflate.CopyTo(raw);
        }

        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, level, leaveOpen: true))
        {
            deflate.Write(raw.GetBuffer(), 0, (int)raw.Length);
        }

        return output.ToArray();
    }
}
