using System.Globalization;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>The flying and the judging behind <see cref="CvaVarietySuiteTests"/>: spawn, clear, tick, trace, measure.</summary>
public sealed partial class CvaVarietySuiteTests
{
    private const string SubjectCallsign = "N3143";
    private const string LeadCallsign = "LEAD1";

    internal enum CvaCategory
    {
        Jet,
        Turboprop,
        Single,
    }

    internal enum CvaClearance
    {
        FieldInSight,
        FollowTraffic,
    }

    internal enum CvaExpect
    {
        Land,
        LandOrAlternative,
    }

    internal enum CvaAlongBase
    {
        Threshold,
        Midfield,
        DepartureEnd,
    }

    internal enum CvaOutcome
    {
        Landed,
        WentAround,
        Refused,
        NotInSight,
        VisualCancelled,
        Hung,
    }

    /// <summary>One starting situation.</summary>
    internal sealed record CvaCase
    {
        public required int Id { get; init; }
        public required string Name { get; init; }
        public required string AirportId { get; init; }
        public required string RunwayId { get; init; }
        public string? ParallelRunwayId { get; init; }
        public required string AircraftType { get; init; }
        public required CvaCategory Category { get; init; }
        public double AlongNm { get; init; }
        public CvaAlongBase AlongFrom { get; init; } = CvaAlongBase.Threshold;
        public double OffsetNm { get; init; }
        public double HeadingOffsetDeg { get; init; }
        public bool AssignHeading { get; init; }
        public double AltitudeAglFt { get; init; }
        public double? IasKts { get; init; }
        public CvaClearance Clearance { get; init; } = CvaClearance.FieldInSight;
        public string? LeadType { get; init; }
        public double LeadAlongNm { get; init; }
        public double? MinSpacingNm { get; init; }
        public bool StayAboveLead { get; init; }
        public CvaExpect Expect { get; init; } = CvaExpect.Land;

        /// <summary>The pilot's way in is a pattern: downwind, base or an extension.</summary>
        public bool Pattern { get; init; }

        /// <summary>The length of the pattern legs flown (downwind or outbound, base, final), for the time check.</summary>
        public double? PatternLegsNm { get; init; }

        /// <summary>On the extended centerline, flying the landing course, cleared on the field in sight.</summary>
        public bool StraightIn =>
            !Pattern && (OffsetNm == 0.0) && (HeadingOffsetDeg == 0.0) && (Clearance == CvaClearance.FieldInSight) && (Expect == CvaExpect.Land);
    }

    /// <summary>A case that flies unreasonably today: its one-line text and the threshold names it is expected to breach.</summary>
    internal sealed record CvaFinding(string Text, IReadOnlyList<string> Breaches);

    internal sealed record CvaBreach(string Name, string Text);

    /// <summary>The per-category thresholds.</summary>
    internal sealed record CvaLimits
    {
        public required double GateHeightAglFt { get; init; }
        public required double GateMinDistanceNm { get; init; }
        public required double GateTrackErrorDeg { get; init; }
        public required double GateDescentFpmMax { get; init; }
        public required double GatePathAngleMinDeg { get; init; }
        public required double GatePathAngleMaxDeg { get; init; }
        public required double MaxBankBelowGateDeg { get; init; }
        public required double MaxDescentFpmAboveGate { get; init; }
        public required double MaxDescentFpmBelow1000Agl { get; init; }
        public required double CenterlineOvershootNmFar { get; init; }
        public required double CenterlineOvershootNmNear { get; init; }
        public required double PatternCeilingAglFt { get; init; }
        public required double MaxDecelKtsPerSec { get; init; }
    }

    /// <summary>
    /// One second of an aircraft's flight. Cross-track is right of the landing course; along-out is the distance before the
    /// landing threshold (negative past it); distances are to the landing threshold and to the airport reference point.
    /// </summary>
    internal readonly record struct CvaSample(
        int Tick,
        LatLon Position,
        double HeadingDeg,
        double TrackDeg,
        double BankDeg,
        double IasKts,
        double VsiFpm,
        double AglFt,
        string Phase,
        double XteNm,
        double DistOutNm,
        double DistNm,
        double ArpDistNm,
        bool OnGround,
        double GroundSpeedKts,
        double RateFpm = 0.0
    );

    internal sealed record Placement(string Callsign, string AircraftType, LatLon Position, TrueHeading Heading, double AglFt, double IasKts);

    internal sealed class CvaRun
    {
        public required CvaCase Case { get; init; }
        public required CvaLimits Limits { get; init; }
        public required RunwayInfo Runway { get; init; }
        public required LatLon Threshold { get; init; }
        public required LatLon Arp { get; init; }
        public required double VappKts { get; init; }
        public required AirportGroundLayout? Layout { get; init; }
        public TrueHeading Course => Runway.TrueHeading;
        public List<CvaSample> Samples { get; } = [];
        public List<CvaSample> LeadSamples { get; } = [];

        /// <summary>Everything heard for the subject: pilot transmissions (Pilot) and engine warnings.</summary>
        public List<(int Tick, string Text, bool Pilot)> Transmissions { get; } = [];
        public int Clock { get; set; }
        public CvaOutcome Outcome { get; set; } = CvaOutcome.Hung;
        public string Detail { get; set; } = "";
        public LatLon? Touchdown { get; set; }
        public LatLon? LeadTouchdown { get; set; }
        public int? LeadTouchdownTick { get; set; }

        /// <summary>The first second after its touchdown that the lead is off the runway; null while it never left.</summary>
        public int? LeadExitTick { get; set; }
        public double? AssignedTrueHeadingDeg { get; set; }
        public bool WasVisual { get; set; }

        /// <summary>The parallel runway's centerline offset from the cleared one, signed like cross-track; null with no parallel.</summary>
        public double? ParallelOffsetNm { get; set; }
    }

    private CvaRun Fly(CvaCase c)
    {
        TestAirportGroundData groundData = new();
        AirportGroundLayout? layout = groundData.GetLayout(c.AirportId);
        RunwayInfo? runway = NavigationDatabase.Instance.GetRunway(c.AirportId, c.RunwayId);
        Assert.NotNull(runway);
        (double Lat, double Lon)? arp = NavigationDatabase.Instance.GetAirportPosition(c.AirportId);
        Assert.NotNull(arp);
        SimulationEngine engine = new(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = $"cva-variety-{c.Id}",
                ScenarioName = "CVA variety",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = c.AirportId,
                RpoShowPilotSpeech = true,
            },
        };
        CvaRun run = new()
        {
            Case = c,
            Limits = LimitsFor(c.Category),
            Runway = runway,
            Threshold = LandingThreshold.Resolve(runway, layout),
            Arp = new LatLon(arp.Value.Lat, arp.Value.Lon),
            VappKts = Vapp(c.AircraftType, runway),
            Layout = layout,
        };
        run.ParallelOffsetNm = ParallelOffsetNm(c, run);
        engine.WarningEmitted += (callsign, text) => Heard(run, callsign, text, false);
        engine.PilotSpeechEmitted += (callsign, speech) => Heard(run, callsign, speech.TerminalForRpo, true);
        AircraftState? lead = c.Clearance == CvaClearance.FollowTraffic ? ClearLead(engine, run) : null;
        AircraftState subject = Spawn(engine, run, SubjectPlacement(run));
        if (Clear(engine, subject, run))
        {
            TickToOutcome(engine, subject, lead, run);
        }

        return run;
    }

    private static void Heard(CvaRun run, string callsign, string text, bool pilot)
    {
        if (callsign == SubjectCallsign)
        {
            run.Transmissions.Add((run.Clock, text, pilot));
        }
    }

    private static double Vapp(string type, RunwayInfo runway) =>
        AircraftPerformance.FinalApproachSpeedKts(type, AircraftCategorization.Categorize(type), LandingWind.Calm, runway.TrueHeading.Degrees);

    private static double? ParallelOffsetNm(CvaCase c, CvaRun run)
    {
        if (c.ParallelRunwayId is not { } parallelId)
        {
            return null;
        }

        RunwayInfo? parallel = NavigationDatabase.Instance.GetRunway(c.AirportId, parallelId);
        Assert.NotNull(parallel);
        LatLon parallelThreshold = new(parallel.ThresholdLatitude, parallel.ThresholdLongitude);
        return GeoMath.SignedCrossTrackDistanceNm(parallelThreshold, run.Threshold, run.Course);
    }

    private static Placement SubjectPlacement(CvaRun run)
    {
        CvaCase c = run.Case;
        double runwayNm = run.Runway.PavementLengthFt / GeoMath.FeetPerNm;
        double baseNm = c.AlongFrom switch
        {
            CvaAlongBase.Midfield => -runwayNm / 2.0,
            CvaAlongBase.DepartureEnd => -runwayNm,
            _ => 0.0,
        };
        double ias = c.IasKts ?? (run.VappKts + SpawnSpeedAboveVappKts);
        LatLon position = Locate(run, c.AlongNm + baseNm, c.OffsetNm);
        return new Placement(SubjectCallsign, c.AircraftType, position, run.Course + c.HeadingOffsetDeg, c.AltitudeAglFt, ias);
    }

    private static LatLon Locate(CvaRun run, double alongNm, double offsetNm)
    {
        LatLon onLine = GeoMath.ProjectPoint(run.Threshold, run.Course.ToReciprocal(), alongNm);
        return GeoMath.ProjectPoint(onLine, run.Course + 90.0, offsetNm);
    }

    private static AircraftState Spawn(SimulationEngine engine, CvaRun run, Placement p)
    {
        double declination = MagneticDeclination.GetDeclination(p.Position, MagneticDeclination.EvaluationDateUtc);
        double altitude = run.Runway.ElevationFt + p.AglFt;
        AircraftState aircraft = new()
        {
            Callsign = p.Callsign,
            AircraftType = p.AircraftType,
            Position = p.Position,
            TrueHeading = p.Heading,
            TrueTrack = p.Heading,
            Altitude = altitude,
            IndicatedAirspeed = p.IasKts,
            IsOnGround = false,
            Declination = declination,
            DeclinationCachePosition = p.Position,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = run.Case.AirportId,
                Destination = run.Case.AirportId,
                FlightRules = "IFR",
                Altitude = PlannedAltitude.Ifr((int)altitude),
            },
        };
        aircraft.Ground.Layout = run.Layout;
        engine.World.AddAircraft(aircraft);
        return aircraft;
    }

    /// <summary>Spawns the lead on the 3 degree path and clears it to land visually; the lead is set-up, not judged.</summary>
    private AircraftState ClearLead(SimulationEngine engine, CvaRun run)
    {
        string type = run.Case.LeadType ?? throw new InvalidOperationException("a FOLLOW case names its lead type");
        double agl = PathHeightFt(run.Case.LeadAlongNm);
        LatLon position = Locate(run, run.Case.LeadAlongNm, 0.0);
        AircraftState lead = Spawn(engine, run, new(LeadCallsign, type, position, run.Course, agl, Vapp(type, run.Runway) + LeadSpeedAboveVappKts));
        string? notInSight = ReportInSight(engine, LeadCallsign, "RFIS", () => lead.Approach.HasReportedFieldInSight);
        Assert.True(notInSight is null, $"lead: {notInSight}");
        foreach (string command in (string[])[$"CVA {run.Case.RunwayId}", "CLAND"])
        {
            CommandResult result = engine.SendCommand(LeadCallsign, command);
            _output.WriteLine($"{LeadCallsign} {command}: {result.Success} {result.Message}");
            Assert.True(result.Success, $"lead {command} failed: {result.Message}");
        }

        return lead;
    }

    /// <summary>Sends the in-sight report and waits for it to resolve; null when in sight, else why not.</summary>
    private string? ReportInSight(SimulationEngine engine, string callsign, string command, Func<bool> inSight)
    {
        CommandResult result = engine.SendCommand(callsign, command);
        _output.WriteLine($"{callsign} {command}: {result.Success} {result.Message}");
        for (int t = 1; (t <= InSightWaitSeconds) && !inSight(); t++)
        {
            engine.TickOneSecond();
        }

        return inSight() ? null : $"{command} not in sight within {InSightWaitSeconds} s ({result.Message})";
    }

    /// <summary>Reports the field or the traffic in sight and issues the visual clearance; false when the run ends here.</summary>
    private bool Clear(SimulationEngine engine, AircraftState subject, CvaRun run)
    {
        bool follow = run.Case.Clearance == CvaClearance.FollowTraffic;
        Func<bool> inSight = follow ? () => subject.Approach.HasReportedTrafficInSight : () => subject.Approach.HasReportedFieldInSight;
        if (ReportInSight(engine, SubjectCallsign, follow ? $"RTIS {LeadCallsign}" : "RFIS", inSight) is { } notInSight)
        {
            run.Outcome = CvaOutcome.NotInSight;
            run.Detail = notInSight;
            return false;
        }

        string command = ClearanceCommand(subject, run);
        run.Samples.Add(Sample(subject, run, 0));
        CommandResult cva = engine.SendCommand(SubjectCallsign, command);
        _output.WriteLine($"{SubjectCallsign} {command}: {cva.Success} {cva.Message}");
        if (!cva.Success)
        {
            run.Outcome = CvaOutcome.Refused;
            run.Detail = cva.Message ?? "";
            return false;
        }

        run.WasVisual = IsVisual(subject);
        Assert.True(run.WasVisual, $"{command} accepted but left no visual approach active: {cva.Message}");
        CommandResult cland = engine.SendCommand(SubjectCallsign, "CLAND");
        Assert.True(cland.Success, $"CLAND failed: {cland.Message}");
        return true;
    }

    /// <summary>The CVA (FOLLOW) command, after an FH of the present heading for an assigned-heading case.</summary>
    private static string ClearanceCommand(AircraftState subject, CvaRun run)
    {
        string follow = run.Case.Clearance == CvaClearance.FollowTraffic ? $" FOLLOW {LeadCallsign}" : "";
        if (!run.Case.AssignHeading)
        {
            return $"CVA {run.Case.RunwayId}{follow}";
        }

        int magnetic = subject.TrueHeading.ToMagnetic(subject.Declination).ToDisplayInt();
        run.AssignedTrueHeadingDeg = new MagneticHeading(magnetic).ToTrue(subject.Declination).Degrees;
        return $"FH {magnetic:000}, CVA {run.Case.RunwayId}{follow}";
    }

    private static bool IsVisual(AircraftState ac) => ac.Phases?.ActiveApproach?.ApproachId.StartsWith("VIS", StringComparison.Ordinal) == true;

    private static void TickToOutcome(SimulationEngine engine, AircraftState subject, AircraftState? lead, CvaRun run)
    {
        for (int t = 1; t <= HangGuardSeconds; t++)
        {
            run.Clock = t;
            engine.TickOneSecond();
            run.Samples.Add(WithRate(Sample(subject, run, t), run.Samples));
            RecordLead(lead, run, t);
            if (Ended(subject, run) is { } outcome)
            {
                run.Outcome = outcome;
                return;
            }
        }

        run.Outcome = CvaOutcome.Hung;
    }

    private static CvaOutcome? Ended(AircraftState subject, CvaRun run)
    {
        if (subject.IsOnGround)
        {
            run.Touchdown = TouchdownOf(subject);
            return CvaOutcome.Landed;
        }

        if (subject.Phases?.CurrentPhase is GoAroundPhase)
        {
            run.Detail = RecentlyHeard(run);
            return CvaOutcome.WentAround;
        }

        if (run.WasVisual && !IsVisual(subject))
        {
            run.Detail = RecentlyHeard(run);
            return CvaOutcome.VisualCancelled;
        }

        return null;
    }

    private static string RecentlyHeard(CvaRun run) => string.Join(" | ", run.Transmissions.Where(m => m.Tick >= run.Clock - 2).Select(m => m.Text));

    private static LatLon TouchdownOf(AircraftState ac) =>
        ac.Phases?.CurrentPhase is LandingPhase { TouchdownPosition: { } touchdown } ? touchdown : ac.Position;

    private static void RecordLead(AircraftState? lead, CvaRun run, int tick)
    {
        if (lead is null)
        {
            return;
        }

        CvaSample s = WithRate(Sample(lead, run, tick), run.LeadSamples);
        run.LeadSamples.Add(s);
        if ((run.LeadTouchdown is null) && lead.IsOnGround)
        {
            run.LeadTouchdown = TouchdownOf(lead);
            run.LeadTouchdownTick = tick;
        }
        else if ((run.LeadTouchdown is not null) && (run.LeadExitTick is null) && !OnRunway(run, s))
        {
            run.LeadExitTick = tick;
        }
    }

    /// <summary>The sample with its descent rate from the altitude change since the previous sample of the same trace.</summary>
    private static CvaSample WithRate(CvaSample s, List<CvaSample> trace) =>
        trace.Count == 0 ? s : s with { RateFpm = (s.AglFt - trace[^1].AglFt) * 60.0 / Math.Max(1, s.Tick - trace[^1].Tick) };

    private static CvaSample Sample(AircraftState ac, CvaRun run, int tick) =>
        new(
            tick,
            ac.Position,
            ac.TrueHeading.Degrees,
            ac.TrueTrack.Degrees,
            ac.BankAngle,
            ac.IndicatedAirspeed,
            ac.VerticalSpeed,
            ac.Altitude - run.Runway.ElevationFt,
            ac.Phases?.CurrentPhase?.GetType().Name ?? "(none)",
            GeoMath.SignedCrossTrackDistanceNm(ac.Position, run.Threshold, run.Course),
            -GeoMath.AlongTrackDistanceNm(ac.Position, run.Threshold, run.Course),
            GeoMath.DistanceNm(ac.Position, run.Threshold),
            GeoMath.DistanceNm(ac.Position, run.Arp),
            ac.IsOnGround,
            ac.GroundSpeed
        );

    // ---- measuring ----

    private static double PathHeightFt(double distOutNm) =>
        Math.Tan(NormalPathAngleDeg * Math.PI / 180.0) * ((distOutNm * GeoMath.FeetPerNm) + AimPointFt);

    private static double PathAngleDeg(CvaSample s) => Math.Atan2(s.AglFt, (s.DistOutNm * GeoMath.FeetPerNm) + AimPointFt) * 180.0 / Math.PI;

    private static double TrackError(CvaRun run, CvaSample s) => new TrueHeading(s.TrackDeg).AbsAngleTo(run.Course);

    /// <summary>Degrees off the extended centerline as seen from the threshold; 180 past the threshold.</summary>
    private static double ConeAngleDeg(CvaSample s) => s.DistOutNm <= 0 ? 180.0 : Math.Atan2(Math.Abs(s.XteNm), s.DistOutNm) * 180.0 / Math.PI;

    /// <summary>On the cleared runway's pavement, on the ground.</summary>
    private static bool OnRunway(CvaRun run, CvaSample s) =>
        s.OnGround
        && (s.DistOutNm <= 0.0)
        && (-s.DistOutNm * GeoMath.FeetPerNm <= run.Runway.PavementLengthFt)
        && (Math.Abs(s.XteNm) * GeoMath.FeetPerNm <= run.Runway.WidthFt / 2.0);

    private static IEnumerable<CvaSample> Airborne(CvaRun run) => run.Samples.Where(s => !s.OnGround);

    /// <summary>Per-second heading changes of at least TurnNoiseDeg while airborne, each with the sample it ends on.</summary>
    private static IEnumerable<(CvaSample Sample, double Deg)> Turns(CvaRun run) => AllTurns(run).Where(t => Math.Abs(t.Deg) >= TurnNoiseDeg);

    private static IEnumerable<(CvaSample Sample, double Deg)> AllTurns(CvaRun run)
    {
        List<CvaSample> air = [.. Airborne(run)];
        for (int i = 1; i < air.Count; i++)
        {
            yield return (air[i], new TrueHeading(air[i - 1].HeadingDeg).SignedAngleTo(new TrueHeading(air[i].HeadingDeg)));
        }
    }

    /// <summary>
    /// Index of the first airborne sample at or below the height while inbound (getting closer along the centerline, track
    /// within 90 degrees of the course); -1 when it never got there.
    /// </summary>
    private static int GateIndex(CvaRun run, double heightFt)
    {
        for (int i = 1; i < run.Samples.Count; i++)
        {
            CvaSample s = run.Samples[i];
            bool inbound = (s.DistOutNm < run.Samples[i - 1].DistOutNm) && (TrackError(run, s) < 90.0);
            if (!s.OnGround && (s.AglFt <= heightFt) && inbound)
            {
                return i;
            }
        }

        return -1;
    }

    private static CvaBreach Breach(string name, double measured, double limit, int tick) =>
        new(name, $"{name}: {measured:F2} vs limit {limit:F2} at t+{tick}s");

    private static void CheckMax(List<CvaBreach> breaches, string name, IEnumerable<(CvaSample S, double V)> values, double limit)
    {
        (CvaSample S, double V)? worst = null;
        foreach ((CvaSample S, double V) value in values)
        {
            worst = (worst is null) || (value.V > worst.Value.V) ? value : worst;
        }

        if ((worst is { } w) && (w.V > limit))
        {
            breaches.Add(Breach(name, w.V, limit, w.S.Tick));
        }
    }

    private static void CheckMin(List<CvaBreach> breaches, string name, IEnumerable<(CvaSample S, double V)> values, double limit)
    {
        (CvaSample S, double V)? worst = null;
        foreach ((CvaSample S, double V) value in values)
        {
            worst = (worst is null) || (value.V < worst.Value.V) ? value : worst;
        }

        if ((worst is { } w) && (w.V < limit))
        {
            breaches.Add(Breach(name, w.V, limit, w.S.Tick));
        }
    }

    // ---- judging ----

    private static List<CvaBreach> Judge(CvaRun run)
    {
        List<CvaBreach> breaches = [];
        JudgeOutcome(run, breaches);
        if ((run.Samples.Count == 0) || (run.Outcome is CvaOutcome.Refused or CvaOutcome.NotInSight))
        {
            return breaches;
        }

        if (run.Outcome == CvaOutcome.Landed)
        {
            JudgeGate(run, breaches);
            JudgeTouchdown(run, breaches);
        }

        JudgeBankAndDescent(run, breaches);
        JudgePath(run, breaches);
        JudgeAltitudeBeforeAlignment(run, breaches);
        JudgeTurns(run, breaches);
        JudgeJoin(run, breaches);
        JudgeHeldHeading(run, breaches);
        JudgeSpeed(run, breaches);
        JudgeFollow(run, breaches);
        return breaches;
    }

    private static void JudgeOutcome(CvaRun run, List<CvaBreach> breaches)
    {
        string at = run.Samples.Count == 0 ? "before the clearance" : $"at t+{run.Samples[^1].Tick}s, {run.Samples[^1].AglFt:F0} ft AGL";
        switch (run.Outcome)
        {
            case CvaOutcome.NotInSight:
                breaches.Add(new("NotInSight", $"NotInSight: {run.Detail}"));
                break;
            case CvaOutcome.VisualCancelled:
                breaches.Add(new("VisualCancelled", $"VisualCancelled {at}: {run.Detail}"));
                break;
            case CvaOutcome.Refused when !RefusalAccepted(run):
                breaches.Add(new("RefusedAtIssue", $"RefusedAtIssue: {run.Detail}"));
                break;
            case CvaOutcome.WentAround when !GoAroundAccepted(run):
                breaches.Add(new("WentAround", $"WentAround {at}: {run.Detail}"));
                break;
        }
    }

    /// <summary>Only the high or close cases may refuse, and only for the geometry (too high, too close).</summary>
    private static bool RefusalAccepted(CvaRun run) =>
        (run.Case.Expect == CvaExpect.LandOrAlternative)
        && (
            run.Detail.Contains("too high", StringComparison.OrdinalIgnoreCase)
            || run.Detail.Contains("too close", StringComparison.OrdinalIgnoreCase)
        );

    /// <summary>
    /// A high or close case may go around at or above the gate (down to GoAroundGateToleranceFt under it); a follower may
    /// go around while its lead is still on the runway.
    /// </summary>
    private static bool GoAroundAccepted(CvaRun run)
    {
        CvaSample last = run.Samples[^1];
        bool atGate = (run.Case.Expect == CvaExpect.LandOrAlternative) && (last.AglFt >= run.Limits.GateHeightAglFt - GoAroundGateToleranceFt);
        return atGate || LeadOnRunwayAt(run, last.Tick);
    }

    private static bool LeadOnRunwayAt(CvaRun run, int tick) => run.LeadSamples.Any(s => (s.Tick == tick) && OnRunway(run, s));

    private static void JudgeGate(CvaRun run, List<CvaBreach> breaches)
    {
        CvaLimits lim = run.Limits;
        int gate = GateIndex(run, lim.GateHeightAglFt);
        if (gate < 0)
        {
            breaches.Add(new("GateNeverPassedInbound", $"GateNeverPassedInbound: never at or below {lim.GateHeightAglFt:F0} ft inbound"));
            return;
        }

        CvaSample g = run.Samples[gate];
        (CvaSample, double)[] At(Func<CvaSample, double> measure) => [(g, measure(g))];
        CheckMin(breaches, nameof(CvaLimits.GateMinDistanceNm), At(s => s.DistNm), lim.GateMinDistanceNm);
        CheckMax(breaches, nameof(CvaLimits.GateTrackErrorDeg), At(s => TrackError(run, s)), lim.GateTrackErrorDeg);
        CheckMax(breaches, nameof(GateCrossTrackNm), At(s => Math.Abs(s.XteNm)), GateCrossTrackNm);
        CheckMax(breaches, nameof(GateBankDeg), At(s => Math.Abs(s.BankDeg)), GateBankDeg);
        CheckMax(breaches, nameof(CvaLimits.GateDescentFpmMax), At(s => -s.RateFpm), lim.GateDescentFpmMax);
        CheckMin(breaches, nameof(CvaLimits.GatePathAngleMinDeg), At(PathAngleDeg), lim.GatePathAngleMinDeg);
        CheckMax(breaches, nameof(CvaLimits.GatePathAngleMaxDeg), At(PathAngleDeg), lim.GatePathAngleMaxDeg);
        CheckMin(breaches, nameof(GateSpeedBelowVappKts), At(s => s.IasKts - run.VappKts), -GateSpeedBelowVappKts);
        CheckMax(breaches, nameof(GateSpeedAboveVappKts), At(s => s.IasKts - run.VappKts), GateSpeedAboveVappKts);
        int at500 = GateIndex(run, ConsultDescentCheckAglFt);
        if ((lim.GateHeightAglFt != ConsultDescentCheckAglFt) && (at500 > 0))
        {
            CvaSample s500 = run.Samples[at500];
            CheckMax(breaches, nameof(ConsultDescentFpmAt500Agl), [(s500, -s500.RateFpm)], ConsultDescentFpmAt500Agl);
        }
    }

    private static void JudgeTouchdown(CvaRun run, List<CvaBreach> breaches)
    {
        CvaSample td = run.Samples[^1];
        LatLon point = run.Touchdown ?? td.Position;
        LatLon physical = new(run.Runway.ThresholdLatitude, run.Runway.ThresholdLongitude);
        double alongFt = GeoMath.AlongTrackDistanceNm(point, physical, run.Course) * GeoMath.FeetPerNm;
        double xteFt = GeoMath.SignedCrossTrackDistanceNm(point, physical, run.Course) * GeoMath.FeetPerNm;
        double tdzFt = GeoMath.AlongTrackDistanceNm(point, run.Threshold, run.Course) * GeoMath.FeetPerNm;
        CheckMin(breaches, "LandsOnClearedRunway", [(td, alongFt)], 0.0);
        CheckMax(breaches, "LandsOnClearedRunway", [(td, alongFt)], run.Runway.PavementLengthFt);
        CheckMax(breaches, "LandsOnClearedRunway", [(td, Math.Abs(xteFt))], run.Runway.WidthFt / 2.0);
        CheckMin(breaches, nameof(TouchdownZoneFt), [(td, tdzFt)], 0.0);
        CheckMax(breaches, nameof(TouchdownZoneFt), [(td, tdzFt)], TouchdownZoneFt);
        double distanceNm = run.Case.PatternLegsNm ?? run.Samples[0].DistNm;
        double maxSeconds = (distanceNm + TimeToTouchdownExtraNm) / run.VappKts * 3600.0 * TimeToTouchdownFactor;
        CheckMax(breaches, "TimeToTouchdownMax", [(td, td.Tick)], maxSeconds);
        int sink = run.Samples.FindLastIndex(s => !s.OnGround);
        if (sink >= 0)
        {
            CheckMax(breaches, nameof(TouchdownSinkFpmMax), [(run.Samples[sink], -run.Samples[sink].RateFpm)], TouchdownSinkFpmMax);
        }

        int crossing = run.Samples.FindIndex(s => !s.OnGround && (s.DistOutNm <= 0.0));
        if (crossing >= 0)
        {
            CheckMax(breaches, nameof(SimStabilizedVsiFpm), [(run.Samples[crossing], -run.Samples[crossing].RateFpm)], SimStabilizedVsiFpm);
        }
    }

    private static void JudgeBankAndDescent(CvaRun run, List<CvaBreach> breaches)
    {
        CvaLimits lim = run.Limits;
        int gate = GateIndex(run, lim.GateHeightAglFt);
        List<CvaSample> air = [.. Airborne(run)];
        IEnumerable<CvaSample> belowGate = gate < 0 ? [] : run.Samples.Skip(gate + 1).Where(s => !s.OnGround);
        CheckMax(breaches, nameof(MaxBankDeg), air.Select(s => (s, Math.Abs(s.BankDeg))), MaxBankDeg + BankRampAllowanceDeg);
        CheckMax(breaches, nameof(CvaLimits.MaxBankBelowGateDeg), belowGate.Select(s => (s, Math.Abs(s.BankDeg))), lim.MaxBankBelowGateDeg);
        IEnumerable<(CvaSample, double)> aboveGate = air.Where(s => s.AglFt > lim.GateHeightAglFt).Select(s => (s, -s.RateFpm));
        CheckMax(breaches, nameof(CvaLimits.MaxDescentFpmAboveGate), aboveGate, lim.MaxDescentFpmAboveGate);

        IEnumerable<(CvaSample, double)> below1000 = air.Where(s => s.AglFt <= Below1000AglFt).Select(s => (s, -s.RateFpm));
        CheckMax(breaches, nameof(CvaLimits.MaxDescentFpmBelow1000Agl), below1000, lim.MaxDescentFpmBelow1000Agl);
        CheckMax(breaches, nameof(NoClimbAfterGateFt), ClimbsAfter(belowGate), NoClimbAfterGateFt);
    }

    /// <summary>Each sample's height above the lowest altitude flown since the gate.</summary>
    private static IEnumerable<(CvaSample, double)> ClimbsAfter(IEnumerable<CvaSample> belowGate)
    {
        double lowest = double.MaxValue;
        foreach (CvaSample s in belowGate)
        {
            lowest = Math.Min(lowest, s.AglFt);
            yield return (s, s.AglFt - lowest);
        }
    }

    private static void JudgePath(CvaRun run, List<CvaBreach> breaches)
    {
        List<CvaSample> air = [.. Airborne(run)];
        IEnumerable<(CvaSample, double)> onFinal = air.Where(s =>
                (s.RateFpm < 0) && (s.DistOutNm > 0) && (s.DistNm <= NotBelowPathInsideNm) && (ConeAngleDeg(s) <= PapiConeDeg)
            )
            .Select(s => (s, s.AglFt - PathHeightFt(s.DistOutNm)));
        CheckMin(breaches, nameof(NotBelowPathInsideNm), onFinal, -NotBelowPathToleranceFt);
        IEnumerable<(CvaSample, double)> classC = air.Where(s => (s.ArpDistNm <= ClassCRadiusNm) && (s.AglFt <= ClassCCeilingAglFt))
            .Select(s => (s, Math.Round(s.IasKts)));
        CheckMax(breaches, nameof(ClassCSpeedKts), classC, ClassCSpeedKts);
    }

    /// <summary>
    /// Straight-in and angled joins low enough to be at pattern height: hold the issue altitude (less the margin) until
    /// within AlignmentTrackErrorDeg of the course. Pattern cases: hold it while flying away from the runway (track more
    /// than PatternDownwindTrackErrorDeg off the course) until abeam the approach end.
    /// </summary>
    private static void JudgeAltitudeBeforeAlignment(CvaRun run, List<CvaBreach> breaches)
    {
        double issueAgl = run.Samples[0].AglFt;
        IEnumerable<CvaSample> air = Airborne(run);
        if (run.Case.Pattern)
        {
            double floor = Math.Min(issueAgl, run.Limits.PatternCeilingAglFt) - PatternDescentMarginFt;
            IEnumerable<CvaSample> downwind = air.Where(s => (TrackError(run, s) > PatternDownwindTrackErrorDeg) && (s.DistOutNm < 0.0));
            CheckMin(breaches, "PatternAltitudeUntilAbeam", downwind.Select(s => (s, s.AglFt - floor)), 0.0);
        }
        else if (issueAgl <= run.Limits.PatternCeilingAglFt)
        {
            double floor = issueAgl - PatternDescentMarginFt;
            IEnumerable<CvaSample> unaligned = air.Where(s => TrackError(run, s) > AlignmentTrackErrorDeg);
            CheckMin(breaches, "DescentAfterAlignment", unaligned.Select(s => (s, s.AglFt - floor)), 0.0);
        }
    }

    private static void JudgeTurns(CvaRun run, List<CvaBreach> breaches)
    {
        CvaSample last = run.Samples[^1];
        if (!HasTurnAdvisory(run, last.Tick))
        {
            CheckMax(breaches, nameof(ExcessTurnDeg), [(last, TotalTurnDeg(run) - GeometricMinTurnDeg(run))], ExcessTurnDeg);
        }

        if ((LoopTick(run) is { } loopTick) && !HasTurnAdvisory(run, loopTick))
        {
            breaches.Add(new("No360WithoutAdvisory", $"No360WithoutAdvisory: a closed 360 at t+{loopTick}s with no pilot advisory before it"));
        }

        if (FindReversal(run) is { } reversal)
        {
            breaches.Add(Breach(nameof(ReversalDeg), reversal.Deg, ReversalDeg, reversal.Tick));
        }
    }

    private static double TotalTurnDeg(CvaRun run) => Turns(run).Sum(t => Math.Abs(t.Deg));

    /// <summary>The turn from the issue heading to a join point on short final, then onto the runway course.</summary>
    private static double GeometricMinTurnDeg(CvaRun run)
    {
        CvaSample issue = run.Samples[0];
        LatLon join = Locate(run, JoinReferenceNm, 0.0);
        TrueHeading toJoin = new(GeoMath.BearingTo(issue.Position, join));
        return new TrueHeading(issue.HeadingDeg).AbsAngleTo(toJoin) + toJoin.AbsAngleTo(run.Course);
    }

    /// <summary>The subject pilot said, after the clearance and by the tick, that it is turning for spacing (360, S-turns, orbit).</summary>
    private static bool HasTurnAdvisory(CvaRun run, int byTick) =>
        run.Transmissions.Any(m => m.Pilot && (m.Tick > 0) && (m.Tick <= byTick) && IsTurnAdvisory(m.Text));

    private static bool IsTurnAdvisory(string text) =>
        text.Contains("making a 360", StringComparison.OrdinalIgnoreCase)
        || text.Contains("360 for spacing", StringComparison.OrdinalIgnoreCase)
        || text.Contains("s-turns", StringComparison.OrdinalIgnoreCase)
        || text.Contains("orbit", StringComparison.OrdinalIgnoreCase)
        || text.Contains("s-turning", StringComparison.OrdinalIgnoreCase)
        || text.Contains("for spacing", StringComparison.OrdinalIgnoreCase)
        || text.Contains("fall in behind", StringComparison.OrdinalIgnoreCase);

    /// <summary>The tick at which the heading has turned a net 360 in one direction, or null.</summary>
    private static int? LoopTick(CvaRun run)
    {
        double sum = 0.0;
        double low = 0.0;
        double high = 0.0;
        foreach ((CvaSample s, double deg) in Turns(run))
        {
            sum += deg;
            low = Math.Min(low, sum);
            high = Math.Max(high, sum);
            if ((sum - low >= 360.0) || (high - sum >= 360.0))
            {
                return s.Tick;
            }
        }

        return null;
    }

    /// <summary>The turns flown, each a run of heading change in one direction with the sample it ends on.</summary>
    private static List<(double Deg, CvaSample End)> TurnRuns(CvaRun run)
    {
        List<(double Deg, CvaSample End)> runs = [];
        foreach ((CvaSample s, double deg) in Turns(run))
        {
            if ((runs.Count > 0) && (Math.Sign(runs[^1].Deg) == Math.Sign(deg)))
            {
                runs[^1] = (runs[^1].Deg + deg, s);
            }
            else
            {
                runs.Add((deg, s));
            }
        }

        return runs;
    }

    /// <summary>The first turn of more than ReversalDeg straight after one the other way, unless it is the turn onto final.</summary>
    private static (int Tick, double Deg)? FindReversal(CvaRun run)
    {
        List<(double Deg, CvaSample End)> runs = TurnRuns(run);
        for (int i = 1; i < runs.Count; i++)
        {
            double each = Math.Min(Math.Abs(runs[i - 1].Deg), Math.Abs(runs[i].Deg));
            CvaSample end = runs[i].End;
            bool ontoFinal = (TrackError(run, end) <= RollOutExemptionDeg) && (Math.Abs(end.XteNm) <= RollOutCenterlineNm);
            if ((each > ReversalDeg) && !ontoFinal)
            {
                return (end.Tick, each);
            }
        }

        return null;
    }

    private static void JudgeJoin(CvaRun run, List<CvaBreach> breaches)
    {
        if (FindCrossing(run) is { } crossing)
        {
            CvaSample at = run.Samples[crossing.Index];
            double limit = at.DistOutNm > OvershootJoinSplitNm ? run.Limits.CenterlineOvershootNmFar : run.Limits.CenterlineOvershootNmNear;
            if ((run.ParallelOffsetNm is { } parallel) && (Math.Sign(parallel) == crossing.FarSide))
            {
                limit = Math.Min(limit, Math.Abs(parallel) / 2.0);
            }

            IEnumerable<(CvaSample, double)> far = run
                .Samples.Skip(crossing.Index)
                .Where(s => !s.OnGround)
                .Select(s => (s, s.XteNm * crossing.FarSide));
            CheckMax(breaches, "CenterlineOvershootNm", far, limit);
        }

        if (FirstAligned(run) is { } aligned)
        {
            CheckMax(breaches, "JoinInsidePapiCone", [(aligned, ConeAngleDeg(aligned))], PapiConeDeg);
        }
    }

    /// <summary>
    /// The join: the first airborne sample before the threshold with the track within the gate's track error of the course,
    /// reached by the aircraft's own turn (a spawn already on the course is no join).
    /// </summary>
    private static CvaSample? FirstAligned(CvaRun run)
    {
        bool turnedOnto = false;
        foreach (CvaSample s in Airborne(run))
        {
            bool aligned = (s.DistOutNm > 0.0) && (TrackError(run, s) <= run.Limits.GateTrackErrorDeg);
            if (aligned && turnedOnto)
            {
                return s;
            }

            turnedOnto |= !aligned;
        }

        return null;
    }

    /// <summary>The first crossing of the extended centerline inbound, and the side (+1 right) the aircraft crossed to.</summary>
    private static (int Index, int FarSide)? FindCrossing(CvaRun run)
    {
        int side = 0;
        for (int i = 0; i < run.Samples.Count; i++)
        {
            CvaSample s = run.Samples[i];
            if (s.OnGround || (s.DistOutNm <= 0) || (TrackError(run, s) >= 90.0))
            {
                continue;
            }

            if ((side != 0) && (Math.Sign(s.XteNm) == -side))
            {
                return (i, -side);
            }

            side = Math.Abs(s.XteNm) > CenterlineSideToleranceNm ? Math.Sign(s.XteNm) : side;
        }

        return null;
    }

    /// <summary>
    /// An assigned heading is held until the turn onto the course has to start: the turn's lead distance (radius at the
    /// sampled speed and HeldHeadingTurnBankDeg, times tan of half the intercept) plus HeldHeadingMarginNm, measured along
    /// the assigned heading before the centerline.
    /// </summary>
    private static double TurnLeadNm(double speedKts, double interceptDeg)
    {
        double fps = speedKts * GeoMath.FeetPerNm / 3600.0;
        double radiusNm = fps * fps / (GravityFtPerSec2 * Math.Tan(HeldHeadingTurnBankDeg * Math.PI / 180.0)) / GeoMath.FeetPerNm;
        return radiusNm * Math.Tan(interceptDeg / 2.0 * Math.PI / 180.0);
    }

    private static void JudgeHeldHeading(CvaRun run, List<CvaBreach> breaches)
    {
        if (run.AssignedTrueHeadingDeg is not { } assignedDeg)
        {
            return;
        }

        TrueHeading assigned = new(assignedDeg);
        double interceptDeg = assigned.AbsAngleTo(run.Course);
        double sinIntercept = Math.Max(Math.Sin(interceptDeg * Math.PI / 180.0), 0.01);
        IEnumerable<(CvaSample, double)> held = Airborne(run)
            .TakeWhile(s => Math.Abs(s.XteNm) / sinIntercept > TurnLeadNm(s.GroundSpeedKts, interceptDeg) + HeldHeadingMarginNm)
            .Select(s => (s, assigned.AbsAngleTo(new TrueHeading(s.HeadingDeg))));
        CheckMax(breaches, "HeldAssignedHeading", held, HeldHeadingToleranceDeg);
    }

    /// <summary>
    /// A straight-in is within Vapp+StraightInSpeedAboveVappKts when it first passes StraightInSpeedCheckAglFt inbound; and no
    /// aircraft slows by more than its category's MaxDecelKtsPerSec (a rolling average) while descending on the 3 degree path below
    /// DecelCheckBelowAglFt.
    /// </summary>
    private static void JudgeSpeed(CvaRun run, List<CvaBreach> breaches)
    {
        int at = GateIndex(run, StraightInSpeedCheckAglFt);
        if (run.Case.StraightIn && (at > 0))
        {
            CvaSample s = run.Samples[at];
            CheckMax(breaches, nameof(StraightInSpeedAboveVappKts), [(s, s.IasKts - run.VappKts)], StraightInSpeedAboveVappKts);
        }

        CheckMax(breaches, nameof(CvaLimits.MaxDecelKtsPerSec), Decelerations(run), run.Limits.MaxDecelKtsPerSec);
    }

    /// <summary>
    /// The deceleration averaged over the DecelWindowSeconds ending on each sample, where every sample of the window is
    /// airborne and descending on the path (a one-second step at a leg change is not a breach).
    /// </summary>
    private static List<(CvaSample S, double V)> Decelerations(CvaRun run)
    {
        List<(CvaSample S, double V)> result = [];
        for (int i = DecelWindowSeconds; i < run.Samples.Count; i++)
        {
            List<CvaSample> window = run.Samples.GetRange(i - DecelWindowSeconds, DecelWindowSeconds + 1);
            if (window.All(s => !s.OnGround && OnPathDescending(s)))
            {
                result.Add((run.Samples[i], (window[0].IasKts - window[^1].IasKts) / DecelWindowSeconds));
            }
        }

        return result;
    }

    private static bool OnPathDescending(CvaSample s) =>
        (s.RateFpm < 0.0)
        && (s.AglFt < DecelCheckBelowAglFt)
        && (s.DistOutNm > 0.0)
        && (Math.Abs(s.AglFt - PathHeightFt(s.DistOutNm)) <= OnPathToleranceFt);

    /// <summary>
    /// A follower touches down only after the lead has left the runway, keeps the case's minimum spacing, and behind a
    /// heavier lead stays at or above the lead's flown path and lands beyond its touchdown point (AIM 7-4-6.b.1).
    /// </summary>
    private static void JudgeFollow(CvaRun run, List<CvaBreach> breaches)
    {
        if (run.LeadSamples.Count == 0)
        {
            return;
        }

        CvaSample last = run.Samples[^1];
        if ((run.Outcome == CvaOutcome.Landed) && (run.LeadTouchdown is null))
        {
            breaches.Add(new("LeadLandedFirst", $"LeadLandedFirst: the follower touched down at t+{last.Tick}s before the lead"));
        }

        if ((run.Outcome == CvaOutcome.Landed) && LeadOnRunwayAt(run, last.Tick))
        {
            breaches.Add(new("LeadClearedRunway", $"LeadClearedRunway: lead still on the runway at the touchdown, t+{last.Tick}s"));
        }

        if (run.Case.MinSpacingNm is { } minSpacing)
        {
            CheckMin(breaches, nameof(FollowSpacingMinNm), Spacing(run), minSpacing);
        }

        if (run.Case.StayAboveLead)
        {
            JudgeBehindHeavierLead(run, breaches);
        }
    }

    /// <summary>The follower's distance to the lead each second both are airborne.</summary>
    private static IEnumerable<(CvaSample, double)> Spacing(CvaRun run) =>
        run
            .Samples.Join(run.LeadSamples, s => s.Tick, l => l.Tick, (s, l) => (s, l))
            .Where(p => !p.s.OnGround && !p.l.OnGround)
            .Select(p => (p.s, GeoMath.DistanceNm(p.s.Position, p.l.Position)));

    private static void JudgeBehindHeavierLead(CvaRun run, List<CvaBreach> breaches)
    {
        List<CvaSample> leadAir = [.. run.LeadSamples.Where(l => !l.OnGround && (l.DistOutNm > 0.0))];
        IEnumerable<(CvaSample, double)> abovePath = Airborne(run)
            .Where(s => (s.DistOutNm > 0.0) && leadAir.Any(l => Math.Abs(l.DistOutNm - s.DistOutNm) <= 0.05))
            .Select(s => (s, s.AglFt - leadAir.MinBy(l => Math.Abs(l.DistOutNm - s.DistOutNm)).AglFt));
        CheckMin(breaches, "NotBelowLeadPath", abovePath, -NotBelowPathToleranceFt);
        if ((run.Outcome == CvaOutcome.Landed) && (run.Touchdown is { } touchdown) && (run.LeadTouchdown is { } leadTouchdown))
        {
            double beyondFt = GeoMath.AlongTrackDistanceNm(touchdown, leadTouchdown, run.Course) * GeoMath.FeetPerNm;
            CheckMin(breaches, "TouchdownBeyondLead", [(run.Samples[^1], beyondFt)], 0.0);
        }
    }

    // ---- reporting ----

    private static string Describe(CvaSample s) =>
        $"t+{s.Tick}s {s.Phase} agl={s.AglFt:F0} ias={s.IasKts:F0} vsi={s.VsiFpm:F0} rate={s.RateFpm:F0} hdg={s.HeadingDeg:F0} trk={s.TrackDeg:F0} "
        + $"bank={s.BankDeg:F1} xte={s.XteNm:F2} out={s.DistOutNm:F2} dist={s.DistNm:F2}";

    /// <summary>The track error of the straight intercept leg (or assigned heading) flown before the first aligned sample.</summary>
    private static double JoinAngleDeg(CvaRun run)
    {
        int alignedTick = FirstAligned(run)?.Tick ?? int.MaxValue;
        List<(CvaSample Sample, double Deg)> straight =
        [
            .. AllTurns(run).Where(t => (t.Sample.Tick < alignedTick) && (Math.Abs(t.Deg) < TurnNoiseDeg)),
        ];
        return straight.Count == 0 ? TrackError(run, run.Samples[0]) : TrackError(run, straight[^1].Sample);
    }

    private void WriteRun(CvaRun run)
    {
        _output.WriteLine($"case {run.Case.Id}: {run.Case.Name}; outcome {run.Outcome} {run.Detail}; Vapp {run.VappKts:F0} kt");
        if (run.Samples.Count == 0)
        {
            return;
        }

        if (run.LeadSamples.Count > 0)
        {
            _output.WriteLine(
                $"lead touchdown t+{run.LeadTouchdownTick?.ToString(CultureInfo.InvariantCulture) ?? "never"}s, runway exit "
                    + $"t+{run.LeadExitTick?.ToString(CultureInfo.InvariantCulture) ?? "never"}s"
            );
        }

        IEnumerable<CvaSample> air = Airborne(run).DefaultIfEmpty(run.Samples[0]);
        _output.WriteLine(
            $"minimum AGL over the route {air.Min(s => s.AglFt):F0} ft (terrain not checked); join angle {JoinAngleDeg(run):F0} deg; "
                + $"total turn {TotalTurnDeg(run):F0} deg vs geometric {GeometricMinTurnDeg(run):F0} deg"
        );
        foreach ((int tick, string text, bool pilot) in run.Transmissions)
        {
            _output.WriteLine($"  t+{tick}s {(pilot ? "pilot" : "warning")}: {text}");
        }

        int worstDecelTick = Decelerations(run).DefaultIfEmpty((S: run.Samples[0], V: 0.0)).MaxBy(d => d.V).S.Tick;
        int lastTick = run.Samples[^1].Tick;
        bool Traced(CvaSample s) =>
            (s.Tick % 10 == 0) || (Math.Abs(s.Tick - worstDecelTick) <= DecelWindowSeconds + 1) || (lastTick - s.Tick <= DecelWindowSeconds * 2);
        foreach (CvaSample s in run.Samples.Where(Traced))
        {
            _output.WriteLine("  " + Describe(s));
        }
    }
}
