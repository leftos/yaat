using System.Text.Json;
using Xunit;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Simulation.Strips;

namespace Yaat.Sim.Tests.Simulation.Snapshots;

/// <summary>
/// <see cref="FlightStripSnapshotMapper"/> round-trips the whole strip state — the strips, the bay/rack layout
/// they sit in, both printer queues and the blank-id counter — and restores by replacing, never merging.
/// </summary>
public class FlightStripSnapshotMapperTests
{
    private static FlightStripState Seeded()
    {
        var strips = new FlightStripState();
        lock (strips.Gate)
        {
            strips.Items["s1"] = new StripItemRecord("s1", "AAL100", 0, false, ["a", "b", "c", "d", "e", "f", "g", "h", "i"], "fac", "bay1", 0, 0);
            strips.Bays["bay1"] = new Dictionary<string, List<string>[]>
            {
                ["0"] =
                [
                    ["s1"],
                ],
            };
            strips.DeparturePrinterQueue.Add("s1");
            strips.NextBlankId = 5;
        }
        return strips;
    }

    [Fact]
    public void RoundTrip_PreservesItemsBaysAndPrinterQueue()
    {
        FlightStripSnapshotDto dto = FlightStripSnapshotMapper.Capture(Seeded());

        Assert.Single(dto.Items);
        Assert.Single(dto.BayRacks);
        Assert.Equal(5, dto.NextBlankId);

        var restored = new FlightStripState();
        FlightStripSnapshotMapper.Restore(restored, dto);

        lock (restored.Gate)
        {
            Assert.True(restored.Items.ContainsKey("s1"));
            StripItemRecord item = restored.Items["s1"];
            Assert.Equal("AAL100", item.AircraftId);
            Assert.Equal("bay1", item.BayId);
            Assert.Equal(["a", "b", "c", "d", "e", "f", "g", "h", "i"], item.FieldValues);
            Assert.Equal(5, restored.NextBlankId);
            Assert.Equal(["s1"], restored.DeparturePrinterQueue);
            Assert.Empty(restored.ArrivalPrinterQueue);
            Assert.Equal(["s1"], restored.Bays["bay1"]["0"][0]);
        }
    }

    /// <summary>
    /// The strip's ink rides the snapshot as the vNAS Annotations bytes and restores to equal strokes; a capture of the
    /// restored state carries ink that decodes to the same strokes.
    /// </summary>
    [Fact]
    public void RoundTrip_CarriesTheInk()
    {
        FlightStripState strips = Seeded();
        var stroke = new StripInk([new StripInkStroke(3, 18, true, [new StripInkPoint(40, 30), new StripInkPoint(48, 26)], [0, 4])]);
        Assert.True(StripMutations.AppendInk(strips, "s1", stroke).Success);

        string json = JsonSerializer.Serialize(FlightStripSnapshotMapper.Capture(strips));
        Assert.NotNull(Assert.Single(JsonSerializer.Deserialize<FlightStripSnapshotDto>(json)!.Items).Annotations);

        var restored = new FlightStripState();
        FlightStripSnapshotMapper.Restore(restored, JsonSerializer.Deserialize<FlightStripSnapshotDto>(json)!);

        Assert.Equal(stroke, restored.Items["s1"].Ink);

        // The bytes are re-DEFLATEd on capture, which need not be byte-identical across zlib builds: compare the ink they
        // decode to.
        FlightStripSnapshotDto recaptured = FlightStripSnapshotMapper.Capture(restored);
        Assert.Equal(stroke, StripInkCodec.Decode(Assert.Single(recaptured.Items).Annotations).Ink);
    }

    /// <summary>
    /// An ink-free strip writes no Annotations member, so a snapshot without ink is byte-identical to one written before
    /// the field existed, and such a snapshot restores with no ink.
    /// </summary>
    [Fact]
    public void InkFreeSnapshot_WritesNoAnnotationsMember_AndRestoresWithoutInk()
    {
        string json = JsonSerializer.Serialize(FlightStripSnapshotMapper.Capture(Seeded()));

        Assert.DoesNotContain("Annotations", json, StringComparison.Ordinal);

        var restored = new FlightStripState();
        FlightStripSnapshotMapper.Restore(restored, JsonSerializer.Deserialize<FlightStripSnapshotDto>(json)!);
        Assert.Null(restored.Items["s1"].Ink);
    }

    [Fact]
    public void Restore_ReplacesWhateverTheTargetHeld()
    {
        FlightStripSnapshotDto empty = FlightStripSnapshotMapper.Capture(new FlightStripState());

        FlightStripState populated = Seeded();
        FlightStripSnapshotMapper.Restore(populated, empty);

        lock (populated.Gate)
        {
            Assert.Empty(populated.Items);
            Assert.Empty(populated.Bays);
            Assert.Empty(populated.DeparturePrinterQueue);
            Assert.Equal(1, populated.NextBlankId);
        }
    }

    [Fact]
    public void RoundTrip_KeepsTheAutoSortFlag()
    {
        FlightStripState strips = Seeded();
        StripMutations.SetRackAutoSort(strips, "bay1", 0, true);

        FlightStripSnapshotDto dto = FlightStripSnapshotMapper.Capture(strips);

        Assert.True(Assert.Single(dto.BayRacks).AutoSort);

        var restored = new FlightStripState();
        FlightStripSnapshotMapper.Restore(restored, dto);

        Assert.Equal([("bay1", 0)], restored.AutoSortedRacks);
    }

    [Fact]
    public void Restore_ClearsAFlagTheSnapshotDoesNotCarry()
    {
        FlightStripSnapshotDto unsorted = FlightStripSnapshotMapper.Capture(Seeded());

        FlightStripState target = Seeded();
        StripMutations.SetRackAutoSort(target, "bay1", 0, true);
        FlightStripSnapshotMapper.Restore(target, unsorted);

        Assert.Empty(target.AutoSortedRacks);
    }
}
