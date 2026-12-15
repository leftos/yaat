using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests;

/// <summary>
/// YAAT-3565: a pattern entry naming another runway that is refused leaves the aircraft exactly as it was. The runway
/// resolution used to write AssignedRunway and sync the destination runway before the rejects ran, so a refused
/// "ERB 30" for an aircraft in the OAK 28R pattern left it assigned to 30 (DestinationRunway 28R → 30).
/// Real OAK navdata; positions are placed in runway 30's frame.
/// </summary>
public class RefusedPatternEntryRunwayTests
{
    private readonly ITestOutputHelper _output;

    public RefusedPatternEntryRunwayTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    private static RunwayInfo Runway(string designator) => NavigationDatabase.Instance.GetRunway("OAK", designator)!;

    /// <summary>
    /// A C172 at 1000 ft placed <paramref name="alongTrackOutboundNm"/> out on runway 30's approach and
    /// <paramref name="crossTrackRightNm"/> to its right (the right-pattern side), flying the OAK 28R right pattern:
    /// assigned 28R, destination runway 28R, its phases built by an ERD 28R.
    /// </summary>
    private static AircraftState InOak28RRightPattern(double alongTrackOutboundNm, double crossTrackRightNm)
    {
        RunwayInfo rwy30 = Runway("30");
        RunwayInfo rwy28R = Runway("28R");
        (double cLat, double cLon) = GeoMath.ProjectPoint(
            rwy30.ThresholdLatitude,
            rwy30.ThresholdLongitude,
            rwy30.TrueHeading.ToReciprocal(),
            alongTrackOutboundNm
        );
        (double lat, double lon) = GeoMath.ProjectPoint(cLat, cLon, rwy30.TrueHeading + 90.0, crossTrackRightNm);
        var aircraft = new AircraftState
        {
            Callsign = "N805FM",
            AircraftType = "C172",
            AirportId = "OAK",
            Position = new LatLon(lat, lon),
            Altitude = rwy30.ElevationFt + 1000,
            TrueHeading = rwy30.TrueHeading + 180.0,
            IndicatedAirspeed = 90,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan { FlightRules = "VFR", Destination = "KOAK" },
            Phases = new PhaseList { AssignedRunway = rwy28R },
        };
        aircraft.Procedure.SetDestinationRunway("28R", fromStar: false);

        CommandResult downwind = PatternCommandHandler.TryEnterPattern(aircraft, Request(PatternEntryLeg.Downwind, "28R", null));
        Assert.True(downwind.Success, downwind.Message);
        return aircraft;
    }

    private static EnterPatternRequest Request(PatternEntryLeg leg, string runwayId, double? finalDistanceNm) =>
        new()
        {
            AtOrAboveFt = null,
            RequestedDirection = PatternDirection.Right,
            EntryLeg = leg,
            RunwayId = runwayId,
            FinalDistanceNm = finalDistanceNm,
            ActiveRunways = ActiveRunways.Empty,
            WarnRunwayCrossing = true,
            GroundLayout = null,
        };

    private void AssertRefusedAndUntouched(AircraftState aircraft, EnterPatternRequest request)
    {
        PhaseList? phasesBefore = aircraft.Phases;
        Phase? currentBefore = phasesBefore?.CurrentPhase;
        List<Phase> chainBefore = [.. phasesBefore?.Phases ?? []];
        string? assignedBefore = phasesBefore?.AssignedRunway?.Designator;
        string? destinationBefore = aircraft.Procedure.DestinationRunway;
        PatternDirection? trafficBefore = aircraft.Pattern.TrafficDirection;
        List<string> routeBefore = [.. aircraft.Targets.NavigationRoute.Select(t => t.Name)];

        CommandResult result = PatternCommandHandler.TryEnterPattern(aircraft, request);
        _output.WriteLine($"{request.EntryLeg} {request.RunwayId}: success={result.Success} message={result.Message}");

        Assert.False(result.Success);
        Assert.Same(phasesBefore, aircraft.Phases);
        Assert.Equal(assignedBefore, aircraft.Phases?.AssignedRunway?.Designator);
        Assert.Equal(destinationBefore, aircraft.Procedure.DestinationRunway);
        Assert.Equal(trafficBefore, aircraft.Pattern.TrafficDirection);
        Assert.Equal(routeBefore, aircraft.Targets.NavigationRoute.Select(t => t.Name));
        Assert.Same(currentBefore, aircraft.Phases?.CurrentPhase);
        Assert.Equal(chainBefore, aircraft.Phases?.Phases ?? []);
    }

    /// <summary>A jet established on final <paramref name="distanceNm"/> out from <paramref name="runwayId"/>, aligned with it.</summary>
    private static AircraftState JetOnFinal(string runwayId, double distanceNm, double aglFt)
    {
        RunwayInfo rwy = Runway(runwayId);
        (double lat, double lon) = GeoMath.ProjectPoint(rwy.ThresholdLatitude, rwy.ThresholdLongitude, rwy.TrueHeading.ToReciprocal(), distanceNm);
        var aircraft = new AircraftState
        {
            Callsign = "UAL1",
            AircraftType = "B738",
            AirportId = "OAK",
            FlightPlan = new AircraftFlightPlan { FlightRules = "IFR", Destination = "KOAK" },
            Position = new LatLon(lat, lon),
            TrueHeading = rwy.TrueHeading,
            Altitude = rwy.ElevationFt + aglFt,
            IndicatedAirspeed = 140,
            IsOnGround = false,
        };
        aircraft.Procedure.SetDestinationRunway(runwayId, fromStar: false);
        aircraft.Pattern.TrafficDirection = PatternDirection.Left;
        return aircraft;
    }

    private static void StartFinalApproach(AircraftState aircraft, RunwayInfo rwy)
    {
        var phases = new PhaseList { AssignedRunway = rwy };
        phases.Add(new FinalApproachPhase());
        phases.Start(
            new PhaseContext
            {
                ActiveRunways = ActiveRunways.Empty,
                Aircraft = aircraft,
                Targets = aircraft.Targets,
                Category = AircraftCategory.Jet,
                DeltaSeconds = 1.0,
                Runway = rwy,
                FieldElevation = rwy.ElevationFt,
                Logger = NullLogger.Instance,
            }
        );
        aircraft.Phases = phases;
    }

    private static EnterPatternRequest Final(string? runwayId) =>
        new()
        {
            AtOrAboveFt = null,
            RequestedDirection = PatternDirection.Left,
            EntryLeg = PatternEntryLeg.Final,
            RunwayId = runwayId,
            FinalDistanceNm = null,
            ActiveRunways = ActiveRunways.Empty,
            WarnRunwayCrossing = true,
            GroundLayout = null,
        };

    [Fact]
    public void EfParallel_TooLowForSidestep_LeavesAircraftUnchanged()
    {
        // 200 ft AGL on 28L final, 0.5 NM out: below the sidestep floor (the VfrShortFinalRunwayChangeTests setup).
        AircraftState aircraft = JetOnFinal("28L", distanceNm: 0.5, aglFt: 200);
        StartFinalApproach(aircraft, Runway("28L"));

        AssertRefusedAndUntouched(aircraft, Final("28R"));
    }

    [Fact]
    public void EfOtherRunway_ShortFinal_LeavesAircraftUnchanged()
    {
        // 3.5 NM out on 28L at 8000 ft, assigned 28R: too high for the close-in path, so the loop check refuses.
        AircraftState aircraft = JetOnFinal("28L", distanceNm: 3.5, aglFt: 8000);
        aircraft.Phases = new PhaseList { AssignedRunway = Runway("28R") };
        aircraft.Procedure.SetDestinationRunway("28R", fromStar: false);

        AssertRefusedAndUntouched(aircraft, Final("28L"));
    }

    [Fact]
    public void ErbNamedRunway_Refused_WithNoPhases_LeavesPhasesNull()
    {
        AircraftState aircraft = InOak28RRightPattern(alongTrackOutboundNm: 2.0, crossTrackRightNm: 3.0);
        aircraft.Phases = null;
        aircraft.Procedure.SetDestinationRunway(null, fromStar: false);

        AssertRefusedAndUntouched(aircraft, Request(PatternEntryLeg.Base, "30", 0.3));
        Assert.Null(aircraft.Phases);
    }

    [Fact]
    public void EfRefused_KeepsPersistentTrafficDirection()
    {
        // No runway named: EF to the assigned 28L from 3.5 NM at 8000 ft, refused by the loop check.
        AircraftState aircraft = JetOnFinal("28L", distanceNm: 3.5, aglFt: 8000);
        aircraft.Phases = new PhaseList { AssignedRunway = Runway("28L") };

        AssertRefusedAndUntouched(aircraft, Final(null));
        Assert.Equal(PatternDirection.Left, aircraft.Pattern.TrafficDirection);
    }

    [Fact]
    public void ErbOtherRunway_NoDistance_TooCloseForBase_LeavesRunwayAndRouteUnchanged()
    {
        AircraftState aircraft = InOak28RRightPattern(alongTrackOutboundNm: 0.5, crossTrackRightNm: 1.5);

        AssertRefusedAndUntouched(aircraft, Request(PatternEntryLeg.Base, "30", null));
    }

    [Fact]
    public void ErbOtherRunway_ShortExplicitDistance_LeavesRunwayAndRouteUnchanged()
    {
        AircraftState aircraft = InOak28RRightPattern(alongTrackOutboundNm: 2.0, crossTrackRightNm: 3.0);

        AssertRefusedAndUntouched(aircraft, Request(PatternEntryLeg.Base, "30", 0.3));
    }

    [Fact]
    public void ErbOtherRunway_Accepted_AssignsRunwayAndSyncsDestinationRunway()
    {
        AircraftState aircraft = InOak28RRightPattern(alongTrackOutboundNm: 2.0, crossTrackRightNm: 3.0);

        CommandResult result = PatternCommandHandler.TryEnterPattern(aircraft, Request(PatternEntryLeg.Base, "30", null));
        _output.WriteLine($"ERB 30: success={result.Success} message={result.Message}");

        Assert.True(result.Success, result.Message);
        Assert.Equal("30", aircraft.Phases!.AssignedRunway?.Designator);
        Assert.Equal("30", aircraft.Procedure.DestinationRunway);
    }
}
