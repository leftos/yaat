using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using static Yaat.Sim.Tests.Helpers.FollowTestHelpers;

namespace Yaat.Sim.Tests.Phases.Approach;

/// <summary>
/// <see cref="FinalApproachFix.IsInside"/>: the inside-the-final-approach-fix test the dispatcher's cross-runway
/// FOLLOW refusal reads, extracted into a shared helper. An aircraft is inside the final approach fix when it is
/// established on the final — out on the approach side of the landing threshold (<see cref="AirborneFollowHelper.AlongFinalNm"/>
/// at or beyond zero) and within <see cref="AirborneFollowHelper.OnFinalMaxCrossTrackNm"/> of the extended
/// centerline — and no further out than <see cref="ApproachGateDatabase.InsideFafLimitNm"/> (7110.65 §5-7-1.b.4).
///
/// The published FAF cases scope the real CIFP with <see cref="ApproachGateDatabase.ScopedOverride"/>: 02A 08's FAF (IVIJI)
/// is inside five miles and becomes the limit, KSFO 28L's (DUYET) is beyond them and the ceiling holds. No test initializes the
/// process-wide table, so an unscoped read — every other case here, on KOAK 28R, which has no published FAF — is the 5 NM ceiling.
/// </summary>
public class FinalApproachFixTests
{
    /// <summary>How far past the limit the outside cases sit.</summary>
    private const double LimitOffsetNm = 1.0;

    public FinalApproachFixTests()
    {
        TestVnasData.EnsureInitialized();
    }

    /// <summary>KOAK 28R: a real runway from navdata, the one the cross-runway FOLLOW tests use.</summary>
    private static RunwayInfo Runway =>
        NavigationDatabase.Instance.GetRunway("KOAK", "28R") ?? throw new InvalidOperationException("KOAK 28R missing from navdata");

    /// <summary>02A 08, the first runway in the scoped CIFP's table whose published FAF is inside 4.5 nm.</summary>
    private const string InsideFiveAirport = "02A";
    private const string InsideFiveRunwayId = "08";
    private const string InsideFiveFafName = "IVIJI";
    private const double InsideFiveFafNm = 4.231;

    private static RunwayInfo InsideFiveRunway() =>
        NavigationDatabase.Instance.GetRunway(InsideFiveAirport, InsideFiveRunwayId)
        ?? throw new InvalidOperationException($"{InsideFiveAirport} {InsideFiveRunwayId} missing from navdata");

    /// <summary>
    /// 02A 08's published FAF distance from the scoped table, asserted inside the five-mile ceiling and pinned to the committed value.
    /// </summary>
    private static double PublishedFafInsideFiveNm()
    {
        double? fafNm = ApproachGateDatabase.GetFafDistanceNm(InsideFiveAirport, InsideFiveRunwayId, thresholdDisplacementNm: 0);
        Assert.NotNull(fafNm);
        Assert.Equal(InsideFiveFafNm, fafNm.Value, precision: 2);
        Assert.True(
            fafNm < ApproachGateDatabase.InsideFafCeilingNm,
            $"{InsideFiveAirport} {InsideFiveRunwayId} published FAF is {fafNm:F2} nm, not inside five"
        );
        return fafNm.Value;
    }

    /// <summary><paramref name="runway"/>'s inside-the-FAF limit: its published FAF distance bounded by the 5 NM ceiling.</summary>
    private static double LimitNm(RunwayInfo runway) =>
        ApproachGateDatabase.InsideFafLimitNm(ApproachGateDatabase.GetFafDistanceNm(runway.AirportId, runway.Designator, thresholdDisplacementNm: 0));

    /// <summary>A point <paramref name="pastNm"/> past the landing threshold, along the landing direction.</summary>
    private static LatLon PastThreshold(RunwayInfo runway, double pastNm) =>
        GeoMath.ProjectPoint(new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude), runway.TrueHeading, pastNm);

    private static AircraftState AircraftAt(LatLon position, RunwayInfo runway) =>
        new()
        {
            Callsign = "TEST1",
            AircraftType = "C172",
            Position = position,
            TrueHeading = runway.TrueHeading,
            TrueTrack = runway.TrueHeading,
            Altitude = 900,
            IndicatedAirspeed = 90,
            IsOnGround = false,
        };

    [Fact]
    public void IsInside_OnFinalInsideTheLimit_IsTrue()
    {
        RunwayInfo runway = Runway;

        Assert.True(FinalApproachFix.IsInside(AircraftAt(OffFinal(runway, 2.0, 0), runway), runway, layout: null));
    }

    [Fact]
    public void IsInside_OnFinalBeyondTheLimit_IsFalse()
    {
        RunwayInfo runway = Runway;
        double beyondNm = LimitNm(runway) + LimitOffsetNm;

        Assert.False(FinalApproachFix.IsInside(AircraftAt(OffFinal(runway, beyondNm, 0), runway), runway, layout: null));
    }

    /// <summary>
    /// With the real CIFP scoped in, KSFO 28L's FAF (DUYET) is beyond five miles: half a mile inside it the published-FAF test
    /// reads inside while the capped test reads outside.
    /// </summary>
    [Fact]
    public void IsInsidePublishedFaf_BetweenFiveMilesAndThePublishedFaf_IsTrueWhereIsInsideIsFalse()
    {
        using IDisposable _ = ApproachGateDatabase.ScopedOverride(Simulation.ApproachPublishedFafTests.Cifp.Value);
        RunwayInfo runway = Simulation.ApproachPublishedFafTests.Sfo28L();
        double alongNm = Simulation.ApproachPublishedFafTests.PublishedFafNm() - 0.5;
        AircraftState aircraft = AircraftAt(OffFinal(runway, alongNm, 0), runway);

        Assert.True(FinalApproachFix.IsInsidePublishedFaf(aircraft, runway, layout: null));
        Assert.False(FinalApproachFix.IsInside(aircraft, runway, layout: null));
    }

    /// <summary>
    /// With the real CIFP scoped in, 02A 08's published FAF (IVIJI) is inside five miles: the limit is the published distance rather
    /// than the ceiling, so half a mile inside it reads inside and half a mile beyond it — still short of five miles — reads outside.
    /// </summary>
    [Fact]
    public void IsInside_PublishedFafInsideFive_LimitsAtTheFaf()
    {
        using IDisposable _ = ApproachGateDatabase.ScopedOverride(Simulation.ApproachPublishedFafTests.Cifp.Value);
        RunwayInfo runway = InsideFiveRunway();
        Assert.Equal(InsideFiveFafName, Simulation.ApproachPublishedFafTests.Cifp.Value.FafFixes[(InsideFiveAirport, InsideFiveRunwayId)]);
        double publishedFafNm = PublishedFafInsideFiveNm();

        Assert.True(FinalApproachFix.IsInside(AircraftAt(OffFinal(runway, publishedFafNm - 0.5, 0), runway), runway, layout: null));
        Assert.False(FinalApproachFix.IsInside(AircraftAt(OffFinal(runway, publishedFafNm + 0.5, 0), runway), runway, layout: null));
    }

    [Fact]
    public void IsInside_PastTheThreshold_IsFalse()
    {
        RunwayInfo runway = Runway;

        Assert.False(FinalApproachFix.IsInside(AircraftAt(PastThreshold(runway, 0.5), runway), runway, layout: null));
    }

    [Fact]
    public void IsInside_OffTheCenterline_IsFalse()
    {
        RunwayInfo runway = Runway;
        double offCenterlineNm = AirborneFollowHelper.OnFinalMaxCrossTrackNm + 0.5;

        Assert.False(FinalApproachFix.IsInside(AircraftAt(OffFinal(runway, 2.0, offCenterlineNm), runway), runway, layout: null));
    }

    [Fact]
    public void IsInside_NoPublishedFaf_UsesTheFiveMileCeiling()
    {
        RunwayInfo runway = Runway;

        // Precondition: this runway has no published FAF in the loaded procedures, so the limit is the ceiling.
        Assert.Null(ApproachGateDatabase.GetFafDistanceNm(runway.AirportId, runway.Designator, thresholdDisplacementNm: 0));

        Assert.True(FinalApproachFix.IsInside(AircraftAt(OffFinal(runway, 4.0, 0), runway), runway, layout: null));
        Assert.False(FinalApproachFix.IsInside(AircraftAt(OffFinal(runway, 6.0, 0), runway), runway, layout: null));
    }
}
