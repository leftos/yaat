using Xunit;
using Yaat.Sim.Data;

namespace Yaat.Sim.Tests;

/// <summary>
/// The airport counts as in view up to 150° off the nose (AIM 5-4-23.a and 7110.65 7-4-3.a/.f put no bearing limit
/// on seeing the field); inside 1.5 NM horizontal distance the angle test is skipped because the pilot looks down at
/// the field. Wing-bank occlusion and range still apply.
/// </summary>
public class AirportViewLimitTests
{
    // Test-only conspicuity cap so range never gates these geometry cases.
    private const double LargeCap = 25.0;

    // KOAK runway 28R true course, as the other KOAK visual-detection tests use.
    private const double Rwy28RTrue = 284.0;

    private readonly LatLon _field;
    private readonly double _elevation;

    public AirportViewLimitTests()
    {
        TestVnasData.EnsureInitialized();
        (double lat, double lon) = NavigationDatabase.Instance.GetFixPosition("KOAK") ?? throw new InvalidOperationException("KOAK missing");
        _field = new LatLon(lat, lon);
        _elevation = NavigationDatabase.Instance.GetAirportElevation("KOAK") ?? throw new InvalidOperationException("KOAK has no elevation");
    }

    [Fact]
    public void OverTheField_Level_AcquiresTheField()
    {
        // Just past the ARP on a 28R heading at 2,000 ft AGL: the field is under the aircraft, dead astern by bearing.
        LatLon position = GeoMath.ProjectPoint(_field, new TrueHeading(Rwy28RTrue), 0.3);
        AircraftState ac = MakeAircraft(position, Rwy28RTrue, _elevation + 2000);

        VisualAcquisitionResult plain = Acquire(ac, bankDeg: 0.0);
        VisualAcquisitionResult forRunway = VisualDetection.TryAcquireAirportForRunway(
            ac,
            _field.Lat,
            _field.Lon,
            _elevation,
            null,
            10.0,
            new TrueHeading(Rwy28RTrue),
            0.0,
            LargeCap
        );

        Assert.True(plain.Acquired, $"plain judge: {plain.Reason}");
        Assert.True(forRunway.Acquired, $"runway judge: {forRunway.Reason}");
    }

    [Fact]
    public void AbeamAtTwoMiles_FieldNinetyOffTheNose_AcquiresTheField()
    {
        // 2 NM south of the field heading west: the field is 90° right of the nose.
        LatLon position = GeoMath.ProjectPoint(_field, new TrueHeading(180.0), 2.0);
        AircraftState ac = MakeAircraft(position, 270.0, _elevation + 2000);

        VisualAcquisitionResult result = Acquire(ac, bankDeg: 0.0);

        Assert.True(result.Acquired, $"reason: {result.Reason}");
    }

    [Fact]
    public void FieldDeadAsternAtSixMiles_NotAcquired_AirportBehind()
    {
        LatLon position = GeoMath.ProjectPoint(_field, new TrueHeading(0.0), 6.0);
        AircraftState ac = MakeAircraft(position, 0.0, _elevation + 3000);

        VisualAcquisitionResult result = Acquire(ac, bankDeg: 0.0);

        Assert.False(result.Acquired);
        Assert.Equal(VisualAcquisitionFailure.AirportBehind, result.Reason);
    }

    [Fact]
    public void FieldDeadAsternJustInsideCloseIn_Acquired_ByBothJudges()
    {
        // 1.4 NM north of the field heading north: the field is dead astern, inside the 1.5 NM close-in distance.
        AircraftState ac = MakeAircraft(GeoMath.ProjectPoint(_field, new TrueHeading(0.0), 1.4), 0.0, _elevation + 2000);

        VisualAcquisitionResult plain = Acquire(ac, bankDeg: 0.0);
        VisualAcquisitionResult forRunway = AcquireForRunway(ac);

        Assert.True(plain.Acquired, $"plain judge: {plain.Reason}");
        Assert.True(forRunway.Acquired, $"runway judge: {forRunway.Reason}");
    }

    [Fact]
    public void FieldDeadAsternJustOutsideCloseIn_NotAcquired_AirportBehind_ByBothJudges()
    {
        // 1.6 NM north of the field heading north: the field is dead astern, outside the 1.5 NM close-in distance.
        AircraftState ac = MakeAircraft(GeoMath.ProjectPoint(_field, new TrueHeading(0.0), 1.6), 0.0, _elevation + 2000);

        VisualAcquisitionResult plain = Acquire(ac, bankDeg: 0.0);
        VisualAcquisitionResult forRunway = AcquireForRunway(ac);

        Assert.Equal(VisualAcquisitionFailure.AirportBehind, plain.Reason);
        Assert.Equal(VisualAcquisitionFailure.AirportBehind, forRunway.Reason);
    }

    [Fact]
    public void WingsLevel_FieldAt140OffTheNoseAtFiveMiles_AcquiresTheField()
    {
        // 5 NM north of the field heading 040: the field bears 180, 140° right of the nose.
        LatLon position = GeoMath.ProjectPoint(_field, new TrueHeading(0.0), 5.0);
        AircraftState ac = MakeAircraft(position, 40.0, _elevation + 3000);

        VisualAcquisitionResult result = Acquire(ac, bankDeg: 0.0);

        Assert.True(result.Acquired, $"reason: {result.Reason}");
    }

    [Fact]
    public void CloseInAtOneMile_BankedAwayFromTheField_OccludedByBank()
    {
        // 1 NM west of the field heading north: the field is 90° right; a 30° left bank raises the right wing over it.
        LatLon position = GeoMath.ProjectPoint(_field, new TrueHeading(270.0), 1.0);
        AircraftState ac = MakeAircraft(position, 0.0, _elevation + 1500);

        VisualAcquisitionResult result = Acquire(ac, bankDeg: -30.0);

        Assert.False(result.Acquired);
        Assert.Equal(VisualAcquisitionFailure.OccludedByBank, result.Reason);
    }

    private VisualAcquisitionResult AcquireForRunway(AircraftState ac) =>
        VisualDetection.TryAcquireAirportForRunway(ac, _field.Lat, _field.Lon, _elevation, null, 10.0, new TrueHeading(Rwy28RTrue), 0.0, LargeCap);

    private VisualAcquisitionResult Acquire(AircraftState ac, double bankDeg) =>
        VisualDetection.TryAcquireAirport(ac, _field.Lat, _field.Lon, _elevation, null, 10.0, bankDeg, LargeCap);

    private static AircraftState MakeAircraft(LatLon position, double heading, double altitude) =>
        new()
        {
            Callsign = "TST100",
            AircraftType = "B738",
            Position = position,
            TrueHeading = new TrueHeading(heading),
            TrueTrack = new TrueHeading(heading),
            Altitude = altitude,
            IndicatedAirspeed = 250,
        };
}
