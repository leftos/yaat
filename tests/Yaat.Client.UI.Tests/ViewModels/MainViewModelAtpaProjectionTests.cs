using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// Projection of the room's <c>AtpaResultsChanged</c> pair list onto the per-aircraft ATPA fields the
/// radar renderer reads. Mirrors the conflict-alert projection: only the trailing aircraft of a pairing
/// carries it, every aircraft is visited so a cleared pairing blanks its fields, and an aircraft that
/// arrives after the broadcast is seeded from the current set.
/// </summary>
public class MainViewModelAtpaProjectionTests
{
    private static MainViewModel NewVm() => new(new FakeFilePickerService());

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
        MainViewModel vm = NewVm();
        vm.ApplyScenarioBootstrap(
            new ScenarioBootstrap
            {
                ScenarioId = "scenario-atpa",
                ScenarioName = "ATPA Test",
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

    [AvaloniaFact]
    public void ApplyAtpaResults_SetsFieldsOnTrailingAircraftOnly()
    {
        MainViewModel vm = VmWith("LEAD1", "TRAIL1", "OTHER1");

        vm.ApplyAtpaResults([new AtpaPairDto("TRAIL1", "LEAD1", 5.0, AtpaConeState.Warning)]);

        AircraftModel trail = Find(vm, "TRAIL1");
        Assert.Equal("LEAD1", trail.AtpaLeadCallsign);
        Assert.Equal(5.0, trail.AtpaAllowedSeparationNm);
        Assert.Equal(AtpaConeState.Warning, trail.AtpaConeState);

        // The leader carries no pairing of its own, and neither does an unrelated aircraft.
        foreach (AircraftModel? ac in new[] { Find(vm, "LEAD1"), Find(vm, "OTHER1") })
        {
            Assert.Null(ac.AtpaLeadCallsign);
            Assert.Equal(0, ac.AtpaAllowedSeparationNm);
            Assert.Equal(AtpaConeState.Monitor, ac.AtpaConeState);
        }
    }

    [AvaloniaFact]
    public void ApplyAtpaResults_EmptyList_ClearsPreviousPair()
    {
        MainViewModel vm = VmWith("LEAD1", "TRAIL1");

        vm.ApplyAtpaResults([new AtpaPairDto("TRAIL1", "LEAD1", 4.0, AtpaConeState.Alert)]);
        vm.ApplyAtpaResults([]);

        AircraftModel trail = Find(vm, "TRAIL1");
        Assert.Null(trail.AtpaLeadCallsign);
        Assert.Equal(0, trail.AtpaAllowedSeparationNm);
        Assert.Equal(AtpaConeState.Monitor, trail.AtpaConeState);
    }

    [AvaloniaFact]
    public void LateAddedAircraft_IsSeededFromCurrentPairs()
    {
        MainViewModel vm = VmWith("LEAD1");

        // The pairing arrives before the trailing aircraft's first per-aircraft update.
        vm.ApplyAtpaResults([new AtpaPairDto("TRAIL1", "LEAD1", 6.0, AtpaConeState.Monitor)]);

        vm.OnAircraftUpdated(MakeAircraft("TRAIL1"));
        Dispatcher.UIThread.RunJobs();

        AircraftModel trail = Find(vm, "TRAIL1");
        Assert.Equal("LEAD1", trail.AtpaLeadCallsign);
        Assert.Equal(6.0, trail.AtpaAllowedSeparationNm);
        Assert.Equal(AtpaConeState.Monitor, trail.AtpaConeState);
    }

    /// <summary>
    /// The server drops its ATPA cache on unload without broadcasting an empty set, so the client's
    /// mirror must be dropped with the rest of the scenario state — otherwise the next scenario's first
    /// incremental aircraft update seeds the previous scenario's pairing onto it.
    /// </summary>
    [AvaloniaFact]
    public void ClearScenarioState_DropsPairs_SoLateAddedAircraftIsNotSeeded()
    {
        MainViewModel vm = VmWith("LEAD1", "TRAIL1");
        vm.ApplyAtpaResults([new AtpaPairDto("TRAIL1", "LEAD1", 5.0, AtpaConeState.Warning)]);

        vm.ClearScenarioState();

        vm.OnAircraftUpdated(MakeAircraft("TRAIL1"));
        Dispatcher.UIThread.RunJobs();

        AircraftModel trail = Find(vm, "TRAIL1");
        Assert.Null(trail.AtpaLeadCallsign);
        Assert.Equal(0, trail.AtpaAllowedSeparationNm);
        Assert.Equal(AtpaConeState.Monitor, trail.AtpaConeState);
    }

    /// <summary>
    /// Conflict-alert twin of <see cref="ClearScenarioState_DropsPairs_SoLateAddedAircraftIsNotSeeded"/>:
    /// the mirrored conflict set is server-authoritative and must not outlive the scenario it came from.
    /// </summary>
    [AvaloniaFact]
    public void ClearScenarioState_DropsConflictPairs()
    {
        MainViewModel vm = VmWith("ALPHA1", "BRAVO1");
        vm.ApplyConflictAlerts([new ConflictAlertDto("conflict-1", "ALPHA1", "BRAVO1")]);

        vm.ClearScenarioState();

        vm.OnAircraftUpdated(MakeAircraft("ALPHA1"));
        Dispatcher.UIThread.RunJobs();

        Assert.Null(Find(vm, "ALPHA1").ConflictPeerCallsign);
    }

    /// <summary>
    /// A STARS pair's suppressed and acknowledged state reaches both members with the peer, and a cleared pair clears them; an
    /// ERAM pair never touches them.
    /// </summary>
    [AvaloniaFact]
    public void ApplyConflictAlerts_ProjectsTheStarsPairsState_OntoBothMembers()
    {
        MainViewModel vm = VmWith("ALPHA1", "BRAVO1", "CHARLIE1", "DELTA1");

        vm.ApplyConflictAlerts([
            new ConflictAlertDto("CA_ALPHA1_BRAVO1", "ALPHA1", "BRAVO1", Suppressed: true, Acknowledged: true),
            new ConflictAlertDto("CA_CHARLIE1_DELTA1", "CHARLIE1", "DELTA1", Acknowledged: true),
            new ConflictAlertDto("ESTCA_ALPHA1_DELTA1", "ALPHA1", "DELTA1", ConflictAlertKind.Eram, Suppressed: true),
        ]);

        Assert.True(ConflictSuppressedOf(vm, "ALPHA1"));
        Assert.True(ConflictSuppressedOf(vm, "BRAVO1"));
        Assert.True(ConflictAcknowledgedOf(vm, "BRAVO1"));
        Assert.False(ConflictSuppressedOf(vm, "DELTA1"));
        Assert.True(ConflictAcknowledgedOf(vm, "DELTA1"));

        vm.ApplyConflictAlerts([]);

        Assert.False(ConflictSuppressedOf(vm, "ALPHA1"));
        Assert.False(ConflictAcknowledgedOf(vm, "DELTA1"));
    }

    /// <summary>An aircraft added after the broadcast is seeded with its STARS pair's state, as it is with the peer.</summary>
    [AvaloniaFact]
    public void ALateAddedAircraft_IsSeededWithItsStarsPairsState()
    {
        MainViewModel vm = VmWith("ALPHA1");
        vm.ApplyConflictAlerts([new ConflictAlertDto("CA_ALPHA1_BRAVO1", "ALPHA1", "BRAVO1", Suppressed: true, Acknowledged: true)]);

        vm.OnAircraftUpdated(MakeAircraft("BRAVO1"));
        Dispatcher.UIThread.RunJobs();

        AircraftModel bravo = Find(vm, "BRAVO1");
        Assert.Equal("ALPHA1", bravo.ConflictPeerCallsign);
        Assert.True(ConflictSuppressedOf(vm, bravo.Callsign));
        Assert.True(ConflictAcknowledgedOf(vm, bravo.Callsign));
    }

    // The state of the STARS pair a callsign shows (the ranking the Scope draws with), false when it is in none.
    private static bool ConflictSuppressedOf(MainViewModel vm, string callsign) =>
        ScopeStarsConflictGate.PairFor(callsign, vm.ConflictAlerts)?.Suppressed ?? false;

    private static bool ConflictAcknowledgedOf(MainViewModel vm, string callsign) =>
        ScopeStarsConflictGate.PairFor(callsign, vm.ConflictAlerts)?.Acknowledged ?? false;
}
