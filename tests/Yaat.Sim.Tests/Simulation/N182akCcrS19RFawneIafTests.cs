using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// Phase-wiring tests for the LDA RWY 19R approach at KCCR (X19R) when an aircraft has just passed JOANS (the
/// common-leg IAF/IF) and CAPP X19R is issued with an empty NavigationRoute.
///
/// Bug context: N182AK was given <c>DCT FAWNE</c> (the S19R common-leg IF, removed in AIRAC 2613), the DCT completed
/// (NavigationRoute emptied), then <c>CAPP S19R</c> was issued. <see cref="ApproachCommandHandler.SelectBestTransition"/>
/// fell into its position-based fallback, which only considers transition IAFs. REJOY (a transition IAF about 10 nm
/// east) was selected even though the common-leg IAF was 0.33 nm away. The aircraft turned right and started flying back
/// to REJOY. X19R has the same shape with JOANS in FAWNE's place.
///
/// CIFP shape (AIRAC 2613):
///   Common: JOANS (IAF, IF, ≥2000) → ZUKOP (CF, 185.0°, ≥1500) → KTLIN (FAF, CF, 185.0°, ≥1400) → RW19R (MAP, 185.0°)
///   Transition KTLIN: KTLIN (IF, ≥2800) → KTLIN (PI, IAF, ≥2600, 049.8°, 10 nm, .L)
///   Transition REJOY: REJOY (IAF) → JOANS (CF, ≥2000)
/// </summary>
public class N182akCcrS19RFawneIafTests(ITestOutputHelper output)
{
    private static NavigationDatabase? GetNavDb()
    {
        TestVnasData.EnsureInitialized();
        return TestVnasData.NavigationDb;
    }

    private static AircraftState MakeC182NearJoans(double trueHeading)
    {
        // Position 0.34 nm SSE of JOANS: the recording snapshot at t=1490 had N182AK 0.33 nm SSE of FAWNE, the S19R IF
        // JOANS replaces. Hard-coded literal so the test geometry is explicit; JOANS position itself comes from navdata.
        return new AircraftState
        {
            Callsign = "N182AK",
            AircraftType = "C182/G",
            TrueHeading = new TrueHeading(trueHeading),
            Position = new LatLon(38.1663, -121.9797),
            Altitude = 6000,
            IndicatedAirspeed = 80,
            Declination = 12.876, // matches snapshot
            FlightPlan = new AircraftFlightPlan
            {
                HasFlightPlan = true,
                Destination = "KCCR",
                Route = "OAK ENI KEARN",
                FlightRules = "IFR",
            },
            Procedure = new AircraftProcedure(),
        };
    }

    /// <summary>
    /// Targeted regression: with empty NavigationRoute and the aircraft 0.34 nm SSE of JOANS
    /// heading NNE, SelectBestTransition's position-based fallback must NOT pick REJOY just
    /// because it's the nearest transition IAF within ±90°. JOANS — a common-leg IAF — is
    /// closer; the aircraft is essentially on top of the IAF that starts the common segment.
    /// Returning the REJOY transition would route the aircraft about 10 nm east, the wrong way.
    /// </summary>
    [Fact]
    public void SelectBestTransition_AtJoansWithEmptyNavRoute_ReturnsNullNotRejoy()
    {
        NavigationDatabase navDb = Assert.IsType<NavigationDatabase>(GetNavDb());
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(navDb.GetApproach("KCCR", "X19R"));

        AircraftState aircraft = MakeC182NearJoans(trueHeading: 28.0);
        Assert.Empty(aircraft.Targets.NavigationRoute);

        CifpTransition? selected = ApproachCommandHandler.SelectBestTransition(procedure, aircraft);
        output.WriteLine($"Selected transition: {selected?.Name ?? "(none)"}");

        Assert.Null(selected);
    }

    /// <summary>
    /// Full CAPP X19R via the handler. The selected transition must be null (per the unit
    /// test above), so the approach loads from the common legs only — JOANS → ZUKOP → KTLIN.
    /// No procedure turn engages: even though the aircraft's instantaneous heading (28° true)
    /// would intercept the FAC at 170°, the published common-leg sequence delivers the
    /// aircraft to KTLIN on the 185° magnetic feeder course (198° true), the final approach
    /// course itself — clean alignment, no course reversal needed.
    /// </summary>
    [Fact]
    public void Capp_AtJoansWithEmptyNavRoute_X19RDoesNotRouteBackToRejoy()
    {
        NavigationDatabase navDb = Assert.IsType<NavigationDatabase>(GetNavDb());
        Assert.NotNull(navDb.GetApproach("KCCR", "X19R"));

        AircraftState aircraft = MakeC182NearJoans(trueHeading: 28.0);

        var cmd = new ClearedApproachCommand(
            "X19R",
            "KCCR",
            Force: false,
            AtFix: null,
            AtFixLat: null,
            AtFixLon: null,
            DctFix: null,
            DctFixLat: null,
            DctFixLon: null,
            CrossFixAltitude: null,
            CrossFixAltType: null
        );
        CommandResult result = ApproachCommandHandler.TryClearedApproach(cmd, aircraft, 0);

        output.WriteLine($"CAPP result: {result.Success} — {result.Message}");
        Assert.True(result.Success, result.Message);
        Assert.NotNull(aircraft.Phases);

        foreach (Phase phase in aircraft.Phases.Phases)
        {
            output.WriteLine($"Phase: {phase.GetType().Name}");
        }

        ApproachNavigationPhase? navPhase = aircraft.Phases.Phases.OfType<ApproachNavigationPhase>().FirstOrDefault();
        Assert.NotNull(navPhase);
        var fixNames = navPhase.Fixes.Select(f => f.Name).ToList();
        output.WriteLine($"Approach fixes: {string.Join(" → ", fixNames)}");

        Assert.DoesNotContain("REJOY", fixNames);
        Assert.Equal("JOANS", fixNames[0]);
        Assert.Contains("ZUKOP", fixNames);
        Assert.Contains("KTLIN", fixNames);

        // No procedure turn — the published feeder delivers alignment.
        ProcedureTurnPhase? pt = aircraft.Phases.Phases.OfType<ProcedureTurnPhase>().FirstOrDefault();
        Assert.Null(pt);
    }
}
