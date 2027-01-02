using System.Reflection;
using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Phases;

/// <summary>
/// Unit tests for the broader phase-acceptance audit (follow-up to the CTO/CM
/// fix). Altitude- and speed-class commands should not cancel airborne phases
/// whose primary responsibility is heading or following another aircraft —
/// they're additive adjustments to the current target.
/// </summary>
public class PhaseAcceptanceAuditTests
{
    public static TheoryData<CanonicalCommandType> SpeedFamily =>
        [
            CanonicalCommandType.Speed,
            CanonicalCommandType.Mach,
            CanonicalCommandType.ReduceToFinalApproachSpeed,
            CanonicalCommandType.ResumeNormalSpeed,
            CanonicalCommandType.ResumePublishedSpeed,
            CanonicalCommandType.DeleteSpeedRestrictions,
        ];

    public static TheoryData<CanonicalCommandType> AltitudeFamily =>
        [CanonicalCommandType.ClimbMaintain, CanonicalCommandType.DescendMaintain, CanonicalCommandType.PresentAltitude];

    private static readonly CanonicalCommandType[] AdditiveAirborneTypes =
    [
        CanonicalCommandType.ClimbMaintain,
        CanonicalCommandType.DescendMaintain,
        CanonicalCommandType.PresentAltitude,
        CanonicalCommandType.Speed,
        CanonicalCommandType.Mach,
        CanonicalCommandType.ReduceToFinalApproachSpeed,
        CanonicalCommandType.ResumeNormalSpeed,
        CanonicalCommandType.ResumePublishedSpeed,
        CanonicalCommandType.DeleteSpeedRestrictions,
        CanonicalCommandType.ForceSpeed,
    ];

    public static TheoryData<CanonicalCommandType> AdditiveAirborneFamily => [.. AdditiveAirborneTypes];

    /// <summary>
    /// <see cref="AdditiveAirborneFamily"/> less PA, which the takeoff phase refuses as unable below 400 ft AGL (YAAT-3483).
    /// </summary>
    public static TheoryData<CanonicalCommandType> TakeoffAirborneAdditiveFamily =>
        [.. AdditiveAirborneTypes.Where(cmd => cmd != CanonicalCommandType.PresentAltitude)];

    [Theory]
    [MemberData(nameof(AdditiveAirborneFamily))]
    public void InitialClimbPhase_AdditiveCommands_Allowed(CanonicalCommandType cmd)
    {
        var phase = new InitialClimbPhase();
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(cmd));
    }

    /// <summary>
    /// InitialClimb accepts lateral instructions (heading + direct-to families)
    /// additively as well. The CTO-assigned climb-to altitude continues to drive
    /// the phase; the controller's lateral instruction takes effect immediately
    /// just as a real pilot would expect during the initial climb after takeoff.
    /// </summary>
    [Theory]
    [InlineData(CanonicalCommandType.FlyHeading)]
    [InlineData(CanonicalCommandType.TurnLeft)]
    [InlineData(CanonicalCommandType.TurnRight)]
    [InlineData(CanonicalCommandType.RelativeLeft)]
    [InlineData(CanonicalCommandType.RelativeRight)]
    [InlineData(CanonicalCommandType.FlyPresentHeading)]
    [InlineData(CanonicalCommandType.ForceHeading)]
    [InlineData(CanonicalCommandType.DirectTo)]
    [InlineData(CanonicalCommandType.AppendDirectTo)]
    [InlineData(CanonicalCommandType.TurnLeftDirectTo)]
    [InlineData(CanonicalCommandType.TurnRightDirectTo)]
    [InlineData(CanonicalCommandType.ForceDirectTo)]
    [InlineData(CanonicalCommandType.AppendForceDirectTo)]
    public void InitialClimbPhase_LateralCommands_Allowed(CanonicalCommandType cmd)
    {
        var phase = new InitialClimbPhase();
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(cmd));
    }

    /// <summary>
    /// TakeoffPhase has two acceptance regimes (ground roll vs airborne). The
    /// airborne path must accept speed-class commands without clearing — same
    /// rationale as InitialClimbPhase. Use FromSnapshot to construct the phase
    /// directly in the airborne state since <c>_airborne</c> is private.
    /// </summary>
    [Theory]
    [MemberData(nameof(TakeoffAirborneAdditiveFamily))]
    public void TakeoffPhase_Airborne_AdditiveCommands_Allowed(CanonicalCommandType cmd)
    {
        var dto = new TakeoffPhaseDto
        {
            Status = (int)PhaseStatus.Active,
            ElapsedSeconds = 30,
            Airborne = true,
            FieldElevation = 0,
            RunwayHeadingDeg = 280,
            ThresholdLat = 0,
            ThresholdLon = 0,
        };
        var phase = TakeoffPhase.FromSnapshot(dto);
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(cmd));
    }

    [Fact]
    public void TakeoffPhase_GroundRoll_SpeedCommandsRejected()
    {
        var dto = new TakeoffPhaseDto
        {
            Status = (int)PhaseStatus.Active,
            ElapsedSeconds = 5,
            Airborne = false,
            FieldElevation = 0,
            RunwayHeadingDeg = 280,
            ThresholdLat = 0,
            ThresholdLon = 0,
        };
        var phase = TakeoffPhase.FromSnapshot(dto);
        CommandAcceptance acceptance = phase.CanAcceptCommand(CanonicalCommandType.Speed);
        Assert.True(acceptance.IsRejected, "Speed should be rejected during takeoff roll");
    }

    private static TakeoffPhase TakeoffWith(DepartureInstructionDto? departure, bool airborne) =>
        TakeoffPhase.FromSnapshot(
            new TakeoffPhaseDto
            {
                Status = (int)PhaseStatus.Active,
                ElapsedSeconds = 30,
                Airborne = airborne,
                FieldElevation = 0,
                RunwayHeadingDeg = 280,
                ThresholdLat = 0,
                ThresholdLon = 0,
                Departure = departure,
            }
        );

    private static ClosedTrafficDepartureDto RightClosedTraffic() => new() { Direction = (int)PatternDirection.Right };

    /// <summary>
    /// An airborne closed-traffic climb is not cleared by FOLLOW: off its pattern runway it is the circuit's upwind and FOLLOW
    /// only sets the lead; off another runway the dispatcher clears the chain itself when it installs the follow. Either way the
    /// phase must not be cleared before the dispatcher's refusals run.
    /// </summary>
    [Fact]
    public void TakeoffPhase_AirborneClosedTrafficClimb_FollowAllowed() =>
        Assert.Equal(CommandAcceptance.Allowed, TakeoffWith(RightClosedTraffic(), airborne: true).CanAcceptCommand(CanonicalCommandType.Follow));

    /// <summary>Any other departure climb — runway heading, or no departure instruction — keeps ClearsPhase.</summary>
    [Fact]
    public void TakeoffPhase_AirborneOtherDepartureClimb_FollowClearsPhase()
    {
        Assert.Equal(
            CommandAcceptance.ClearsPhase,
            TakeoffWith(new RunwayHeadingDepartureDto(), airborne: true).CanAcceptCommand(CanonicalCommandType.Follow)
        );
        Assert.Equal(CommandAcceptance.ClearsPhase, TakeoffWith(departure: null, airborne: true).CanAcceptCommand(CanonicalCommandType.Follow));
    }

    [Fact]
    public void TakeoffPhase_GroundRoll_FollowRejected() =>
        Assert.True(TakeoffWith(RightClosedTraffic(), airborne: false).CanAcceptCommand(CanonicalCommandType.Follow).IsRejected);

    /// <summary>
    /// The pursuit a climb holds pending for a lead with no runway survives the phase snapshot while armed, and a null field —
    /// what an absent field in an older snapshot deserializes to — reads as not armed: the clean default, needing no migration.
    /// </summary>
    [Fact]
    public void TakeoffPhase_PendingRunwaylessPursuit_RoundTrips()
    {
        TakeoffPhase phase = TakeoffWith(RightClosedTraffic(), airborne: true);
        Assert.False(phase.PursuesRunwaylessLeadAfterClimb);

        TakeoffPhaseDto unarmed = Assert.IsType<TakeoffPhaseDto>(phase.ToSnapshot());
        Assert.Null(unarmed.PursuesRunwaylessLeadAfterClimb);
        Assert.False(TakeoffPhase.FromSnapshot(unarmed).PursuesRunwaylessLeadAfterClimb);

        phase.PursuesRunwaylessLeadAfterClimb = true;
        TakeoffPhaseDto armed = Assert.IsType<TakeoffPhaseDto>(phase.ToSnapshot());
        Assert.True(armed.PursuesRunwaylessLeadAfterClimb);
        Assert.True(TakeoffPhase.FromSnapshot(armed).PursuesRunwaylessLeadAfterClimb);
    }

    [Theory]
    [MemberData(nameof(AdditiveAirborneFamily))]
    public void GoAroundPhase_AdditiveCommands_Allowed(CanonicalCommandType cmd)
    {
        var phase = new GoAroundPhase();
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(cmd));
    }

    /// <summary>
    /// FOLLOW keeps a go-around: re-entering the pattern it only sets the lead; on the missed approach the dispatcher refuses an
    /// IFR follower or re-sequences a VFR one in place, so neither may be cleared before the refusals run.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GoAroundPhase_Follow_Allowed(bool reenterPattern) =>
        Assert.Equal(CommandAcceptance.Allowed, new GoAroundPhase { ReenterPattern = reenterPattern }.CanAcceptCommand(CanonicalCommandType.Follow));

    /// <inheritdoc cref="TakeoffPhase_PendingRunwaylessPursuit_RoundTrips"/>
    [Fact]
    public void GoAroundPhase_PendingRunwaylessPursuit_RoundTrips()
    {
        var phase = new GoAroundPhase { ReenterPattern = true };
        Assert.False(phase.PursuesRunwaylessLeadAfterClimb);

        GoAroundPhaseDto unarmed = Assert.IsType<GoAroundPhaseDto>(phase.ToSnapshot());
        Assert.Null(unarmed.PursuesRunwaylessLeadAfterClimb);
        Assert.False(GoAroundPhase.FromSnapshot(unarmed).PursuesRunwaylessLeadAfterClimb);

        phase.PursuesRunwaylessLeadAfterClimb = true;
        GoAroundPhaseDto armed = Assert.IsType<GoAroundPhaseDto>(phase.ToSnapshot());
        Assert.True(armed.PursuesRunwaylessLeadAfterClimb);
        Assert.True(GoAroundPhase.FromSnapshot(armed).PursuesRunwaylessLeadAfterClimb);
    }

    /// <summary>
    /// A pursuit snapshot written before the departure-leg hold existed carries no gate key at all: it must deserialize with no
    /// hold, so an older recording's pursuit flies exactly as it always did.
    /// </summary>
    [Fact]
    public void VfrFollowPhaseDto_WithoutClimbOutGateKey_ReadsAsNoHold()
    {
        const string json = """{"Status":1,"ElapsedSeconds":2,"TargetCallsign":"LEAD123"}""";

        VfrFollowPhaseDto? dto = JsonSerializer.Deserialize<VfrFollowPhaseDto>(json, RecordingJsonOptions.Default);

        Assert.NotNull(dto);
        Assert.Null(dto.ClimbOutGate);
        Assert.Null(VfrFollowPhase.FromSnapshot(dto).ClimbOutGate);
    }

    [Theory]
    [MemberData(nameof(AdditiveAirborneFamily))]
    public void VfrFollowPhase_AdditiveCommands_Allowed(CanonicalCommandType cmd)
    {
        var phase = new VfrFollowPhase("LEAD123", patternReturn: null);
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(cmd));
    }

    [Theory]
    [InlineData(CanonicalCommandType.FlyHeading)]
    [InlineData(CanonicalCommandType.TurnRight)]
    [InlineData(CanonicalCommandType.DirectTo)]
    public void VfrFollowPhase_HeadingNavCommands_ClearPhase(CanonicalCommandType cmd)
    {
        var phase = new VfrFollowPhase("LEAD123", patternReturn: null);
        Assert.Equal(CommandAcceptance.ClearsPhase, phase.CanAcceptCommand(cmd));
    }

    [Fact]
    public void VfrFollowPhase_FollowStillAllowed()
    {
        var phase = new VfrFollowPhase("LEAD123", patternReturn: null);
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.Follow));
    }

    /// <summary>
    /// FinalApproachPhase accepts speed-class commands additively only when the
    /// aircraft is outside 5 nm from the threshold. Inside that gate the
    /// aircraft is committed to the final approach speed and the controller
    /// should send GA instead of a speed change.
    /// </summary>
    [Theory]
    [MemberData(nameof(SpeedFamily))]
    public void FinalApproachPhase_SpeedFamily_AllowedOutsideFiveNm(CanonicalCommandType cmd)
    {
        var phase = new FinalApproachPhase { DistanceToThresholdNm = 8.0 };
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(cmd));
    }

    /// <summary>
    /// Inside the 5 nm gate a speed-class command (RFAS, SPD, RNS, DSR, Mach) must be
    /// <em>rejected</em> with a pilot "unable" — NOT clear the phase. The aircraft is
    /// committed to its stabilized final approach speed (§5-7-1.b.4); tearing the
    /// approach down for a speed instruction wiped an established ILS final (SWA4587 on
    /// the OAK ILS 30 lost its approach to a stray RFAS).
    /// </summary>
    [Theory]
    [MemberData(nameof(SpeedFamily))]
    public void FinalApproachPhase_SpeedFamily_RejectedInsideFiveNm(CanonicalCommandType cmd)
    {
        var phase = new FinalApproachPhase { DistanceToThresholdNm = 3.0 };
        CommandAcceptance acceptance = phase.CanAcceptCommand(cmd);
        Assert.True(acceptance.IsRejected, $"{cmd} inside 5 nm should be rejected, not clear the approach");
        Assert.False(acceptance.ClearsThePhase);
    }

    /// <summary>
    /// The 5 nm speed gate survives a snapshot round trip: a final approach phase restored from a snapshot taken inside
    /// 5 nm of the threshold still refuses a speed-class command, and one taken outside it still allows it. Without the
    /// distance on the DTO a restored final reads the <c>double.MaxValue</c> sentinel and would take a speed inside the
    /// gate.
    /// </summary>
    [Theory]
    [InlineData(3.0, true)]
    [InlineData(8.0, false)]
    public void FinalApproachPhase_SnapshotRoundTrip_KeepsTheSpeedGate(double distanceNm, bool rejected)
    {
        var phase = new FinalApproachPhase { DistanceToThresholdNm = distanceNm };

        string json = JsonSerializer.Serialize(phase.ToSnapshot(), RecordingJsonOptions.Default);
        FinalApproachPhaseDto dto = JsonSerializer.Deserialize<FinalApproachPhaseDto>(json, RecordingJsonOptions.Default)!;
        var restored = FinalApproachPhase.FromSnapshot(dto);

        CommandAcceptance acceptance = restored.CanAcceptCommand(CanonicalCommandType.Speed);
        Assert.Equal(rejected, acceptance.IsRejected);
        Assert.False(acceptance.ClearsThePhase);
    }

    /// <summary>
    /// An unticked final approach phase carries the <c>double.MaxValue</c> distance sentinel, and its snapshot writes no
    /// distance at all, so the JSON matches a snapshot taken before the field existed; restoring it hands back the
    /// sentinel the speed gate reads as "unknown".
    /// </summary>
    [Fact]
    public void FinalApproachPhase_UntickedSnapshot_OmitsTheDistanceAndRestoresTheSentinel()
    {
        var phase = new FinalApproachPhase();
        Assert.Equal(double.MaxValue, phase.DistanceToThresholdNm);

        string json = JsonSerializer.Serialize(phase.ToSnapshot(), RecordingJsonOptions.Default);
        Assert.DoesNotContain("DistanceToThresholdNm", json, StringComparison.Ordinal);

        FinalApproachPhaseDto dto = JsonSerializer.Deserialize<FinalApproachPhaseDto>(json, RecordingJsonOptions.Default)!;
        Assert.Null(dto.DistanceToThresholdNm);
        Assert.Equal(double.MaxValue, FinalApproachPhase.FromSnapshot(dto).DistanceToThresholdNm);
    }

    [Fact]
    public void FinalApproachPhase_ClearedToLand_AlwaysAllowed()
    {
        var inside = new FinalApproachPhase { DistanceToThresholdNm = 1.0 };
        var outside = new FinalApproachPhase { DistanceToThresholdNm = 10.0 };

        Assert.Equal(CommandAcceptance.Allowed, inside.CanAcceptCommand(CanonicalCommandType.ClearedToLand));
        Assert.Equal(CommandAcceptance.Allowed, outside.CanAcceptCommand(CanonicalCommandType.ClearedToLand));
        Assert.Equal(CommandAcceptance.Allowed, inside.CanAcceptCommand(CanonicalCommandType.GoAround));
    }

    /// <summary>
    /// SPDN (and SPDN RFAS) is the instructor's forced speed: like SPEEDF it overrides the 5 nm gate, so the final accepts it
    /// at any distance instead of refusing it with the speed family.
    /// </summary>
    [Theory]
    [InlineData(CanonicalCommandType.ForceSpeed)]
    [InlineData(CanonicalCommandType.ForceSpeedFinal)]
    public void FinalApproachPhase_ForcedSpeed_AlwaysAllowed(CanonicalCommandType cmd)
    {
        Assert.Equal(CommandAcceptance.Allowed, new FinalApproachPhase { DistanceToThresholdNm = 1.0 }.CanAcceptCommand(cmd));
        Assert.Equal(CommandAcceptance.Allowed, new FinalApproachPhase { DistanceToThresholdNm = 10.0 }.CanAcceptCommand(cmd));
    }

    /// <summary>
    /// Cancelling the landing clearance or turning it into a touch-and-go, stop-and-go or low approach changes what happens at
    /// the runway, not the approach flown to it: the intercept, the approach's fixes and the final all keep it.
    /// </summary>
    [Theory]
    [InlineData(CanonicalCommandType.CancelLandingClearance)]
    [InlineData(CanonicalCommandType.TouchAndGo)]
    [InlineData(CanonicalCommandType.StopAndGo)]
    [InlineData(CanonicalCommandType.LowApproach)]
    public void ApproachPhases_ClearanceChanges_Allowed(CanonicalCommandType cmd)
    {
        Assert.Equal(CommandAcceptance.Allowed, NewInterceptCourse().CanAcceptCommand(cmd));
        Assert.Equal(CommandAcceptance.Allowed, NewApproachNav().CanAcceptCommand(cmd));
        Assert.Equal(CommandAcceptance.Allowed, new FinalApproachPhase { DistanceToThresholdNm = 1.0 }.CanAcceptCommand(cmd));
    }

    // -----------------------------------------------------------------------------
    // Lateral-maneuver / approach phases: speed and altitude families are additive
    // and must NOT cancel the lateral maneuver. The reported bug was RFAS clearing
    // an R360 (MakeTurnPhase); these phases had drifted speed allow-lists (Speed +
    // Mach but missing RFAS/RNS/DSR).
    // -----------------------------------------------------------------------------

    private static MakeTurnPhase NewMakeTurn() => new() { Direction = TurnDirection.Right, TargetDegrees = 360 };

    private static STurnPhase NewSTurn() => new() { InitialDirection = TurnDirection.Left };

    private static HoldingPatternPhase NewHolding() =>
        new()
        {
            FixName = "FIXXX",
            FixLat = 0,
            FixLon = 0,
            InboundCourse = 90,
            LegLength = 1,
            IsMinuteBased = true,
            Direction = TurnDirection.Right,
        };

    private static HoldingPatternPhase NewHoldInLieu() =>
        new()
        {
            FixName = "FIXXX",
            FixLat = 0,
            FixLon = 0,
            InboundCourse = 90,
            LegLength = 1,
            IsMinuteBased = true,
            Direction = TurnDirection.Right,
            IsHoldInLieu = true,
        };

    private static ProcedureTurnPhase NewProcedureTurn() =>
        new()
        {
            FixName = "FIXXX",
            FixLat = 0,
            FixLon = 0,
            InboundCourseDeg = 90,
            PtOutboundCourseDeg = 270,
            MaxOutboundDistanceNm = 10,
            OneEightyTurnDirection = TurnDirection.Right,
            MinAltitudeFt = 2000,
            EntryAltitudeFt = 2000,
        };

    private static InterceptCoursePhase NewInterceptCourse() =>
        new()
        {
            FinalApproachCourse = new TrueHeading(280),
            ThresholdLat = 0,
            ThresholdLon = 0,
            AssignedInterceptHeading = null,
        };

    private static ApproachNavigationPhase NewApproachNav() => new() { Fixes = [] };

    [Theory]
    [MemberData(nameof(AdditiveAirborneFamily))]
    public void MakeTurnPhase_AdditiveCommands_Allowed(CanonicalCommandType cmd) =>
        Assert.Equal(CommandAcceptance.Allowed, NewMakeTurn().CanAcceptCommand(cmd));

    [Theory]
    [InlineData(CanonicalCommandType.FlyHeading)]
    [InlineData(CanonicalCommandType.TurnLeft)]
    [InlineData(CanonicalCommandType.DirectTo)]
    public void MakeTurnPhase_LateralCommands_ClearPhase(CanonicalCommandType cmd) =>
        Assert.Equal(CommandAcceptance.ClearsPhase, NewMakeTurn().CanAcceptCommand(cmd));

    [Theory]
    [MemberData(nameof(AdditiveAirborneFamily))]
    public void STurnPhase_AdditiveCommands_Allowed(CanonicalCommandType cmd) =>
        Assert.Equal(CommandAcceptance.Allowed, NewSTurn().CanAcceptCommand(cmd));

    [Theory]
    [InlineData(CanonicalCommandType.FlyHeading)]
    [InlineData(CanonicalCommandType.DirectTo)]
    public void STurnPhase_LateralCommands_ClearPhase(CanonicalCommandType cmd) =>
        Assert.Equal(CommandAcceptance.ClearsPhase, NewSTurn().CanAcceptCommand(cmd));

    [Theory]
    [MemberData(nameof(AdditiveAirborneFamily))]
    public void HoldingPatternPhase_AdditiveCommands_Allowed(CanonicalCommandType cmd) =>
        Assert.Equal(CommandAcceptance.Allowed, NewHolding().CanAcceptCommand(cmd));

    [Theory]
    [MemberData(nameof(AdditiveAirborneFamily))]
    public void ProcedureTurnPhase_AdditiveCommands_Allowed(CanonicalCommandType cmd) =>
        Assert.Equal(CommandAcceptance.Allowed, NewProcedureTurn().CanAcceptCommand(cmd));

    public static TheoryData<CanonicalCommandType> LandingClearancesAndExits =>
        [
            CanonicalCommandType.ClearedToLand,
            CanonicalCommandType.ForceLanding,
            CanonicalCommandType.LandAndHoldShort,
            CanonicalCommandType.ClearedForOption,
            CanonicalCommandType.TouchAndGo,
            CanonicalCommandType.StopAndGo,
            CanonicalCommandType.LowApproach,
            CanonicalCommandType.CancelLandingClearance,
            CanonicalCommandType.ExitLeft,
            CanonicalCommandType.ExitRight,
            CanonicalCommandType.ExitTaxiway,
        ];

    /// <summary>
    /// A procedure turn and a hold-in-lieu of one are legs of the approach: a landing or option clearance, or a runway exit,
    /// only sets what the landing will do, so it keeps the course reversal.
    /// </summary>
    [Theory]
    [MemberData(nameof(LandingClearancesAndExits))]
    public void CourseReversals_LandingClearancesAndExits_Allowed(CanonicalCommandType cmd)
    {
        Assert.Equal(CommandAcceptance.Allowed, NewProcedureTurn().CanAcceptCommand(cmd));
        Assert.Equal(CommandAcceptance.Allowed, NewHoldInLieu().CanAcceptCommand(cmd));
    }

    /// <summary>A hold that is not part of an approach has no landing to clear: a landing clearance still clears it.</summary>
    [Fact]
    public void HoldingPatternPhase_NotInLieu_ClearedToLandClearsPhase() =>
        Assert.Equal(CommandAcceptance.ClearsPhase, NewHolding().CanAcceptCommand(CanonicalCommandType.ClearedToLand));

    [Theory]
    [MemberData(nameof(AdditiveAirborneFamily))]
    public void InterceptCoursePhase_AdditiveCommands_Allowed(CanonicalCommandType cmd) =>
        Assert.Equal(CommandAcceptance.Allowed, NewInterceptCourse().CanAcceptCommand(cmd));

    [Theory]
    [InlineData(CanonicalCommandType.FlyHeading)]
    [InlineData(CanonicalCommandType.DirectTo)]
    public void InterceptCoursePhase_LateralCommands_ClearPhase(CanonicalCommandType cmd) =>
        Assert.Equal(CommandAcceptance.ClearsPhase, NewInterceptCourse().CanAcceptCommand(cmd));

    [Fact]
    public void InterceptCoursePhase_Follow_Allowed() =>
        Assert.Equal(CommandAcceptance.Allowed, NewInterceptCourse().CanAcceptCommand(CanonicalCommandType.Follow));

    [Fact]
    public void ApproachNavigationPhase_Follow_Allowed() =>
        Assert.Equal(CommandAcceptance.Allowed, NewApproachNav().CanAcceptCommand(CanonicalCommandType.Follow));

    [Theory]
    [MemberData(nameof(AdditiveAirborneFamily))]
    public void ApproachNavigationPhase_AdditiveCommands_Allowed(CanonicalCommandType cmd) =>
        Assert.Equal(CommandAcceptance.Allowed, NewApproachNav().CanAcceptCommand(cmd));

    [Theory]
    [InlineData(CanonicalCommandType.FlyHeading)]
    [InlineData(CanonicalCommandType.DirectTo)]
    public void ApproachNavigationPhase_LateralCommands_ClearPhase(CanonicalCommandType cmd) =>
        Assert.Equal(CommandAcceptance.ClearsPhase, NewApproachNav().CanAcceptCommand(cmd));

    [Theory]
    [MemberData(nameof(AdditiveAirborneFamily))]
    public void VfrHoldPhase_AdditiveCommands_Allowed(CanonicalCommandType cmd) =>
        Assert.Equal(CommandAcceptance.Allowed, new VfrHoldPhase().CanAcceptCommand(cmd));

    [Theory]
    [InlineData(CanonicalCommandType.FlyHeading)]
    [InlineData(CanonicalCommandType.DirectTo)]
    public void VfrHoldPhase_LateralCommands_ClearPhase(CanonicalCommandType cmd) =>
        Assert.Equal(CommandAcceptance.ClearsPhase, new VfrHoldPhase().CanAcceptCommand(cmd));

    // -----------------------------------------------------------------------------
    // Pattern phases: previously allowed Speed/RFAS/RNS/DSR but omitted Mach. The
    // whole speed family is now accepted additively (incl. Mach) via the shared
    // helper. Altitude (CM/DM) is additive on the pattern *legs* but deliberately
    // clears pattern *entry* (PhaseClearWarningTests) — so they're tested apart.
    // -----------------------------------------------------------------------------

    private static PatternEntryPhase NewPatternEntry() =>
        new()
        {
            EntryLat = 0,
            EntryLon = 0,
            PatternAltitude = 1000,
            Kind = PatternEntryKind.Direct,
        };

    public static TheoryData<Phase> PatternPhases() =>
        [new BasePhase(), new CrosswindPhase(), new DownwindPhase(), new UpwindPhase(), NewPatternEntry()];

    public static TheoryData<Phase> PatternLegPhases() => [new BasePhase(), new CrosswindPhase(), new DownwindPhase(), new UpwindPhase()];

    [Theory]
    [MemberData(nameof(PatternPhases))]
    public void PatternPhase_SpeedFamilyAllowed(Phase phase)
    {
        foreach (
            CanonicalCommandType cmd in new[]
            {
                CanonicalCommandType.Speed,
                CanonicalCommandType.Mach,
                CanonicalCommandType.ReduceToFinalApproachSpeed,
                CanonicalCommandType.ResumeNormalSpeed,
                CanonicalCommandType.DeleteSpeedRestrictions,
                CanonicalCommandType.ForceSpeed,
            }
        )
        {
            Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(cmd));
        }
    }

    [Theory]
    [MemberData(nameof(PatternLegPhases))]
    public void PatternLegPhase_AltitudeFamilyAllowed(Phase phase)
    {
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.ClimbMaintain));
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.DescendMaintain));
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.PresentAltitude));
    }

    [Theory]
    [InlineData(CanonicalCommandType.ClimbMaintain)]
    [InlineData(CanonicalCommandType.DescendMaintain)]
    public void PatternEntryPhase_AltitudeCommands_ClearPhase(CanonicalCommandType cmd) =>
        Assert.Equal(CommandAcceptance.ClearsPhase, NewPatternEntry().CanAcceptCommand(cmd));

    /// <summary>
    /// The entry maneuvers that sit BETWEEN pattern legs. They were omitted from the leg lists above, which is how
    /// they came to be the only pattern phases accepting no additive adjustment at all — they carry the rest of the
    /// circuit in their phase list, so a plain speed adjustment tore down Downwind → Base → FinalApproach → Landing.
    ///
    /// They follow <see cref="PatternEntryPhase"/>'s split rather than the legs': speed is additive, altitude is not.
    /// A climb or descend during an entry maneuver usually means the aircraft is no longer being sequenced into this
    /// pattern, and the RPO has to be told the entry was cancelled.
    /// </summary>
    public static TheoryData<Phase> PatternInterLegPhases() =>
        [new MidfieldCrossingPhase(), new TeardropReentryPhase { Waypoints = new PatternWaypoints() }];

    [Theory]
    [MemberData(nameof(PatternInterLegPhases))]
    public void PatternInterLegPhase_SpeedFamilyAllowed(Phase phase)
    {
        foreach (
            CanonicalCommandType cmd in new[]
            {
                CanonicalCommandType.Speed,
                CanonicalCommandType.Mach,
                CanonicalCommandType.ReduceToFinalApproachSpeed,
                CanonicalCommandType.ResumeNormalSpeed,
                CanonicalCommandType.DeleteSpeedRestrictions,
                CanonicalCommandType.ForceSpeed,
            }
        )
        {
            Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(cmd));
        }
    }

    [Theory]
    [MemberData(nameof(PatternInterLegPhases))]
    public void PatternInterLegPhase_AltitudeCommands_ClearPhase(Phase phase)
    {
        Assert.Equal(CommandAcceptance.ClearsPhase, phase.CanAcceptCommand(CanonicalCommandType.ClimbMaintain));
        Assert.Equal(CommandAcceptance.ClearsPhase, phase.CanAcceptCommand(CanonicalCommandType.DescendMaintain));
    }

    /// <summary>
    /// A tug move (<c>PUSHM</c>) is offered from both stopped ground states — parked on a stand and holding in
    /// the alley after a pushback — because both are poses a ramp controller repositions an aircraft from.
    /// It is <see cref="CommandAcceptance.Allowed"/> rather than <c>ClearsPhase</c> on purpose: the handler
    /// reads which of the two phases is running to decide whether the first leg comes off a stand (push only)
    /// or may tow the aircraft forward, and it clears the phase itself once the plan holds — so a refused move
    /// leaves the aircraft where it was.
    /// </summary>
    [Theory]
    [MemberData(nameof(TugMoveStartPhases))]
    public void GroundStopPhases_AcceptPushbackMultiWithoutClearing(Phase phase)
    {
        CommandAcceptance acceptance = phase.CanAcceptCommand(CanonicalCommandType.PushbackMulti);

        Assert.Equal(CommandAcceptance.Allowed, acceptance);
        Assert.False(acceptance.ClearsThePhase, $"{phase.Name} must not be cleared before the tug move is planned");
    }

    /// <summary>
    /// A push past a point (<c>PUSHP</c>) is judged where <c>PUSH</c> is: it clears a stopped ground phase it can start
    /// from (holding in position on a runway, the handler refuses it), and is let through a
    /// running tow or its release so the handler refuses it in its own words.
    /// </summary>
    [Theory]
    [MemberData(nameof(PushbackPastClearingPhases))]
    public void PushbackPast_ClearsTheStoppedGroundPhase(Phase phase) =>
        Assert.Equal(CommandAcceptance.ClearsPhase, phase.CanAcceptCommand(CanonicalCommandType.PushbackPast));

    public static TheoryData<Phase> PushbackPastClearingPhases =>
        [new AtParkingPhase(), new HoldingAfterPushbackPhase(), new HoldingInPositionPhase()];

    [Theory]
    [MemberData(nameof(TowPhases))]
    public void PushbackPast_DuringATow_AllowedForTheHandlerToRefuse(Phase phase) =>
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.PushbackPast));

    public static TheoryData<Phase> TowPhases =>
        [
            new PushbackPhase
            {
                Move = TugMove.Straight(PushbackLegKind.Push, 100.0),
                PlannedEnd = new LatLon(37.6, -122.4),
                ContinuesIntoNextMove = false,
                ContinuesStandPushOff = false,
            },
            new TugReleasePhase { Kind = PushbackLegKind.Push },
        ];

    /// <summary>BREAK is accepted during a push, so a push waiting on its stand can be started by it from any gate.</summary>
    [Fact]
    public void BreakConflict_DuringAPush_Allowed() =>
        Assert.Equal(
            CommandAcceptance.Allowed,
            new PushbackPhase
            {
                Move = TugMove.Straight(PushbackLegKind.Push, 100.0),
                PlannedEnd = new LatLon(37.6, -122.4),
                ContinuesIntoNextMove = false,
                ContinuesStandPushOff = false,
            }.CanAcceptCommand(CanonicalCommandType.BreakConflict)
        );

    [Fact]
    public void PushbackPast_HoldingShortOfATaxiway_ClearsTheHold() =>
        Assert.Equal(
            CommandAcceptance.ClearsPhase,
            HoldingShortAt("A", HoldShortReason.ExplicitHoldShort).CanAcceptCommand(CanonicalCommandType.PushbackPast)
        );

    [Fact]
    public void PushbackPast_HoldingShortOfARunway_Rejected() =>
        Assert.True(HoldingShortAt("28R", HoldShortReason.RunwayCrossing).CanAcceptCommand(CanonicalCommandType.PushbackPast).IsRejected);

    /// <summary>
    /// A taxiing aircraft at rest is pushed back past a point: the taxiing phase lets the command through for its handler to
    /// judge, which refuses a rolling one in its own words. The dispatcher asks the handler before the phase, so a phase
    /// that rejected it would never be heard.
    /// </summary>
    [Fact]
    public void PushbackPast_Taxiing_AllowedForTheHandlerToJudge() =>
        Assert.Equal(CommandAcceptance.Allowed, new TaxiingPhase().CanAcceptCommand(CanonicalCommandType.PushbackPast));

    public static TheoryData<Phase> TugMoveStartPhases => [new AtParkingPhase(), new HoldingAfterPushbackPhase()];

    private static HoldingShortPhase HoldingShortAt(string targetName, HoldShortReason reason) =>
        new(
            new HoldShortPoint
            {
                NodeId = 1,
                Reason = reason,
                TargetName = targetName,
            },
            HoldShortArrival.HeldShort
        );

    /// <summary>
    /// FOLLOWG applies at a bar that protects no runway. An aircraft staged at an explicit taxiway or spot
    /// hold-short is the normal starting point for handing it to the aircraft ahead when merging two taxi
    /// flows onto one runway, and COMMANDS.md documents FOLLOWG as working from any holding state.
    /// </summary>
    [Theory]
    [InlineData("F1", "a taxiway bar")]
    [InlineData("$17", "a spot bar")]
    public void HoldingShortPhase_NonRunwayBar_AcceptsFollowGround(string targetName, string because)
    {
        HoldingShortPhase phase = HoldingShortAt(targetName, HoldShortReason.ExplicitHoldShort);

        Assert.Equal(CommandAcceptance.ClearsPhase, phase.CanAcceptCommand(CanonicalCommandType.FollowGround));
        Assert.False(phase.CanAcceptCommand(CanonicalCommandType.FollowGround).IsRejected, $"FOLLOWG must apply at {because}");

        // The catch-all names what a taxiway/spot bar actually offers — RES and FOLLOWG both apply here.
        CommandAcceptance refusal = phase.CanAcceptCommand(CanonicalCommandType.ClimbMaintain);
        Assert.Contains("RES/FOLLOWG/CROSS/HSC", refusal.Reason);
    }

    /// <summary>
    /// FOLLOWG at any bar protecting a runway — an explicit <c>HS 1R</c>, a crossing, or the departure bar — is
    /// armed, not refused and not phase-clearing. The hold stays — following a leader is not a crossing clearance, and
    /// 7110.65 §3-7-2d issues the crossing clearance in addition to the follow — so the phase must not be cleared; the
    /// handler queues the follow behind it.
    /// </summary>
    [Theory]
    [InlineData("1R", HoldShortReason.ExplicitHoldShort)]
    [InlineData("01R/19L", HoldShortReason.RunwayCrossing)]
    [InlineData("28L", HoldShortReason.DestinationRunway)]
    public void HoldingShortPhase_RunwayBar_ArmsFollowGround(string targetName, HoldShortReason reason)
    {
        HoldingShortPhase phase = HoldingShortAt(targetName, reason);

        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.FollowGround));

        // The catch-all names what a runway bar offers: FOLLOWG among them, RES not.
        CommandAcceptance refusal = phase.CanAcceptCommand(CanonicalCommandType.ClimbMaintain);
        Assert.Contains("CROSS/LUAW/CTO/HSC, FOLLOWG", refusal.Reason);
        Assert.DoesNotContain("RES", refusal.Reason);
    }

    /// <summary>
    /// Which phases an uncleared VFR pilot may hold behind a Class B boundary orbit (<see cref="Phase.CanSuspendForBoundaryHold"/>).
    /// Every concrete phase is listed, so a new phase must declare its answer here.
    /// </summary>
    private static readonly Dictionary<string, bool> SuspendableByPhase = new()
    {
        ["AtParkingPhase"] = false,
        ["PushbackPhase"] = false,
        ["TugReleasePhase"] = false,
        ["HoldingInPositionPhase"] = false,
        ["HoldingAfterExitPhase"] = false,
        ["HoldingAfterPushbackPhase"] = false,
        ["TaxiingPhase"] = false,
        ["FollowingPhase"] = false,
        ["AirTaxiPhase"] = false,
        ["CrossingRunwayPhase"] = false,
        ["HoldingShortPhase"] = false,
        ["RunwayHoldingPhase"] = false,
        ["LineUpPhase"] = false,
        ["LinedUpAndWaitingPhase"] = false,
        ["TakeoffPhase"] = false,
        ["HelicopterTakeoffPhase"] = false,
        ["InitialClimbPhase"] = true,
        ["DepartureProcedurePhase"] = true,
        ["FinalApproachPhase"] = true,
        ["HelicopterApproachPhase"] = false,
        ["HelicopterLandingPhase"] = false,
        ["LandingPhase"] = false,
        ["RunwayExitPhase"] = false,
        ["ClearRunwayPhase"] = false,
        ["RejectedTakeoffPhase"] = false,
        ["GoAroundPhase"] = true,
        ["LowApproachPhase"] = false,
        ["ApproachNavigationPhase"] = true,
        ["InterceptCoursePhase"] = true,
        ["ProcedureTurnPhase"] = true,
        ["HoldingPatternPhase"] = true,
        ["VfrHoldPhase"] = false,
        ["AirspaceBoundaryHoldPhase"] = false,
        ["AerialRefuelingAnchorPhase"] = false,
        ["UpwindPhase"] = true,
        ["CrosswindPhase"] = true,
        ["DownwindPhase"] = true,
        ["BasePhase"] = true,
        ["PatternEntryPhase"] = true,
        ["MidfieldCrossingPhase"] = true,
        ["TeardropReentryPhase"] = true,
        ["VfrFollowPhase"] = false,
        ["TouchAndGoPhase"] = false,
        ["StopAndGoPhase"] = false,
        ["PatternExitPhase"] = true,
        ["MakeTurnPhase"] = false,
        ["STurnPhase"] = false,
        ["MilitaryRoutePhase"] = false,
        ["TrafficSidePassPhase"] = false,
    };

    [Fact]
    public void CanSuspendForBoundaryHold_EveryConcretePhase_MatchesTheExpectedMap()
    {
        List<Type> phaseTypes = [.. typeof(Phase).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(Phase)) && !t.IsAbstract)];
        Assert.Equal(SuspendableByPhase.Keys.Order(), phaseTypes.Select(t => t.Name).Order());

        var aircraft = new AircraftState { Callsign = "N123AB", AircraftType = "C172" };
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        List<string> mismatches = [];
        foreach (Type type in phaseTypes)
        {
            bool actual = ConstructWithDefaults(type).CanSuspendForBoundaryHold(ctx);
            if (actual != SuspendableByPhase[type.Name])
            {
                mismatches.Add($"{type.Name}: expected {SuspendableByPhase[type.Name]}, got {actual}");
            }

            // A suspendable phase declares its own resume; every other phase keeps the default that throws.
            bool declaresResume = type.GetMethod(nameof(Phase.ResumeAfterBoundaryHold))!.DeclaringType == type;
            if (declaresResume != SuspendableByPhase[type.Name])
            {
                mismatches.Add($"{type.Name}: declares its own ResumeAfterBoundaryHold = {declaresResume}");
            }
        }

        Assert.Empty(mismatches);
    }

    /// <summary>Builds a phase through its simplest public constructor, passing each parameter's default value.</summary>
    internal static Phase ConstructWithDefaults(Type type)
    {
        ConstructorInfo ctor = type.GetConstructors().OrderBy(c => c.GetParameters().Length).First();
        object?[] args = [.. ctor.GetParameters().Select(p => p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null)];
        return (Phase)ctor.Invoke(args);
    }
}
