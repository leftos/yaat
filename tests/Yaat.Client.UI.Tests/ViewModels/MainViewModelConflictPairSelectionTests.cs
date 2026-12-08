using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// An aircraft in several STARS conflict pairs shows its most urgent one: the first, in broadcast order, that is unsuppressed
/// and unacknowledged, else unsuppressed and acknowledged, else the first suppressed one. The broadcast and the late-add seed
/// pick the same pair.
/// </summary>
public class MainViewModelConflictPairSelectionTests
{
    private static AircraftDto MakeAircraft(string callsign) =>
        new()
        {
            Callsign = callsign,
            AircraftType = "B738",
            Latitude = 37.62,
            Longitude = -122.22,
            Heading = 90,
            Altitude = 3_000,
            GroundSpeed = 180,
            BeaconCode = 1200,
            TransponderMode = "ModeC",
            IsIdenting = false,
            VerticalSpeed = 0,
            AssignedHeading = null,
            AssignedAltitude = null,
            AssignedSpeed = null,
            Departure = "SFO",
            Destination = "OAK",
            Route = "",
            FlightRules = "IFR",
            Status = "Active",
        };

    private static MainViewModel VmWith(params string[] callsigns)
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        vm.ApplyScenarioBootstrap(
            new ScenarioBootstrap
            {
                ScenarioId = "scenario-ca",
                ScenarioName = "CA Test",
                PrimaryAirportId = "OAK",
                PositionDisplayConfig = null,
                StudentPositionCallsign = null,
                FlightStripsConfig = null,
                Aircraft = [.. callsigns.Select(MakeAircraft)],
                ElapsedSeconds = 0,
                SessionStartUtc = null,
            }
        );
        return vm;
    }

    private static AircraftModel Find(MainViewModel vm, string callsign) => vm.Aircraft.Single(a => a.Callsign == callsign);

    private static readonly ConflictAlertDto LiveAb = new("CA_ALPHA1_BRAVO1", "ALPHA1", "BRAVO1");

    private static readonly ConflictAlertDto SuppressedAc = new("CA_ALPHA1_CHARLIE1", "ALPHA1", "CHARLIE1", Suppressed: true);

    [AvaloniaFact]
    public void ALivePair_WinsOverASuppressedOneListedAfterIt()
    {
        MainViewModel vm = VmWith("ALPHA1", "BRAVO1", "CHARLIE1");

        vm.ApplyConflictAlerts([LiveAb, SuppressedAc]);

        Assert.Equal("BRAVO1", Find(vm, "ALPHA1").ConflictPeerCallsign);
        Assert.False(ConflictSuppressedOf(vm, "ALPHA1"));
    }

    [AvaloniaFact]
    public void ALivePair_WinsOverASuppressedOneListedBeforeIt()
    {
        MainViewModel vm = VmWith("ALPHA1", "BRAVO1", "CHARLIE1");

        vm.ApplyConflictAlerts([SuppressedAc, LiveAb]);

        Assert.Equal("BRAVO1", Find(vm, "ALPHA1").ConflictPeerCallsign);
        Assert.False(ConflictSuppressedOf(vm, "ALPHA1"));
    }

    [AvaloniaFact]
    public void AnUnacknowledgedPair_WinsOverAnAcknowledgedOne()
    {
        MainViewModel vm = VmWith("ALPHA1", "BRAVO1", "CHARLIE1");

        vm.ApplyConflictAlerts([
            new ConflictAlertDto("CA_ALPHA1_BRAVO1", "ALPHA1", "BRAVO1", Acknowledged: true),
            new ConflictAlertDto("CA_ALPHA1_CHARLIE1", "ALPHA1", "CHARLIE1"),
        ]);

        Assert.Equal("CHARLIE1", Find(vm, "ALPHA1").ConflictPeerCallsign);
        Assert.False(ConflictAcknowledgedOf(vm, "ALPHA1"));
    }

    [AvaloniaFact]
    public void AnAcknowledgedPair_WinsOverASuppressedOneListedBeforeIt()
    {
        MainViewModel vm = VmWith("ALPHA1", "BRAVO1", "CHARLIE1");

        vm.ApplyConflictAlerts([SuppressedAc, new ConflictAlertDto("CA_ALPHA1_BRAVO1", "ALPHA1", "BRAVO1", Acknowledged: true)]);

        AircraftModel alpha = Find(vm, "ALPHA1");
        Assert.Equal("BRAVO1", alpha.ConflictPeerCallsign);
        Assert.False(ConflictSuppressedOf(vm, alpha.Callsign));
        Assert.True(ConflictAcknowledgedOf(vm, alpha.Callsign));
    }

    [AvaloniaFact]
    public void WithEveryPairSuppressed_TheFirstSuppressedPairShows()
    {
        MainViewModel vm = VmWith("ALPHA1", "BRAVO1", "CHARLIE1");

        vm.ApplyConflictAlerts([
            new ConflictAlertDto("CA_ALPHA1_BRAVO1", "ALPHA1", "BRAVO1", Suppressed: true),
            new ConflictAlertDto("CA_ALPHA1_CHARLIE1", "ALPHA1", "CHARLIE1", Suppressed: true),
        ]);

        Assert.Equal("BRAVO1", Find(vm, "ALPHA1").ConflictPeerCallsign);
        Assert.True(ConflictSuppressedOf(vm, "ALPHA1"));
    }

    [AvaloniaFact]
    public void ALateAddedAircraft_IsSeededWithTheSamePairTheBroadcastPicks()
    {
        MainViewModel vm = VmWith("BRAVO1", "CHARLIE1");
        vm.ApplyConflictAlerts([SuppressedAc, LiveAb]);

        vm.OnAircraftUpdated(MakeAircraft("ALPHA1"));
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("BRAVO1", Find(vm, "ALPHA1").ConflictPeerCallsign);
        Assert.False(ConflictSuppressedOf(vm, "ALPHA1"));
    }

    // The state of the STARS pair a callsign shows (the ranking the Scope draws with), false when it is in none.
    private static bool ConflictSuppressedOf(MainViewModel vm, string callsign) =>
        ScopeStarsConflictGate.PairFor(callsign, vm.ConflictAlerts)?.Suppressed ?? false;

    private static bool ConflictAcknowledgedOf(MainViewModel vm, string callsign) =>
        ScopeStarsConflictGate.PairFor(callsign, vm.ConflictAlerts)?.Acknowledged ?? false;
}
