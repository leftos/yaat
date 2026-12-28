using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// An arrival on the ground never asks for a stand no taxi route reaches from where it stands. KDFW's map draws stands no taxiway
/// line joins, so an airline's draw over every gate name meets one. Real layouts, sidecars and navdata.
/// </summary>
public class ArrivalStandReachTests
{
    private readonly AirportGroundLayout _dfw;
    private readonly GroundNode _bar;

    public ArrivalStandReachTests()
    {
        TestVnasData.EnsureInitialized();
        _dfw = Assert.IsType<AirportGroundLayout>(new TestAirportGroundData().GetLayout("DFW"));
        _bar = _dfw.GetRunwayHoldShortNodes("18R").OrderBy(n => n.Id).First();
    }

    [Fact]
    public void Pick_NeverNamesAStandNoTaxiRouteReaches()
    {
        List<string> unreached = [.. Arrivals(onGround: true).Where(a => !IsReached(PickFor(a))).Select(a => $"{a.Callsign} {PickFor(a)}")];

        Assert.Empty(unreached);
    }

    /// <summary>A first draw a route reaches stands: the check changes no other arrival's stand.</summary>
    [Fact]
    public void Pick_KeepsAReachableFirstDraw()
    {
        List<AircraftState> flying = Arrivals(onGround: false);
        List<AircraftState> reachable = [.. flying.Where(a => IsReached(PickFor(a)))];
        Assert.NotEmpty(reachable);

        Assert.All(reachable, a => Assert.Equal(PickFor(a), PickFor(Arrival(a.Callsign, onGround: true))));
    }

    /// <summary>An aircraft still flying has no taxi start, so its first draw is not checked.</summary>
    [Fact]
    public void Pick_StillFlying_IsNotChecked() => Assert.Contains(Arrivals(onGround: false), a => !IsReached(PickFor(a)));

    /// <summary>An aircraft on its landing roll has no taxi start yet either: it draws what it drew in the air.</summary>
    [Fact]
    public void Pick_RollingOut_IsNotChecked()
    {
        AircraftState flying = Arrivals(onGround: false).First(a => !IsReached(PickFor(a)));
        AircraftState rolling = Arrival(flying.Callsign, onGround: true);
        rolling.Phases = new PhaseList();
        rolling.Phases.Add(new LandingPhase());

        Assert.Equal(PickFor(flying), PickFor(rolling));
    }

    /// <summary>From a stand no taxiway joins, no draw is reachable: after five the pilot names none.</summary>
    [Fact]
    public void Pick_WhenNoDrawIsReachable_NamesNone()
    {
        AircraftState aircraft = Arrival("SWA1000", onGround: true);
        aircraft.Position = Assert.IsType<GroundNode>(_dfw.FindParkingByName("A35")).Position;

        Assert.Null(PickFor(aircraft));
        Assert.True(ArrivalParkingPicker.HasParkingNames(_dfw));
    }

    private List<AircraftState> Arrivals(bool onGround) => [.. Enumerable.Range(1000, 100).Select(number => Arrival($"SWA{number}", onGround))];

    private AircraftState Arrival(string callsign, bool onGround) =>
        new()
        {
            Callsign = callsign,
            AircraftType = "B738",
            Position = _bar.Position,
            IsOnGround = onGround,
        };

    private string? PickFor(AircraftState aircraft) => ArrivalParkingPicker.Pick(aircraft, _dfw, [], 0, NavigationDatabase.Instance.AirportSidecars);

    /// <summary>Whether a route reaches <paramref name="stand"/> from the bar; true for no stand, which names nothing unreachable.</summary>
    private bool IsReached(string? stand)
    {
        AircraftCategory category = AircraftCategorization.Categorize("B738");
        WakeTurbulenceData.WakeClass wake = WakeTurbulenceData.WakeClassForType("B738", category);
        return (stand is null) || (TaxiPathfinder.FindRoute(_dfw, _bar.Id, _dfw.FindParkingByName(stand)!.Id, category, wake) is not null);
    }
}
