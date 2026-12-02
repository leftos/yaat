using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// A KFAT arrival placed on a vector or on the extended centerline of runway 29R (real navdata, the real I29RY), for the
/// approach-grade tests. The approach gate table is the committed CIFP's, so the FAF sits at its published 4.43 nm.
/// </summary>
internal sealed class FatFinalHarness
{
    public const string Callsign = "N900PB";

    public required SimulationEngine Engine { get; init; }
    public required AircraftState Aircraft { get; init; }
    public required RunwayInfo Runway { get; init; }
    public required AirportGroundLayout? Layout { get; init; }
    public List<string> Warnings { get; } = [];

    /// <summary>A B738 <paramref name="alongNm"/> out on the 29R extended centerline, <paramref name="offsetNm"/> to its north-east side.</summary>
    public static FatFinalHarness Build(double alongNm, double offsetNm, double magneticHeading, int altitudeFt) =>
        Build(
            new FinalPlacement
            {
                AlongNm = alongNm,
                OffsetNm = offsetNm,
                MagneticHeading = magneticHeading,
                AltitudeFt = altitudeFt,
            }
        );

    /// <summary>An aircraft placed on another runway's extended centerline, as <paramref name="placement"/> describes.</summary>
    public static FatFinalHarness Build(FinalPlacement placement)
    {
        TestVnasData.EnsureInitialized();
        int altitudeFt = placement.AltitudeFt;
        var groundData = new TestAirportGroundData();
        AirportGroundLayout? layout = groundData.GetLayout(placement.AirportId);
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway(placement.AirportId, placement.RunwayId));
        (LatLon position, double declination) = Locate(runway, layout, placement.AlongNm, placement.OffsetNm);
        TrueHeading heading = placement.MagneticHeading is { } assigned ? new MagneticHeading(assigned).ToTrue(declination) : runway.TrueHeading;
        double magneticHeading = placement.MagneticHeading ?? (((runway.TrueHeading.Degrees - declination) % 360.0) + 360.0) % 360.0;
        var aircraft = new AircraftState
        {
            Callsign = Callsign,
            AircraftType = "B738",
            Position = position,
            TrueHeading = heading,
            TrueTrack = heading,
            Altitude = altitudeFt,
            IndicatedAirspeed = 200,
            IsOnGround = false,
            Declination = declination,
            DeclinationCachePosition = position,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = placement.AirportId,
                Destination = placement.AirportId,
                FlightRules = "IFR",
                Altitude = PlannedAltitude.Ifr(altitudeFt),
            },
            Phases = new PhaseList(),
        };
        aircraft.Ground.Layout = layout;
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        engine.World.AddAircraft(aircraft);
        engine.Scenario = new SimScenarioState
        {
            ScenarioId = "fat-final",
            ScenarioName = "FAT final",
            RngSeed = 42,
            OriginalScenarioJson = "{}",
            PrimaryAirportId = placement.AirportId,
        };
        var harness = new FatFinalHarness
        {
            Engine = engine,
            Aircraft = aircraft,
            Runway = runway,
            Layout = layout,
        };
        engine.WarningEmitted += (callsign, warning) => harness.Warnings.Add(warning);
        Assert.True(engine.SendCommand(Callsign, $"FH {magneticHeading:000}").Success);
        return harness;
    }

    /// <summary>
    /// Moves the aircraft to <paramref name="alongNm"/> out on the centerline and <paramref name="offsetNm"/> to its north-east
    /// side, flying <paramref name="magneticHeading"/> at <paramref name="altitudeFt"/>.
    /// </summary>
    public void Reposition(double alongNm, double offsetNm, double magneticHeading, int altitudeFt)
    {
        (LatLon position, double declination) = Locate(Runway, Layout, alongNm, offsetNm);
        TrueHeading heading = new MagneticHeading(magneticHeading).ToTrue(declination);
        Aircraft.Position = position;
        Aircraft.TrueHeading = heading;
        Aircraft.TrueTrack = heading;
        Aircraft.Altitude = altitudeFt;
        Aircraft.Declination = declination;
        Aircraft.DeclinationCachePosition = position;
        Assert.True(Engine.SendCommand(Callsign, $"FH {magneticHeading:000}").Success);
    }

    public void TickUntil(Func<AircraftState, bool> done, int maxSeconds)
    {
        for (int t = 0; (t < maxSeconds) && !done(Aircraft); t++)
        {
            Engine.TickOneSecond();
        }
    }

    /// <summary>
    /// Ticks until the active approach score holds its glideslope sample at the FAF, at most <paramref name="maxSeconds"/>; returns
    /// whether the aircraft was already inside the FAF on the tick before the sampling tick. A phase reads the position the
    /// tick starts from, so the sampling tick starts inside and the one before it must not.
    /// </summary>
    public bool TickUntilFafSample(int maxSeconds)
    {
        bool insideBeforePreviousTick = false;
        bool insideBeforeTick = false;
        for (int t = 0; (t < maxSeconds) && (Aircraft.ActiveApproachScore?.GlideSlopeDeviationAtFafFt is null); t++)
        {
            insideBeforePreviousTick = insideBeforeTick;
            insideBeforeTick = InsideFaf(Aircraft);
            Engine.TickOneSecond();
        }

        return insideBeforePreviousTick;
    }

    /// <summary>The aircraft's straight-line distance to the runway's landing threshold.</summary>
    public double DistanceToThresholdNm() => GeoMath.DistanceNm(Aircraft.Position, LandingThreshold.Resolve(Runway, Layout));

    public bool InsideFaf(AircraftState aircraft) => FinalApproachFix.IsInsidePublishedFaf(aircraft, Runway, Layout);

    private static (LatLon Position, double Declination) Locate(RunwayInfo runway, AirportGroundLayout? layout, double alongNm, double offsetNm)
    {
        LatLon threshold = LandingThreshold.Resolve(runway, layout);
        LatLon onLine = GeoMath.ProjectPoint(threshold, new TrueHeading(runway.TrueHeading.Degrees + 180.0), alongNm);
        LatLon position = GeoMath.ProjectPoint(onLine, new TrueHeading(runway.TrueHeading.Degrees + 90.0), offsetNm);
        return (position, MagneticDeclination.GetDeclination(position, MagneticDeclination.EvaluationDateUtc));
    }
}

/// <summary>Where <see cref="FatFinalHarness.Build(FinalPlacement)"/> puts its aircraft: KFAT 29R unless another runway is named.</summary>
internal sealed record FinalPlacement
{
    public string AirportId { get; init; } = "FAT";
    public string RunwayId { get; init; } = "29R";
    public required double AlongNm { get; init; }
    public required double OffsetNm { get; init; }

    /// <summary>The heading the aircraft flies (magnetic); null flies the runway's heading.</summary>
    public double? MagneticHeading { get; init; }
    public required int AltitudeFt { get; init; }
}
