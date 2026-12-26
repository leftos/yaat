using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// Reaching the procedure turn's distance cap while still on the outbound radial turns the aircraft toward the barb
/// (manoeuvring) side and rolls it out on <see cref="ProcedureTurnPhase"/>'s turn-back heading. AIM 5-4-9.a.1 leaves the
/// point and rate of the turn to the pilot inside the charted distance, but keeps the whole reversal on the side the
/// barbed arrow marks: the turn goes the same way as the turn onto the 45° leg, about 225° in one continuous turn, where
/// the 180° in OneEightyTurnDirection would cross to the non-manoeuvring side and roll out diverging from the inbound
/// course. The cap on the 45° leg and the timer expiry keep their 180° in OneEightyTurnDirection.
///
/// The KCCR X19R turn at KTLIN (inbound 198.0°T, PT heading 062.8°T, left turn back) starts at heading 018.0°T and turns
/// right to 242.8°T, turning right about 225° through the barb side.
/// </summary>
public class ProcedureTurnOutboundCapTests
{
    private const double TickSeconds = 1.0;
    private const int MaxPhaseSeconds = 600;
    private const double RolloutToleranceDeg = 5.0;
    private const double BackwardsTurnToleranceDeg = 1.0;
    private const double TurnSumToleranceDeg = 10.0;
    private const double CaptureOvershootNm = 0.05;
    private const double PtLegProbeNm = 2.0;

    public ProcedureTurnOutboundCapTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void DistanceCapOnOutboundRadial_TurnsTowardTheBarbSide_AndCompletesInbound()
    {
        ProcedureTurnPhase built = BuildKccrX19RPt();
        double outboundHeadingDeg = built.InboundCourseDeg + 180.0;
        double rolloutHeadingDeg = built.PtOutboundCourseDeg + 180.0;
        TurnDirection barb = Opposite(built.OneEightyTurnDirection);
        double sign = barb == TurnDirection.Right ? 1.0 : -1.0;

        ProcedureTurnPhase pt = RestoreIn(built, ProcedureTurnPhase.PtState.Outbound);
        AircraftState aircraft = MakeAircraft(
            built,
            bearingFromFixDeg: outboundHeadingDeg,
            distanceNm: built.MaxOutboundDistanceNm - ProcedureTurnPhase.TurnRadiusReserveNm + 0.1,
            headingDeg: outboundHeadingDeg
        );
        aircraft.Phases!.Add(pt);
        PhaseContext ctx = MakeContext(aircraft);
        var track = new TurnTrack(built);

        Tick(aircraft, ctx);
        track.Observe(aircraft);

        Assert.Equal(barb, aircraft.Targets.PreferredTurnDirection);
        Assert.NotNull(aircraft.Targets.TargetTrueHeading);
        Assert.Equal(rolloutHeadingDeg, aircraft.Targets.TargetTrueHeading!.Value.Degrees, 3);

        (double turnDeg, int ticks) = FlyUntilRollout(aircraft, ctx, rolloutHeadingDeg, sign, track);
        Assert.InRange(turnDeg, 225.0 - TurnSumToleranceDeg, 225.0 + TurnSumToleranceDeg);

        while ((pt.Status != PhaseStatus.Completed) && (ticks < MaxPhaseSeconds))
        {
            Tick(aircraft, ctx);
            track.Observe(aircraft);
            ticks++;
        }

        Assert.Equal(PhaseStatus.Completed, pt.Status);
        Assert.True(
            track.MaxDistanceFromFixNm <= built.MaxOutboundDistanceNm,
            $"reached {track.MaxDistanceFromFixNm:F2} nm from {built.FixName}, past the {built.MaxOutboundDistanceNm:F1} nm cap"
        );
        Assert.True(
            track.WorstBarbSideXteNm >= -CaptureOvershootNm,
            $"crossed {Math.Abs(track.WorstBarbSideXteNm):F2} nm to the non-barb side of the inbound course "
                + $"(allowed {CaptureOvershootNm:F2} nm)"
        );
    }

    [Fact]
    public void DistanceCapOnPtOutboundLeg_KeepsTheOneEightyTurnDirection()
    {
        ProcedureTurnPhase built = BuildKccrX19RPt();
        double rolloutHeadingDeg = built.PtOutboundCourseDeg + 180.0;
        double sign = built.OneEightyTurnDirection == TurnDirection.Right ? 1.0 : -1.0;

        ProcedureTurnPhase pt = RestoreIn(built, ProcedureTurnPhase.PtState.PtOutbound);
        AircraftState aircraft = MakeAircraft(
            built,
            bearingFromFixDeg: built.PtOutboundCourseDeg,
            distanceNm: built.MaxOutboundDistanceNm - ProcedureTurnPhase.TurnRadiusReserveNm + 0.1,
            headingDeg: built.PtOutboundCourseDeg
        );
        aircraft.Phases!.Add(pt);
        PhaseContext ctx = MakeContext(aircraft);

        Tick(aircraft, ctx);

        Assert.Equal(built.OneEightyTurnDirection, aircraft.Targets.PreferredTurnDirection);
        Assert.NotNull(aircraft.Targets.TargetTrueHeading);
        Assert.Equal(rolloutHeadingDeg, aircraft.Targets.TargetTrueHeading!.Value.Degrees, 3);

        (double turnDeg, _) = FlyUntilRollout(aircraft, ctx, rolloutHeadingDeg, sign, new TurnTrack(built));
        Assert.InRange(turnDeg, 180.0 - TurnSumToleranceDeg, 180.0 + TurnSumToleranceDeg);
    }

    /// <summary>
    /// Ticks until the aircraft's heading is within <see cref="RolloutToleranceDeg"/> of <paramref name="rolloutHeadingDeg"/>,
    /// summing the signed heading change in the direction <paramref name="sign"/> names; fails on any tick that turns the
    /// other way. Returns the summed turn magnitude and the ticks taken. Records each tick's geometry in
    /// <paramref name="track"/>.
    /// </summary>
    private static (double TurnDeg, int Ticks) FlyUntilRollout(
        AircraftState aircraft,
        PhaseContext ctx,
        double rolloutHeadingDeg,
        double sign,
        TurnTrack track
    )
    {
        double sumDeg = 0;
        for (int ticks = 1; ticks <= MaxPhaseSeconds; ticks++)
        {
            double beforeDeg = aircraft.TrueHeading.Degrees;
            Tick(aircraft, ctx);
            track.Observe(aircraft);
            double deltaDeg = SignedDelta(beforeDeg, aircraft.TrueHeading.Degrees);
            Assert.True(
                (deltaDeg * sign) >= -BackwardsTurnToleranceDeg,
                $"tick {ticks}: turned {deltaDeg:F2}° away from the turn side (heading {aircraft.TrueHeading.Degrees:F1}°T)"
            );
            sumDeg += deltaDeg;

            if (Math.Abs(SignedDelta(aircraft.TrueHeading.Degrees, rolloutHeadingDeg)) <= RolloutToleranceDeg)
            {
                return (sumDeg * sign, ticks);
            }
        }

        Assert.Fail($"never rolled out within {RolloutToleranceDeg}° of {rolloutHeadingDeg:F1}°T (heading {aircraft.TrueHeading.Degrees:F1}°T)");
        return default;
    }

    /// <summary>
    /// Per-tick geometry of the reversal: the farthest the aircraft got from the fix, and its signed cross-track from the
    /// inbound course measured positive toward the barb (manoeuvring) side. That side is the one the 45° PT leg lies on, so
    /// the sign comes from the phase's own geometry rather than a literal.
    /// </summary>
    private sealed class TurnTrack
    {
        private readonly LatLon _fix;
        private readonly TrueHeading _inboundCourse;
        private readonly double _barbSideSign;

        public TurnTrack(ProcedureTurnPhase pt)
        {
            _fix = new LatLon(pt.FixLat, pt.FixLon);
            _inboundCourse = new TrueHeading(pt.InboundCourseDeg);
            LatLon ptLegPoint = GeoMath.ProjectPoint(_fix, new TrueHeading(pt.PtOutboundCourseDeg), PtLegProbeNm);
            _barbSideSign = Math.Sign(GeoMath.SignedCrossTrackDistanceNm(ptLegPoint, _fix, _inboundCourse));
        }

        public double MaxDistanceFromFixNm { get; private set; }

        /// <summary>The smallest signed cross-track on the barb side; negative means past the inbound course on the other side.</summary>
        public double WorstBarbSideXteNm { get; private set; } = double.MaxValue;

        public void Observe(AircraftState aircraft)
        {
            MaxDistanceFromFixNm = Math.Max(MaxDistanceFromFixNm, GeoMath.DistanceNm(aircraft.Position, _fix));
            double xteNm = GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, _fix, _inboundCourse);
            WorstBarbSideXteNm = Math.Min(WorstBarbSideXteNm, xteNm * _barbSideSign);
        }
    }

    private static void Tick(AircraftState aircraft, PhaseContext ctx)
    {
        PhaseRunner.Tick(aircraft, ctx);
        FlightPhysics.Update(aircraft, TickSeconds);
    }

    private static ProcedureTurnPhase BuildKccrX19RPt()
    {
        NavigationDatabase navDb = Assert.IsType<NavigationDatabase>(TestVnasData.NavigationDb);
        NavigationDatabase.SetInstance(navDb);
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(navDb.GetApproach("KCCR", "X19R"));
        CifpLeg piLeg = Assert.IsType<CifpLeg>(procedure.ProcedureTurnLeg);
        RunwayInfo runway = Assert.IsType<RunwayInfo>(navDb.GetRunway("KCCR", "19R"));
        TrueHeading finalCourse = FinalApproachCourseExtractor.Extract(procedure, runway, navDb).Course;
        ProcedureTurnPhase? pt = ApproachCommandHandler.BuildProcedureTurnPhase(piLeg, procedure, leadTransition: null, "KCCR", finalCourse);
        return Assert.IsType<ProcedureTurnPhase>(pt);
    }

    /// <summary>
    /// The snapshot round trip into a running state: the phase restored <see cref="PhaseStatus.Active"/>, as a snapshot taken
    /// mid-manoeuvre has it, so no second <c>OnStart</c> re-adds the fix route the outbound leg no longer flies.
    /// </summary>
    private static ProcedureTurnPhase RestoreIn(ProcedureTurnPhase built, ProcedureTurnPhase.PtState state)
    {
        var dto = new ProcedureTurnPhaseDto
        {
            Status = (int)PhaseStatus.Active,
            ElapsedSeconds = 0,
            FixName = built.FixName,
            FixLat = built.FixLat,
            FixLon = built.FixLon,
            InboundCourseDeg = built.InboundCourseDeg,
            PtOutboundCourseDeg = built.PtOutboundCourseDeg,
            MaxOutboundDistanceNm = built.MaxOutboundDistanceNm,
            OneEightyTurnDirection = (int)built.OneEightyTurnDirection,
            MinAltitudeFt = built.MinAltitudeFt,
            EntryAltitudeFt = built.EntryAltitudeFt,
            State = (int)state,
            PtOutboundTimerSeconds = 0,
        };
        return ProcedureTurnPhase.FromSnapshot(dto);
    }

    private static AircraftState MakeAircraft(ProcedureTurnPhase pt, double bearingFromFixDeg, double distanceNm, double headingDeg)
    {
        var fix = new LatLon(pt.FixLat, pt.FixLon);
        LatLon position = GeoMath.ProjectPoint(fix, new TrueHeading(bearingFromFixDeg), distanceNm);
        return new AircraftState
        {
            Callsign = "SWA5131",
            AircraftType = "B738",
            TrueHeading = new TrueHeading(headingDeg),
            TrueTrack = new TrueHeading(headingDeg),
            Position = position,
            Altitude = pt.MinAltitudeFt,
            IndicatedAirspeed = 180,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan { Destination = "KCCR", Route = "" },
            Procedure = new AircraftProcedure(),
            Phases = new PhaseList(),
        };
    }

    private static PhaseContext MakeContext(AircraftState aircraft) =>
        new()
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = aircraft,
            Targets = aircraft.Targets,
            Category = AircraftCategory.Jet,
            DeltaSeconds = TickSeconds,
            FieldElevation = 26,
            Logger = NullLogger.Instance,
        };

    private static TurnDirection Opposite(TurnDirection direction) => direction == TurnDirection.Left ? TurnDirection.Right : TurnDirection.Left;

    private static double SignedDelta(double fromDeg, double toDeg) => ((((toDeg - fromDeg + 180.0) % 360.0) + 360.0) % 360.0) - 180.0;
}
