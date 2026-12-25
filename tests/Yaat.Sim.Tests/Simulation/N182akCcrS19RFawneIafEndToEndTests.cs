using Microsoft.Extensions.Logging;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// E2E recording replay for N182AK on the LDA RWY 19R approach at KCCR (X19R).
///
/// The recording was made on the SOFIA TWO VOR/DME RWY 19R (S19R), which AIRAC 2613 removed with its common-leg IF
/// FAWNE: the controller issued <c>DCT FAWNE</c> at t=1475 and <c>CAPP S19R</c> at t=1493. The replay stops just before
/// the DCT and sends the X19R equivalents live: <c>DCT JOANS</c> at t=1475 (JOANS is the X19R common-leg IF, about 1 nm
/// west of where FAWNE was), then <c>CAPP X19R</c> once that DCT has finished and the route is empty, as the recorded DCT
/// FAWNE had before its CAPP, so the transition is chosen by position. Unlike in the recording, a route that runs out now
/// continues direct to the pilot's cleared destination (the scenario's clearance limit, KUKI, which the amendment to KCCR
/// does not change), so the route never empties. Before the DCT the cleared destination and the remaining route
/// navigation are cleared, the state the phase-wiring test starts from, so DCT JOANS finishes with an empty route as
/// DCT FAWNE did. The published procedure starts at
/// JOANS and flies JOANS → ZUKOP → KTLIN (FAF) on 185° magnetic (198° true), then CF RW19R 185° to the runway.
///
/// Bug: <see cref="ApproachCommandHandler.SelectBestTransition"/>'s position-based
/// fallback picked REJOY (a transition IAF about 10 nm east) because it only considered
/// transition IAFs and ignored the common-leg IAF. The aircraft turned right and started
/// flying back to REJOY.
///
/// Recording: tests/Yaat.Sim.Tests/TestData/b143fc615682.zip
/// </summary>
public class N182akCcrS19RFawneIafEndToEndTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/b143fc615682.zip";

    private static SessionRecording? LoadRecording() => RecordingLoader.Load(RecordingPath);

    private SimulationEngine? BuildEngine()
    {
        TestVnasData.EnsureInitialized();
        if (TestVnasData.NavigationDb is null)
        {
            return null;
        }

        var groundData = new TestAirportGroundData();
        SimLogBuilder.CreateForTest(output).EnableCategory("ApproachCommandHandler", LogLevel.Debug).InitializeSimLog();

        return new SimulationEngine(groundData, PushPlanStore.CreateShipped());
    }

    [Fact]
    public void N182ak_CappX19RFromJoans_DoesNotFlyEastBackToRejoy()
    {
        SessionRecording? recording = LoadRecording();
        SimulationEngine? engine = BuildEngine();
        Assert.NotNull(recording);
        Assert.NotNull(engine);

        // Replay to just before the recorded DCT FAWNE (t=1475), send DCT JOANS live at t=1475, and send CAPP X19R once
        // the DCT has finished and emptied the route, so SelectBestTransition falls back to the aircraft's position.
        // Recording predates the persisted ValidateDctFixes toggle, so override (matches the
        // SWA5131 E2E test pattern): the original session ran with validation off.
        engine.ReplayWithScenarioOverride(recording, 1474, scenario => scenario.ValidateDctFixes = false);
        engine.TickOneSecond();
        AircraftState staged = Assert.IsType<AircraftState>(engine.FindAircraft("N182AK"));
        output.WriteLine(
            $"t=1475 cleared destination {staged.ClearedDestination}, route [{string.Join(", ", staged.Targets.NavigationRoute.Select(n => n.Name))}]"
        );
        staged.ClearedDestination = "";
        staged.Targets.NavigationRoute.Clear();
        CommandResult dct = engine.SendCommand("N182AK", "DCT JOANS");
        Assert.True(dct.Success, dct.Message);
        const int DctHangGuardSeconds = 180;
        int cappSecond = 1475;
        while (engine.FindAircraft("N182AK")?.Targets.NavigationRoute.Count > 0)
        {
            Assert.True(cappSecond - 1475 < DctHangGuardSeconds, $"hung: DCT JOANS still in the route after {DctHangGuardSeconds} s");
            engine.TickOneSecond();
            cappSecond++;
        }

        Assert.Empty(Assert.IsType<AircraftState>(engine.FindAircraft("N182AK")).Targets.NavigationRoute);
        output.WriteLine($"CAPP X19R at t={cappSecond}");
        CommandResult capp = engine.SendCommand("N182AK", "CAPP X19R");
        Assert.True(capp.Success, capp.Message);
        engine.TickOneSecond();

        AircraftState? aircraft = engine.FindAircraft("N182AK");
        Assert.NotNull(aircraft);

        output.WriteLine(
            $"t={cappSecond + 1} pos=({aircraft.Position.Lat:F4},{aircraft.Position.Lon:F4}) "
                + $"hdg={aircraft.TrueHeading.Degrees:F1} alt={aircraft.Altitude:F0}"
        );

        ApproachNavigationPhase? navPhase = aircraft.Phases?.Phases.OfType<ApproachNavigationPhase>().FirstOrDefault();
        Assert.NotNull(navPhase);
        output.WriteLine($"Approach fixes after CAPP: {string.Join(" → ", navPhase.Fixes.Select(f => f.Name))}");
        Assert.DoesNotContain(navPhase.Fixes, f => f.Name == "REJOY");

        Assert.DoesNotContain(aircraft.Targets.NavigationRoute, n => n.Name == "REJOY");

        double startLat = aircraft.Position.Lat;
        double startLon = aircraft.Position.Lon;

        // Tick 120 seconds — long enough for the aircraft to complete its turn onto the
        // 185° magnetic feeder course (198° true) and start tracking south toward ZUKOP.
        // Bug behavior: aircraft would turn right and fly EAST toward REJOY (about 10 nm
        // east of JOANS), ending up at higher longitude with heading near 90° true.
        for (int t = cappSecond + 2; t <= cappSecond + 122; t++)
        {
            engine.TickOneSecond();

            aircraft = engine.FindAircraft("N182AK");
            if (aircraft is null)
            {
                break;
            }

            if (t % 10 == 0)
            {
                string nextFix = aircraft.Targets.NavigationRoute.Count > 0 ? aircraft.Targets.NavigationRoute[0].Name : "(none)";
                output.WriteLine(
                    $"t={t} pos=({aircraft.Position.Lat:F4},{aircraft.Position.Lon:F4}) "
                        + $"hdg={aircraft.TrueHeading.Degrees:F0} alt={aircraft.Altitude:F0} next={nextFix}"
                );
            }
        }

        Assert.NotNull(aircraft);
        output.WriteLine($"Final: pos=({aircraft.Position.Lat:F4},{aircraft.Position.Lon:F4}) hdg={aircraft.TrueHeading.Degrees:F0}");

        // After the turn, aircraft should be heading south on the published feeder. The
        // JOANS→ZUKOP course is 198° true (185° magnetic with the ICCR localizer's E013). Allow a
        // generous window because the heading evolves toward the FAC during the leg.
        double finalHdg = aircraft.TrueHeading.Degrees;
        Assert.True(
            finalHdg is >= 160 and <= 240,
            $"Aircraft final heading {finalHdg:F0}° is not in the south-toward-ZUKOP range [160°, 240°] — feeder not being flown."
        );

        // Aircraft must NOT have ended up east of its starting longitude. REJOY is at
        // -121.77 (well east); a flight back to REJOY would push longitude up.
        Assert.True(
            aircraft.Position.Lon <= startLon + 0.01,
            $"Aircraft drifted east (start lon {startLon:F4}, end lon {aircraft.Position.Lon:F4}) — flying back to REJOY (bug behavior)."
        );

        // Aircraft must have moved south (toward ZUKOP/KTLIN) — not stayed at JOANS or moved north.
        Assert.True(
            aircraft.Position.Lat < startLat - 0.005,
            $"Aircraft did not progress south (start lat {startLat:F4}, end lat {aircraft.Position.Lat:F4}) — feeder not being flown."
        );
    }
}
