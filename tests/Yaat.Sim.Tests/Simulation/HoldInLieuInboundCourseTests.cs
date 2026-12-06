using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases.Approach;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// The hold-in-lieu of procedure turn is flown on the hold leg's own published inbound course. KACV RNAV (GPS)
/// RWY 1 has a HILPT at the SEGVE IAF: HF SEGVE 012.7° magnetic (the course field of an HA/HF/HM leg is the
/// inbound holding course), with no recommended navaid, so it converts with the airport's magnetic variation of
/// record (KACV E017): 029.7° true.
/// </summary>
public class HoldInLieuInboundCourseTests(ITestOutputHelper output)
{
    [Fact]
    public void Capp_KacvR01_DctSegve_HoldInLieuInboundIsPublishedHoldCourseConvertedWithAirportVariation()
    {
        TestVnasData.EnsureInitialized();
        NavigationDatabase navDb = Assert.IsType<NavigationDatabase>(TestVnasData.NavigationDb);
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(navDb.GetApproach("KACV", "R01"));

        CifpLeg holdLeg = Assert.IsType<CifpLeg>(procedure.HoldInLieuLeg);
        Assert.Equal("SEGVE", holdLeg.FixIdentifier);
        Assert.True(string.IsNullOrWhiteSpace(holdLeg.RecommendedNavaidId), $"HF SEGVE unexpectedly names navaid {holdLeg.RecommendedNavaidId}");
        Assert.Equal(12.7, holdLeg.OutboundCourse);
        Assert.Equal(17.0, navDb.GetAirportMagneticVariation("KACV"));

        (double Lat, double Lon)? segve = navDb.GetFixPosition("SEGVE");
        Assert.NotNull(segve);

        // South-west of SEGVE, heading for it: cleared direct SEGVE for the approach, entering the HILPT there.
        var aircraft = new AircraftState
        {
            Callsign = "N123AB",
            AircraftType = "C172",
            TrueHeading = new TrueHeading(30.0),
            Position = new LatLon(segve.Value.Lat - 0.15, segve.Value.Lon - 0.1),
            Altitude = 4000,
            IndicatedAirspeed = 110,
            Declination = 15.0,
            FlightPlan = new AircraftFlightPlan { Destination = "KACV", Route = "" },
            Procedure = new AircraftProcedure(),
        };
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "SEGVE", Position = new LatLon(segve.Value.Lat, segve.Value.Lon) });

        var cmd = new ClearedApproachCommand(
            "R01",
            "KACV",
            Force: false,
            AtFix: null,
            AtFixLat: null,
            AtFixLon: null,
            DctFix: "SEGVE",
            DctFixLat: segve.Value.Lat,
            DctFixLon: segve.Value.Lon,
            CrossFixAltitude: null,
            CrossFixAltType: null
        );
        CommandResult result = ApproachCommandHandler.TryClearedApproach(cmd, aircraft, 0);
        Assert.True(result.Success, result.Message);
        Assert.NotNull(aircraft.Phases);

        HoldingPatternPhase hold = Assert.Single(aircraft.Phases.Phases.OfType<HoldingPatternPhase>());
        output.WriteLine($"HILPT at {hold.FixName}: inbound {hold.InboundCourse}T, {hold.Direction} turns");
        Assert.Equal("SEGVE", hold.FixName);
        Assert.Equal(30, hold.InboundCourse);
    }

    /// <summary>
    /// KILG ILS RWY 1: the HILPT at HADIN (HF 015.1°M) names the IL terminal NDB of region K6 (HADIN, W0100), not the IL
    /// NDB of region K4 (IRESH, E0050) an identifier-only lookup finds first, so the inbound course is 005.1°T, flown as
    /// 005 (the K4 value would give 020).
    /// </summary>
    [Fact]
    public void Kilg_I01_HoldInLieu_UsesTheK6IlNdbDeclination()
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(navDb.GetApproach("KILG", "I01"));
        CifpLeg holdLeg = Assert.IsType<CifpLeg>(procedure.HoldInLieuLeg);
        Assert.Equal("HADIN", holdLeg.FixIdentifier);
        Assert.Equal(15.1, holdLeg.OutboundCourse);
        Assert.Equal(5.0, navDb.GetStationDeclination("IL"));
        (double Lat, double Lon) hadin = Assert.IsType<(double, double)>(navDb.GetFixPosition("HADIN"));

        HoldingPatternPhase hold = Assert.IsType<HoldingPatternPhase>(
            ApproachCommandHandler.BuildHoldInLieuPhase(
                holdLeg,
                ApproachCommandHandler.HoldInLieuNavaidLeg(procedure, holdLeg),
                [new ApproachFix("HADIN", hadin.Lat, hadin.Lon)],
                "KILG",
                new TrueHeading(0.0)
            )
        );

        Assert.Equal("HADIN", hold.FixName);
        Assert.Equal(5, hold.InboundCourse);
    }
}
