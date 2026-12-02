using Avalonia.Headless.XUnit;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// A scenario restart clears the room's world and repopulates it from t=0, so most of the abandoned
/// run's aircraft are gone — back in the delayed-spawn queue, or, for generator traffic drawn against
/// the re-drawn RNG seed, never returning. None of that reaches the client on its own: the server's
/// teardown runs with broadcasts suppressed, so no <c>AircraftDeleted</c> is sent, and
/// <c>OnAircraftUpdated</c> only ever adds or updates. Left alone the scope keeps every vanished
/// aircraft, frozen where the abandoned run left it.
///
/// <c>OnScenarioRestarted</c> is the repair: the server broadcasts its post-restart manifest to the
/// whole room and the client replaces its list wholesale. <c>OnScenarioRewound</c> does the same for a
/// timeline scrub, which has the identical problem for every room member except the one that issued
/// it. The two differ only in whether the bookmarks survive — covered at the bottom.
///
/// These tests drive the synchronous halves (<c>ApplyScenarioRestart</c> / <c>ApplyScenarioRewind</c>)
/// because the handlers themselves only marshal onto the UI thread.
/// </summary>
public class MainViewModelScenarioRestartTests
{
    private static MainViewModel NewVm() => new(new FakeFilePickerService());

    private static AircraftDto MakeAircraft(string callsign, string status) =>
        new()
        {
            Callsign = callsign,
            AircraftType = "B738",
            Latitude = 37.62,
            Longitude = -122.22,
            Heading = 90,
            Altitude = 0,
            GroundSpeed = 0,
            BeaconCode = 1200,
            TransponderMode = "Standby",
            IsIdenting = false,
            VerticalSpeed = 0,
            AssignedHeading = null,
            AssignedAltitude = null,
            AssignedSpeed = null,
            Departure = "OAK",
            Destination = "LAX",
            Route = "",
            FlightRules = "IFR",
            Status = status,
        };

    [AvaloniaFact]
    public void OnScenarioRestarted_DropsAircraftMissingFromTheManifest()
    {
        MainViewModel vm = NewVm();
        vm.ApplyScenarioBootstrap(
            new ScenarioBootstrap
            {
                ScenarioId = "scenario-1",
                ScenarioName = "OAK Ground",
                PrimaryAirportId = "OAK",
                PositionDisplayConfig = null,
                StudentPositionCallsign = null,
                FlightStripsConfig = null,
                Aircraft = [MakeAircraft("SWA101", "Active"), MakeAircraft("UAL202", "Active"), MakeAircraft("FDX303", "Active")],
                ElapsedSeconds = 0,
                SessionStartUtc = null,
            }
        );
        Assert.Equal(3, vm.Aircraft.Count);

        // The restart keeps SWA101 live, puts UAL202 back in the delayed queue, and drops FDX303
        // entirely (generator traffic drawn against the old seed).
        vm.ApplyScenarioRestart([MakeAircraft("SWA101", "Active"), MakeAircraft("UAL202", "Delayed (120s)")], null);

        Assert.Equal(["SWA101", "UAL202"], vm.Aircraft.Select(a => a.Callsign).OrderBy(c => c, StringComparer.Ordinal));
        Assert.DoesNotContain(vm.Aircraft, a => a.Callsign == "FDX303");
    }

    [AvaloniaFact]
    public void OnScenarioRestarted_RestoresStaleAircraftToTheirManifestState()
    {
        MainViewModel vm = NewVm();
        vm.ApplyScenarioBootstrap(
            new ScenarioBootstrap
            {
                ScenarioId = "scenario-1",
                ScenarioName = "OAK Ground",
                PrimaryAirportId = "OAK",
                PositionDisplayConfig = null,
                StudentPositionCallsign = null,
                FlightStripsConfig = null,
                Aircraft = [MakeAircraft("UAL202", "Active")],
                ElapsedSeconds = 0,
                SessionStartUtc = null,
            }
        );
        Assert.False(vm.Aircraft[0].IsDelayed);

        // Same callsign, but the restart re-queued it — a merge would have left it showing Active at
        // its abandoned-run position.
        vm.ApplyScenarioRestart([MakeAircraft("UAL202", "Delayed (120s)")], null);

        AircraftModel restored = Assert.Single(vm.Aircraft);
        Assert.Equal("UAL202", restored.Callsign);
        Assert.True(restored.IsDelayed);
    }

    /// <summary>
    /// The pending-spawn indicator counts down as delayed aircraft appear. A restart re-queues them,
    /// so both counters have to be recomputed from the manifest or the badge reads for the run that
    /// was abandoned.
    /// </summary>
    [AvaloniaFact]
    public void OnScenarioRestarted_RecomputesDelayedSpawnCounters()
    {
        MainViewModel vm = NewVm();
        vm.ApplyScenarioBootstrap(
            new ScenarioBootstrap
            {
                ScenarioId = "scenario-1",
                ScenarioName = "OAK Ground",
                PrimaryAirportId = "OAK",
                PositionDisplayConfig = null,
                StudentPositionCallsign = null,
                FlightStripsConfig = null,
                Aircraft = [MakeAircraft("SWA101", "Active")],
                ElapsedSeconds = 0,
                SessionStartUtc = null,
            }
        );
        Assert.Equal(0, vm.InitialDelayedSpawnCount);
        Assert.Equal(0, vm.PendingDelayedSpawnCount);

        vm.ApplyScenarioRestart([MakeAircraft("SWA101", "Delayed (60s)"), MakeAircraft("UAL202", "Delayed (120s)")], null);

        Assert.Equal(2, vm.InitialDelayedSpawnCount);
        Assert.Equal(2, vm.PendingDelayedSpawnCount);
    }

    // --- Rewind shares the aircraft replacement but not the bookmark reset ---

    /// <summary>
    /// A rewind hits the same additive-stream problem — the reload is broadcast-suppressed, so
    /// aircraft absent at the target time are never deleted client-side — and gets the same manifest
    /// treatment. The one thing it must <em>not</em> copy from restart is dropping the bookmarks:
    /// restart discards the tape (and <c>RestartScenarioAsync</c> drops them server-side too), while
    /// <c>RewindAsync</c> deliberately carries <c>savedBookmarks</c> across the reload because
    /// bookmarks are timeline-global. Clearing them here would delete shared room state on every scrub.
    /// </summary>
    [AvaloniaFact]
    public void ScenarioRewound_ReplacesAircraftButKeepsBookmarks()
    {
        MainViewModel vm = NewVm();
        vm.ApplyScenarioBootstrap(
            new ScenarioBootstrap
            {
                ScenarioId = "scenario-1",
                ScenarioName = "OAK Ground",
                PrimaryAirportId = "OAK",
                PositionDisplayConfig = null,
                StudentPositionCallsign = null,
                FlightStripsConfig = null,
                Aircraft = [MakeAircraft("SWA101", "Active"), MakeAircraft("FDX303", "Active")],
                ElapsedSeconds = 0,
                SessionStartUtc = null,
            }
        );
        vm.ApplyBookmarks([new TimelineBookmarkDto("bm-1", 120, "Before the go-around", "JD")]);
        Assert.True(vm.HasBookmarks);

        vm.ApplyScenarioRewind([MakeAircraft("SWA101", "Active")]);

        Assert.Equal(["SWA101"], vm.Aircraft.Select(a => a.Callsign));
        Assert.True(vm.HasBookmarks, "a rewind keeps the tape, so its bookmarks must survive");
        Assert.Equal("bm-1", Assert.Single(vm.Bookmarks).Id);
    }

    [AvaloniaFact]
    public void ScenarioRestarted_DropsBookmarksWithTheTape()
    {
        MainViewModel vm = NewVm();
        vm.ApplyScenarioBootstrap(
            new ScenarioBootstrap
            {
                ScenarioId = "scenario-1",
                ScenarioName = "OAK Ground",
                PrimaryAirportId = "OAK",
                PositionDisplayConfig = null,
                StudentPositionCallsign = null,
                FlightStripsConfig = null,
                Aircraft = [MakeAircraft("SWA101", "Active")],
                ElapsedSeconds = 0,
                SessionStartUtc = null,
            }
        );
        vm.ApplyBookmarks([new TimelineBookmarkDto("bm-1", 120, "Before the go-around", "JD")]);
        Assert.True(vm.HasBookmarks);

        vm.ApplyScenarioRestart([MakeAircraft("SWA101", "Active")], null);

        Assert.False(vm.HasBookmarks, "a restart discards the tape, so its bookmarks go with it");
    }
}
