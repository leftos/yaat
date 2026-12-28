using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Tests.Data.Airport.Precompute;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// <see cref="PushbackDiscretion.AppliesTo(AircraftState, AirportGroundLayout?, AirportSidecarCatalog)"/> and the shipped
/// <c>pushbackAtDiscretionStands</c> lists, on the real KOAK and KSFO layouts.
/// </summary>
public class PushbackDiscretionTests
{
    private static readonly string[] OakUnmarked = ["14", "15", "17"];

    private static readonly string[] SfoUnmarked =
    [
        "C10",
        "C11",
        "D6",
        "D7",
        "D8",
        "D9",
        "D10",
        "D11",
        "E12",
        "E13K",
        "E13T",
        "F10",
        "F11",
        "F12",
        "F13",
        "F14",
        "F15",
        "F16",
        "F17",
        "F18",
        "F19",
        "F20",
    ];

    public PushbackDiscretionTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData("KOAK", "29", true)]
    [InlineData("KOAK", "14", false)]
    [InlineData("KOAK", "FDX1", false)]
    [InlineData("KSFO", "41-11", true)]
    [InlineData("KSFO", "D11", false)]
    [InlineData("KSFO", "D5", false)]
    public void ParkedOnAStand_AnswersByItsMark(string airport, string stand, bool expected)
    {
        AirportGroundLayout layout = Layout(airport);
        Assert.NotNull(layout.FindParkingByName(stand));

        Assert.Equal(expected, PushbackDiscretion.AppliesTo(Parked(stand, new AtParkingPhase()), layout, Sidecars));
    }

    [Fact]
    public void WithoutACatalog_ReadsTheCurrentDatabasesSidecars() =>
        Assert.True(PushbackDiscretion.AppliesTo(Parked("29", new AtParkingPhase()), Layout("KOAK")));

    [Fact]
    public void PushedOffAMarkedStand_IsFalse() =>
        Assert.False(PushbackDiscretion.AppliesTo(Parked("29", new HoldingAfterPushbackPhase()), Layout("KOAK"), Sidecars));

    [Fact]
    public void NoLayout_IsFalse() => Assert.False(PushbackDiscretion.AppliesTo(Parked("29", new AtParkingPhase()), null, Sidecars));

    [Fact]
    public void NoParkingSpot_IsFalse() => Assert.False(PushbackDiscretion.AppliesTo(Parked("", new AtParkingPhase()), Layout("KOAK"), Sidecars));

    /// <summary>A name the prefix pattern covers but the layout does not draw is no stand.</summary>
    [Fact]
    public void StandTheLayoutLacks_IsFalse() =>
        Assert.False(PushbackDiscretion.AppliesTo(Parked("41-999", new AtParkingPhase()), Layout("KSFO"), Sidecars));

    [Theory]
    [InlineData("oak.json", "KOAK")]
    [InlineData("sfo.json", "KSFO")]
    public void ShippedList_EveryPatternCoversAStandOfTheLayout(string file, string airport)
    {
        AirportGroundLayout layout = Layout(airport);
        List<string> stands =
        [
            .. layout.Nodes.Values.Where(n => (n.Type == GroundNodeType.Parking) && (n.Name is { Length: > 0 })).Select(n => n.Name!),
        ];
        string path = Path.Combine(AppContext.BaseDirectory, "Data", "ARTCCs", "ZOA", "Airports", file);
        IReadOnlyList<string> patterns = Assert.Single(AirportSidecarLoader.LoadFiles([path]).Airports).PushbackAtDiscretionStands;

        Assert.NotEmpty(patterns);
        foreach (string pattern in patterns)
        {
            var only = new AirportSidecarCatalog([new AirportSidecar(airport) { PushbackAtDiscretionStands = [pattern] }]);
            Assert.True(stands.Any(s => only.IsPushbackAtDiscretion(airport, s)), $"{pattern} covers no stand of {airport}");
        }
    }

    [Theory]
    [InlineData("KOAK")]
    [InlineData("KSFO")]
    public void ShippedList_MarksNoStandThatPushesOntoATaxiway(string airport)
    {
        AirportGroundLayout layout = Layout(airport);

        foreach (string stand in airport == "KOAK" ? OakUnmarked : SfoUnmarked)
        {
            Assert.NotNull(layout.FindParkingByName(stand));
            Assert.False(Sidecars.IsPushbackAtDiscretion(airport, stand), $"{airport} {stand} is marked");
        }
    }

    private static AirportSidecarCatalog Sidecars => PushTargetPlannerTests.Sidecars.Value;

    private static AirportGroundLayout Layout(string airport) => airport == "KOAK" ? PushTargetPlannerTests.Oak() : PushTargetPlannerTests.Sfo();

    private static AircraftState Parked(string parkingSpot, Phase phase)
    {
        var aircraft = new AircraftState
        {
            Callsign = "N123AB",
            AircraftType = "C172",
            Position = new LatLon(37.72, -122.22),
            IsOnGround = true,
            Phases = new PhaseList(),
        };
        aircraft.Phases.Add(phase);
        aircraft.Ground.ParkingSpot = parkingSpot;
        return aircraft;
    }
}
