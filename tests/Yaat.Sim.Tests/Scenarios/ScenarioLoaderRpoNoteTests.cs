using Xunit;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests.Scenarios;

/// <summary>
/// The scenario sidecar's per-aircraft RPO note (the yaatRpoNote extension key) seeds the aircraft's live Note at load,
/// for immediate and delayed spawns alike, capped at <see cref="AircraftState.MaxNoteLength"/> (YAAT-4009).
/// </summary>
[Collection("NavDbMutator")]
public class ScenarioLoaderRpoNoteTests
{
    private static readonly string SeventyCharNote = new('n', 70);

    public ScenarioLoaderRpoNoteTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static string Entry(string callsign, string stand, int spawnDelay, string? note)
    {
        string noteProperty = (note is null) ? "" : $$""", "yaatRpoNote": "{{note}}" """;
        return $$"""
            {
              "id": "{{callsign}}",
              "aircraftId": "{{callsign}}",
              "aircraftType": "C172",
              "spawnDelay": {{spawnDelay}},
              "startingConditions": { "type": "Parking", "parking": "{{stand}}" }{{noteProperty}}
            }
            """;
    }

    private static ScenarioLoadResult Load(params string[] entries)
    {
        string json = $$"""{ "id": "test", "name": "Test", "primaryAirportId": "OAK", "aircraft": [ {{string.Join(", ", entries)}} ] }""";
        return ScenarioLoader.Load(json, new TestAirportGroundData(), new Random(0), MagneticDeclination.EvaluationDateUtc);
    }

    [Fact]
    public void ImmediateAircraft_NoteSeededFromPresetRpoNote()
    {
        ScenarioLoadResult result = Load(Entry("N111", "GA7", 0, "IFR Jet NW DEP"));

        Assert.Equal("IFR Jet NW DEP", Assert.Single(result.ImmediateAircraft).State.Note);
    }

    [Fact]
    public void DelayedAircraft_NoteSeededFromPresetRpoNote()
    {
        ScenarioLoadResult result = Load(Entry("N222", "GA8", 90, "POP UP TO FCH"));

        Assert.Equal("POP UP TO FCH", Assert.Single(result.DelayedAircraft).State.Note);
    }

    [Fact]
    public void LongPresetRpoNote_CutTo64()
    {
        ScenarioLoadResult result = Load(Entry("N111", "GA7", 0, SeventyCharNote));

        Assert.Equal(SeventyCharNote[..64], Assert.Single(result.ImmediateAircraft).State.Note);
    }

    [Fact]
    public void TwoLinePresetRpoNote_SeedsAsOneLine()
    {
        ScenarioLoadResult result = Load(Entry("N111", "GA7", 0, "Line one  \\r\\n\\n  line two"));

        Assert.Equal("Line one line two", Assert.Single(result.ImmediateAircraft).State.Note);
    }

    [Fact]
    public void DeferredAircraft_NoteSeededFromPresetRpoNote()
    {
        // A stand OAK does not have defers the spawn (the loader's deferred path).
        ScenarioLoadResult result = Load(Entry("N333", "NOSUCHSTAND", 0, "Jet ALTTA#"));

        Assert.Equal("Jet ALTTA#", Assert.Single(result.DeferredAircraft).State.Note);
    }

    [Fact]
    public void AircraftWithoutPresetRpoNote_HasEmptyNote()
    {
        ScenarioLoadResult result = Load(Entry("N111", "GA7", 0, null));

        Assert.Equal("", Assert.Single(result.ImmediateAircraft).State.Note);
    }
}
