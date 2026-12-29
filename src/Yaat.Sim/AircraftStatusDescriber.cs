using System.Globalization;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim;

/// <summary>Severity tier for an aircraft's one-line status, used to colour the Info column.</summary>
public enum AircraftStatusSeverity
{
    Normal,
    Warning,
    Critical,
}

/// <summary>
/// Where the pattern circuit an aircraft is flying ends, read from the phases ahead of it: back on the runway to go round
/// again (closed traffic), or out of the pattern on the crosswind or downwind leg (a pattern-exit departure).
/// </summary>
public enum CircuitEnd
{
    Closed,
    CrosswindExit,
    DownwindExit,
}

/// <summary>
/// The few status inputs that are not derivable from <see cref="AircraftState"/> alone and must be
/// supplied by the caller: whether a queued delay is active (server broadcast status string), whether
/// the scenario auto-clears landings, and the handoff peer's display label (sector code, which needs
/// ARTCC config to resolve). Pass <see cref="None"/> from contexts that don't track these (e.g. tick
/// recording of ground ops) — they only affect airborne / handoff edge cases.
/// </summary>
public readonly record struct AircraftStatusContext(bool IsDelayed, bool IsAutoClearedToLand, string? HandoffPeerLabel)
{
    public static AircraftStatusContext None => new(false, false, null);
}

/// <summary>
/// Produces the one-line human-readable status shown in the Aircraft List "Info" column from
/// <see cref="AircraftState"/>. This is a pure projection of sim state to text: the server computes
/// it once per broadcast (shipped in the aircraft DTO so the client just displays it) and tooling
/// (TickRecorder) calls it directly. There is exactly one implementation so all surfaces agree.
/// </summary>
public static class AircraftStatusDescriber
{
    /// <summary>The status text and its severity for <paramref name="ac"/>.</summary>
    public static (string Text, AircraftStatusSeverity Severity) Describe(AircraftState ac, AircraftStatusContext ctx) =>
        Describe(AircraftStatusView.FromState(ac, ctx));

    /// <summary>
    /// Status from an explicit input view. Exposed so the projection is unit-testable directly,
    /// without constructing a full <see cref="AircraftState"/> with phases.
    /// </summary>
    public static (string Text, AircraftStatusSeverity Severity) Describe(AircraftStatusView i)
    {
        if (i.IsLiveTraffic)
        {
            return (i.IsCoasting ? "LIVE CST" : "LIVE", AircraftStatusSeverity.Normal);
        }

        (string? normalText, AircraftStatusSeverity normalSeverity) = ComputeNormalStatus(i);

        (string Text, AircraftStatusSeverity Severity)? alert = CheckAlerts(i);
        if (alert is not null)
        {
            (string? alertText, AircraftStatusSeverity alertSeverity) = alert.Value;
            string combined = string.IsNullOrEmpty(normalText) ? alertText : $"{alertText} · {CapitalizeFirst(normalText)}";
            return (combined, alertSeverity);
        }

        return (CapitalizeFirst(normalText), normalSeverity);
    }

    /// <summary>
    /// The phase-driven (or no-phase) status text describing what the aircraft is doing, before any
    /// alert is considered. Not capitalized here: <see cref="Describe"/> capitalizes the first letter
    /// in both cases — when the status stands alone and when an alert is prepended — so each part of
    /// the composite reads as its own sentence (e.g. "No landing clnc · Final 28R").
    /// </summary>
    private static (string Text, AircraftStatusSeverity Severity) ComputeNormalStatus(AircraftStatusView i)
    {
        if (!string.IsNullOrEmpty(i.CurrentPhase))
        {
            (string? text, AircraftStatusSeverity severity) = ComputePhaseStatus(i);
            return (AppendHeadingIfAssigned(i, text, ShouldKeepHeadingSuffix(i.CurrentPhase)), severity);
        }

        (string Text, AircraftStatusSeverity Severity) noPhase = ComputeNoPhaseStatus(i);
        return (AppendPendingClearance(i, AppendHeadingIfAssigned(i, noPhase.Text, keep: true)), noPhase.Severity);
    }

    /// <summary>
    /// A clearance pre-issued for a pattern entry that is still queued has no phase to describe it yet,
    /// so surface it alongside the aircraft's en-route status — otherwise the RPO has no standing
    /// reminder that the aircraft is already cleared for the approach it hasn't started.
    /// </summary>
    private static string AppendPendingClearance(AircraftStatusView i, string text)
    {
        if (string.IsNullOrEmpty(i.PendingLandingClearance))
        {
            return text;
        }

        string runway = string.IsNullOrEmpty(i.PendingLandingClearanceRunway) ? "" : $" {i.PendingLandingClearanceRunway}";
        string armed = $"{i.PendingLandingClearance}{runway} armed";
        return string.IsNullOrEmpty(text) ? armed : $"{text}, {armed}";
    }

    /// <summary>
    /// Explicit status inputs, mirroring the AircraftState-derived fields the Info column reads.
    /// Public so the projection can be unit-tested directly; <see cref="FromState"/> builds it from
    /// an <see cref="AircraftState"/> and tests construct it with an object initializer.
    /// </summary>
    public sealed record AircraftStatusView
    {
        public string CurrentPhase { get; init; } = "";
        public bool IsOnGround { get; init; }

        /// <summary>A shadow of real traffic: nothing the sim does describes it, so the status is just LIVE (or LIVE CST while coasting).</summary>
        public bool IsLiveTraffic { get; init; }
        public bool IsCoasting { get; init; }
        public double GroundSpeed { get; init; }
        public double VerticalSpeed { get; init; }
        public double Altitude { get; init; }
        public string AssignedRunway { get; init; } = "";
        public string ClearedRunway { get; init; } = "";
        public string DepartureRunway { get; init; } = "";

        /// <summary>
        /// Runway the aircraft lines up / takes off on. Equals <see cref="AssignedRunway"/>
        /// except for cross-runway closed traffic, where it is the departure runway while
        /// AssignedRunway holds the pattern runway. Used by the lineup/takeoff status text.
        /// </summary>
        public string LineupRunway { get; init; } = "";
        public string? CrossingRunwayId { get; init; }
        public string? ExitingRunwayId { get; init; }

        /// <summary>
        /// The other runway an aircraft that has not cleared <see cref="ExitingRunwayId"/> holds short of (an exit or a <c>CLRWY</c>
        /// stopped with the nose at that runway's line and the tail inside this one's), or null.
        /// </summary>
        public string? HeldShortOfRunway { get; init; }
        public string CurrentTaxiway { get; init; } = "";
        public string TaxiRoute { get; init; } = "";
        public string ParkingSpot { get; init; } = "";

        /// <summary>
        /// The aircraft's push off its stand has not moved it and waits there for an aircraft in its path
        /// (<see cref="StandPresence.PushWaitsOnStand"/> with a non-empty <see cref="AircraftGroundOps.TowWaitsFor"/>).
        /// </summary>
        public bool PushWaitsOnStand { get; init; }

        public string PatternDirection { get; init; } = "";

        /// <summary>
        /// The circuit's side with PhaseRunner's precedence: the persistent pattern direction (MLT/MRT) wins over the transient
        /// side a single pattern entry stamped, so a touch-and-go under left closed traffic names the left circuit after an ERB.
        /// Empty when neither is set.
        /// </summary>
        public string CircuitTrafficDirection { get; init; } = "";
        public string? PatternEntryKind { get; init; }
        public string LandingClearance { get; init; } = "";

        /// <summary>
        /// Command verb of a clearance pre-issued for a pattern entry that is still queued ("CLAND",
        /// "TG", "SG", "LA", "COPT"), or empty. Distinct from <see cref="LandingClearance"/>, which means
        /// the aircraft is actually cleared on a circuit it is already flying.
        /// </summary>
        public string PendingLandingClearance { get; init; } = "";

        /// <summary>Runway the pre-issued clearance names, or empty when it adopts whatever the entry builds.</summary>
        public string PendingLandingClearanceRunway { get; init; } = "";

        public bool IsAutoClearedToLand { get; init; }
        public string? HandoffPeer { get; init; }
        public string? HandoffPeerSectorCode { get; init; }
        public string? ActiveSidId { get; init; }
        public string? ActiveStarId { get; init; }

        /// <summary>A climb via is in force on the active SID, so a climbing aircraft's status leads with "CVIA {SID}".</summary>
        public bool SidViaMode { get; init; }

        /// <summary>A descend via is in force on the active STAR, so a descending aircraft's status leads with "DVIA {STAR}".</summary>
        public bool StarViaMode { get; init; }

        public string? ActiveApproachId { get; init; }
        public string? NavigatingTo { get; init; }
        public string? FollowingCallsign { get; init; }
        public double? AssignedAltitude { get; init; }
        public MagneticHeading? AssignedHeading { get; init; }

        /// <summary>Climb target altitude (feet MSL) while in the InitialClimb phase; drives the "↑ {alt}" departure suffix.</summary>
        public double? TargetAltitude { get; init; }

        /// <summary>Departure clearance retained by the InitialClimb phase; drives the departure lateral descriptor.</summary>
        public DepartureInstruction? Departure { get; init; }

        /// <summary>
        /// Departure clearance the line-up, lined-up-and-waiting or takeoff phase holds before the initial climb: what the
        /// aircraft will do once airborne. Null until a takeoff clearance names it.
        /// </summary>
        public DepartureInstruction? DepartureIntent { get; init; }

        /// <summary>Where the circuit the aircraft is flying ends, or null when it is not in a circuit that cycles or exits.</summary>
        public CircuitEnd? CircuitEnd { get; init; }
        public int NavigationRouteCount { get; init; }

        /// <summary>
        /// True when the route holds only the clearance-limit direct (<see cref="ControlTargets.HasRouteToFly"/> false with
        /// a route): the cleared navigation is done, though the route still shows the direct.
        /// </summary>
        public bool OnlyClearanceLimitDirect { get; init; }

        public string NavigationRouteDisplay { get; init; } = "";
        public bool IsDelayed { get; init; }

        /// <summary>
        /// 1-based position in the departure line at this aircraft's runway hold-short node, or 0 when
        /// not in a countable line. Appended as "(#N)" to the taxi and holding-short-of-runway status so
        /// a trailing departure reads "#2 in line" instead of a bare "taxi to RWY". Computed by
        /// <see cref="RunwayDepartureQueue"/>.
        /// </summary>
        public int RunwayQueuePosition { get; init; }

        /// <summary>
        /// Taxiway the aircraft enters the runway from when it is queued for an intersection departure
        /// (e.g. "E"), empty for a full-length departure or when not in a line. Shown as "@ E" beside the
        /// runway, matching the ground datablock's "28R@E". Computed by <see cref="RunwayDepartureQueue"/>.
        /// </summary>
        public string RunwayQueueIntersection { get; init; } = "";

        public static AircraftStatusView FromState(AircraftState ac, AircraftStatusContext ctx)
        {
            List<string> navNames = BuildNavigationRoute(ac.Targets);
            return new AircraftStatusView
            {
                CurrentPhase = ac.Phases?.CurrentPhase?.Name ?? "",
                IsOnGround = ac.IsOnGround,
                IsLiveTraffic = ac.IsShadow,
                IsCoasting = ac.LiveTraffic?.IsCoasting ?? false,
                GroundSpeed = ac.GroundSpeed,
                VerticalSpeed = ac.VerticalSpeed,
                Altitude = ac.Altitude,
                AssignedRunway = RunwayIdentifier.ToDisplayDesignator(ac.Phases?.AssignedRunway?.Designator ?? ""),
                ClearedRunway = RunwayIdentifier.ToDisplayDesignator(ac.Phases?.ClearedRunwayId ?? ""),
                DepartureRunway = RunwayIdentifier.ToDisplayDesignator(ac.Procedure.DepartureRunway ?? ""),
                LineupRunway = RunwayIdentifier.ToDisplayDesignator(
                    ac.Phases?.DepartureRunway?.Designator ?? ac.Phases?.AssignedRunway?.Designator ?? ""
                ),
                CrossingRunwayId = ExtractCrossingRunwayId(ac.Phases) is { } crossing ? RunwayIdentifier.ToDisplayDesignator(crossing) : null,
                ExitingRunwayId = ExtractExitingRunwayId(ac.Phases) is { } exiting ? RunwayIdentifier.ToDisplayDesignator(exiting) : null,
                HeldShortOfRunway = ExtractHeldShortOfRunway(ac.Phases) is { } other ? RunwayIdentifier.ToDisplayDesignator(other) : null,
                CurrentTaxiway = ac.Ground.CurrentTaxiway ?? "",
                TaxiRoute = ac.ActiveOrStoredTaxiRoute?.FormatTaxiwaySequence() ?? "",
                ParkingSpot = ac.Ground.ParkingSpot ?? "",
                PushWaitsOnStand = StandPresence.PushWaitsOnStandForAircraft(ac),
                PatternDirection = ac.Phases?.TrafficDirection?.ToString() ?? "",
                CircuitTrafficDirection = (ac.Pattern.TrafficDirection ?? ac.Phases?.TrafficDirection)?.ToString() ?? "",
                PatternEntryKind = ExtractPatternEntryKind(ac.Phases),
                LandingClearance = ac.Phases?.LandingClearance?.ToString() ?? "",
                PendingLandingClearance = PendingClearanceVerb(ac.Pattern.PendingLandingClearance?.Clearance),
                PendingLandingClearanceRunway = RunwayIdentifier.ToDisplayDesignator(ac.Pattern.PendingLandingClearance?.RunwayId ?? ""),
                IsAutoClearedToLand = ctx.IsAutoClearedToLand,
                HandoffPeer = ac.Track.HandoffPeer?.Callsign,
                HandoffPeerSectorCode = ctx.HandoffPeerLabel,
                ActiveSidId = ac.Procedure.ActiveSidId ?? PendingDepartureSidId(ac.Phases),
                ActiveStarId = ac.Procedure.ActiveStarId,
                SidViaMode = ac.Procedure.SidViaMode,
                StarViaMode = ac.Procedure.StarViaMode,
                ActiveApproachId = ac.Phases?.ActiveApproach?.ApproachId,
                NavigatingTo = navNames.Count > 0 ? navNames[0] : "",
                FollowingCallsign = ac.Approach.FollowingCallsign,
                AssignedAltitude = ac.Targets.AssignedAltitude,
                AssignedHeading = ac.Targets.AssignedMagneticHeading,
                TargetAltitude = ac.Targets.TargetAltitude,
                Departure = (ac.Phases?.CurrentPhase as InitialClimbPhase)?.Departure,
                DepartureIntent = ExtractDepartureIntent(ac.Phases),
                CircuitEnd = ExtractCircuitEnd(ac),
                NavigationRouteCount = navNames.Count,
                OnlyClearanceLimitDirect = (ac.Targets.NavigationRoute.Count > 0) && !ac.Targets.HasRouteToFly,
                NavigationRouteDisplay = string.Join(" ", navNames),
                IsDelayed = ctx.IsDelayed,
                RunwayQueuePosition = ac.Ground.RunwayQueuePosition,
                RunwayQueueIntersection = ac.Ground.RunwayQueueIntersection,
            };
        }
    }

    private static (string Text, AircraftStatusSeverity Severity)? CheckAlerts(AircraftStatusView i)
    {
        if (i.CurrentPhase is "FinalApproach" && string.IsNullOrEmpty(i.LandingClearance) && !i.IsAutoClearedToLand)
        {
            return ("No landing clnc", AircraftStatusSeverity.Critical);
        }

        if (i.CurrentPhase is "Landing" or "Landing-H" && string.IsNullOrEmpty(i.LandingClearance) && !i.IsAutoClearedToLand)
        {
            return ("Landing — no clnc!", AircraftStatusSeverity.Critical);
        }

        if (!string.IsNullOrEmpty(i.HandoffPeer))
        {
            string target = i.HandoffPeerSectorCode ?? i.HandoffPeer;
            return ($"HO → {target}", AircraftStatusSeverity.Warning);
        }

        if (
            !i.IsOnGround
            && string.IsNullOrEmpty(i.CurrentPhase)
            && string.IsNullOrEmpty(i.ActiveSidId)
            && string.IsNullOrEmpty(i.ActiveStarId)
            && !i.AssignedAltitude.HasValue
            && !i.AssignedHeading.HasValue
            && ((i.NavigationRouteCount == 0) || i.OnlyClearanceLimitDirect)
            && !i.IsDelayed
        )
        {
            return ("No altitude asgn", AircraftStatusSeverity.Warning);
        }

        return null;
    }

    private static (string Text, AircraftStatusSeverity Severity) ComputePhaseStatus(AircraftStatusView i)
    {
        string dir = string.IsNullOrEmpty(i.PatternDirection) ? "" : i.PatternDirection.ToLowerInvariant();
        // Runway the aircraft lines up / takes off on. Equals AssignedRunway except for
        // cross-runway closed traffic. Fall back to AssignedRunway for partial views.
        string lineupRwy = string.IsNullOrEmpty(i.LineupRunway) ? i.AssignedRunway : i.LineupRunway;
        string text = i.CurrentPhase switch
        {
            "At Parking" => string.IsNullOrEmpty(i.ParkingSpot) ? "at parking" : $"at parking {i.ParkingSpot}",
            "Pushback" => i.PushWaitsOnStand ? "waiting to push" : "pushing back",
            "Holding In Position" when (!string.IsNullOrEmpty(i.HeldShortOfRunway)) || (!string.IsNullOrEmpty(i.ExitingRunwayId)) =>
                FormatHeldShortNotClearStatus(i),
            "Holding After Pushback" or "Holding In Position" => "holding position",
            "Holding After Exit" => FormatHoldingAfterExitStatus(i),
            "Taxiing" => FormatTaxiStatus(i),
            "AirTaxi" => string.IsNullOrEmpty(i.AssignedRunway) ? "air taxi" : $"air taxi to {i.AssignedRunway}",
            "Crossing Runway" => FormatCrossingRunwayStatus(i),
            "LiningUp" => AppendDepartureIntent(i, $"lining up {lineupRwy}"),
            "LinedUpAndWaiting" => AppendDepartureIntent(i, $"LUAW {lineupRwy}"),
            "Takeoff" or "Takeoff-H" => AppendDepartureIntent(i, $"takeoff {lineupRwy}"),
            "Rejected Takeoff" => $"rejecting takeoff {lineupRwy}",
            "InitialClimb" => FormatInitialClimbStatus(i),
            "InterceptCourse" => string.IsNullOrEmpty(i.ActiveApproachId) ? "intercepting course" : $"intercepting {i.ActiveApproachId}",
            "ApproachNav" => FormatApproachNavStatus(i),
            "HoldingPattern" or "HoldingAtFix" => string.IsNullOrEmpty(i.NavigatingTo) ? "holding" : $"holding at {i.NavigatingTo}",
            "ProceedToFix" => string.IsNullOrEmpty(i.NavigatingTo) ? "proceeding to fix" : $"proceeding to {i.NavigatingTo}",
            "FinalApproach" => FormatFinalApproachStatus(i),
            "Pattern Entry" => FormatPatternEntryStatus(i),
            "Upwind" or "Crosswind" or "Downwind" or "Base" => AppendCircuitEnd(
                i,
                dir,
                JoinNonEmpty(dir, i.CurrentPhase.ToLowerInvariant(), i.AssignedRunway)
            ),
            "PatternExit" => FormatPatternExitStatus(i, dir),
            "MidfieldCrossing" => $"midfield crossing {i.AssignedRunway}",
            "Landing" or "Landing-H" => $"landing {(string.IsNullOrEmpty(i.ClearedRunway) ? i.AssignedRunway : i.ClearedRunway)}",
            "Approach-H" => string.IsNullOrEmpty(i.ParkingSpot) ? "inbound to spot" : $"inbound to {i.ParkingSpot}",
            "Runway Exit" => FormatRunwayExitStatus(i),
            "TouchAndGo" => AppendCircuitTraffic(i, $"touch-and-go {i.ClearedRunway}"),
            "StopAndGo" => AppendCircuitTraffic(i, $"stop-and-go {i.ClearedRunway}"),
            "LowApproach" => AppendCircuitTraffic(i, $"low approach {i.ClearedRunway}"),
            "GoAround" => $"go-around {(string.IsNullOrEmpty(i.ClearedRunway) ? i.AssignedRunway : i.ClearedRunway)}",
            "HPP-L" or "HPP-R" or "HPP" => "hold present position",
            "S-Turns" => "s-turns",
            "DepartureProcedure" => FormatDepartureProcedureStatus(i),
            "ProcedureTurn" => JoinNonEmpty("procedure turn", i.ActiveApproachId),
            "TeardropReentry" => JoinNonEmpty("teardrop to", dir, "downwind", i.AssignedRunway),
            "LevelBelowBravo" => "level below Class B",
            "LevelBelowCharlie" => "level below Class C",
            "HoldOutsideBravo" => "holding outside Class B",
            "HoldOutsideCharlie" => "holding outside Class C",
            "Clearing Runway" => JoinNonEmpty("clearing runway", i.AssignedRunway),
            "VFR Follow" => string.IsNullOrEmpty(i.FollowingCallsign) ? "VFR follow" : $"following {i.FollowingCallsign}",
            _ => FormatFallbackPhase(i),
        };

        if (!string.IsNullOrEmpty(i.FollowingCallsign) && i.CurrentPhase != "VFR Follow")
        {
            text = $"following {i.FollowingCallsign} → {text}";
        }

        return (text, AircraftStatusSeverity.Normal);
    }

    private static string FormatPatternEntryStatus(AircraftStatusView i)
    {
        string dir = string.IsNullOrEmpty(i.PatternDirection) ? "" : i.PatternDirection.ToLowerInvariant();
        string rwy = i.AssignedRunway;

        return i.PatternEntryKind switch
        {
            "Direct" => JoinNonEmpty("direct", dir, "downwind", rwy),
            "FortyFive" => JoinNonEmpty("45 to", dir, "downwind", rwy),
            "Crosswind" => JoinNonEmpty("crosswind to", dir, "downwind", rwy),
            "Midfield" => JoinNonEmpty("midfield to", dir, "downwind", rwy),
            "Upwind" => JoinNonEmpty("upwind entry", rwy),
            "Base" => JoinNonEmpty(dir, "base entry", rwy),
            "Final" => JoinNonEmpty("straight-in", rwy),
            _ => JoinNonEmpty(dir, "pattern entry", rwy),
        };
    }

    private static string JoinNonEmpty(params string?[] parts) => string.Join(" ", parts.Where(p => !string.IsNullOrEmpty(p)));

    private static string FormatCrossingRunwayStatus(AircraftStatusView i)
    {
        string rwy = string.IsNullOrEmpty(i.CrossingRunwayId) ? i.AssignedRunway : i.CrossingRunwayId;
        return string.IsNullOrEmpty(rwy) ? "crossing runway" : $"crossing runway {rwy}";
    }

    /// <summary>
    /// "holding short of 28L on K, not clear of 28R": stopped with the nose at another runway's line, the tail inside this one's;
    /// "on K, not clear of 28R" when no other runway is held short of (the nose already past its line).
    /// </summary>
    private static string FormatHeldShortNotClearStatus(AircraftStatusView i)
    {
        string rwy = string.IsNullOrEmpty(i.ExitingRunwayId) ? i.AssignedRunway : i.ExitingRunwayId;
        string notClear = string.IsNullOrEmpty(rwy) ? "not clear of the runway" : $"not clear of {rwy}";
        string? where = string.IsNullOrEmpty(i.CurrentTaxiway) ? null : $"on {i.CurrentTaxiway}";
        string? heldShort = string.IsNullOrEmpty(i.HeldShortOfRunway) ? null : $"holding short of {i.HeldShortOfRunway}";
        string place = JoinNonEmpty(heldShort, where);
        return string.IsNullOrEmpty(place) ? notClear : $"{place}, {notClear}";
    }

    private static string FormatHoldingAfterExitStatus(AircraftStatusView i)
    {
        if (!string.IsNullOrEmpty(i.HeldShortOfRunway))
        {
            return FormatHeldShortNotClearStatus(i);
        }

        string rwy = string.IsNullOrEmpty(i.ExitingRunwayId) ? i.AssignedRunway : i.ExitingRunwayId;
        if (string.IsNullOrEmpty(rwy))
        {
            return "clear of runway";
        }
        if (!string.IsNullOrEmpty(i.CurrentTaxiway))
        {
            return $"clear of runway {rwy} via {i.CurrentTaxiway}";
        }
        return $"clear of runway {rwy}";
    }

    private static string FormatRunwayExitStatus(AircraftStatusView i)
    {
        string rwy = string.IsNullOrEmpty(i.ExitingRunwayId) ? i.AssignedRunway : i.ExitingRunwayId;
        if (string.IsNullOrEmpty(rwy))
        {
            return "exiting runway";
        }
        if (!string.IsNullOrEmpty(i.CurrentTaxiway))
        {
            return $"exiting runway {rwy} via {i.CurrentTaxiway}";
        }
        return $"exiting runway {rwy}";
    }

    private static string FormatTaxiStatus(AircraftStatusView i)
    {
        string baseText = string.IsNullOrEmpty(i.AssignedRunway) ? "taxiing" : $"taxi to RWY {i.AssignedRunway}";
        if (!string.IsNullOrEmpty(i.AssignedRunway) && !string.IsNullOrEmpty(i.RunwayQueueIntersection))
        {
            baseText = $"{baseText} @ {i.RunwayQueueIntersection}";
        }
        if (!string.IsNullOrEmpty(i.TaxiRoute))
        {
            baseText = $"{baseText} via {i.TaxiRoute}";
        }
        return AppendQueuePosition(baseText, i.RunwayQueuePosition);
    }

    /// <summary>
    /// Appends the departure-line ordinal ("(#2)") when the aircraft is in a countable line, so a
    /// trailing departure reads its position instead of a bare "taxi to RWY". No-op at position 0.
    /// </summary>
    private static string AppendQueuePosition(string text, int position) => position > 0 ? $"{text} (#{position})" : text;

    private static string FormatInitialClimbStatus(AircraftStatusView i)
    {
        // An on-runway spawn never sets the procedure's departure runway; the runway it lined up on is the one it left.
        string runway = string.IsNullOrEmpty(i.DepartureRunway) ? i.LineupRunway : i.DepartureRunway;
        string text = JoinNonEmpty("departing", runway);
        string lateral = FormatDepartureLateral(i);
        if (!string.IsNullOrEmpty(lateral))
        {
            text = $"{text}, {lateral}";
        }
        if (i.TargetAltitude.HasValue)
        {
            text = $"{text}, ↑ {FormatAltitudeCompact(i.TargetAltitude.Value)}";
        }
        return text;
    }

    /// <summary>
    /// The lateral half of the departure status: where the aircraft is going after takeoff. SID takes
    /// precedence; a set <see cref="AircraftStatusView.PatternDirection"/> means closed traffic (this
    /// survives snapshot restore, unlike the instruction type); otherwise the retained
    /// <see cref="DepartureInstruction"/> is matched. A <see cref="DefaultDeparture"/> with a loaded
    /// route fix is IFR ("→ {fix}"); without one it is VFR runway heading.
    /// </summary>
    private static string FormatDepartureLateral(AircraftStatusView i)
    {
        if (!string.IsNullOrEmpty(i.ActiveSidId))
        {
            return i.ActiveSidId;
        }
        if (!string.IsNullOrEmpty(i.PatternDirection))
        {
            return $"{i.PatternDirection.ToLowerInvariant()} traffic";
        }

        return FormatInstructionLateral(i, i.Departure);
    }

    /// <summary>Where a retained departure instruction takes the aircraft after takeoff, with no SID or pattern in force.</summary>
    private static string FormatInstructionLateral(AircraftStatusView i, DepartureInstruction? departure) =>
        departure switch
        {
            ClosedTrafficDeparture ct => $"{ct.Direction.ToString().ToLowerInvariant()} traffic",
            PatternExitDeparture pe => $"{pe.Direction.ToString().ToLowerInvariant()} {pe.ExitLeg.ToString().ToLowerInvariant()} dep",
            OnCourseDeparture => "on course",
            DirectFixDeparture d => $"→ {d.FixName}",
            FlyHeadingDeparture fh => FormatHeadingLateral(fh.Direction, fh.MagneticHeading),
            RelativeTurnDeparture rt => $"{rt.Direction.ToString().ToLowerInvariant()} turn {rt.Degrees}°",
            RunwayHeadingDeparture => "runway heading",
            OdpDeparture { InitialHeading: { } h } odp =>
                $"ODP {RunwayIdentifier.ToDisplayDesignator(odp.Runway)}{OdpTurnRules.TokenSuffix(odp.Turn)}, " + FormatHeadingLateral(null, h),
            OdpDeparture odp => $"ODP {RunwayIdentifier.ToDisplayDesignator(odp.Runway)}{OdpTurnRules.TokenSuffix(odp.Turn)}",
            VcoaDeparture vcoa => $"VCOA {RunwayIdentifier.ToDisplayDesignator(vcoa.Runway)}{OdpTurnRules.TokenSuffix(vcoa.Turn)}",
            DefaultDeparture => string.IsNullOrEmpty(i.NavigatingTo) ? "runway heading" : $"→ {i.NavigatingTo}",
            null => !string.IsNullOrEmpty(i.NavigatingTo) ? $"→ {i.NavigatingTo}"
            : i.AssignedHeading.HasValue ? $"hdg {i.AssignedHeading.Value.ToDisplayString()}"
            : "",
            _ => "",
        };

    /// <summary>
    /// The departure a lining-up, lined-up or rolling aircraft is cleared for, after its runway: "takeoff 28R, right
    /// crosswind dep". Nothing until a takeoff clearance names the departure. A circuit departure reads from the instruction
    /// (the pattern direction alone cannot tell closed traffic from an exit); otherwise the SID leads, as in the climb.
    /// </summary>
    private static string AppendDepartureIntent(AircraftStatusView i, string text)
    {
        string intent = i.DepartureIntent switch
        {
            null => "",
            _ when !string.IsNullOrEmpty(i.ActiveSidId) => i.ActiveSidId,
            _ => FormatInstructionLateral(i, i.DepartureIntent),
        };
        return string.IsNullOrEmpty(intent) ? text : $"{text}, {intent}";
    }

    /// <summary>
    /// A pattern leg's circuit end after the leg: "right upwind 28R, closed traffic" for a circuit that comes back to the
    /// runway, "left upwind 28L, left downwind dep" for one that leaves the pattern.
    /// </summary>
    private static string AppendCircuitEnd(AircraftStatusView i, string dir, string text) =>
        i.CircuitEnd switch
        {
            CircuitEnd.CrosswindExit => $"{text}, {JoinNonEmpty(dir, "crosswind dep")}",
            CircuitEnd.DownwindExit => $"{text}, {JoinNonEmpty(dir, "downwind dep")}",
            _ => AppendClosedTraffic(i, text),
        };

    /// <summary>
    /// A touch-and-go, stop-and-go or low approach that goes round again names the traffic it re-enters: ", right traffic".
    /// The side is the circuit's own (<see cref="AircraftStatusView.CircuitTrafficDirection"/>), not the transient one an entry
    /// stamp left on this circuit, so an ERB under left closed traffic still re-enters left.
    /// </summary>
    private static string AppendCircuitTraffic(AircraftStatusView i, string text)
    {
        string dir = string.IsNullOrEmpty(i.CircuitTrafficDirection) ? "" : i.CircuitTrafficDirection.ToLowerInvariant();
        return ((i.CircuitEnd == CircuitEnd.Closed) && (!string.IsNullOrEmpty(dir))) ? $"{text}, {dir} traffic" : text;
    }

    /// <summary>"exit left downwind 28L ↑ 2,500": the leg the aircraft leaves the pattern on, and the climb it keeps.</summary>
    private static string FormatPatternExitStatus(AircraftStatusView i, string dir)
    {
        string leg = i.CircuitEnd switch
        {
            CircuitEnd.CrosswindExit => "crosswind",
            CircuitEnd.DownwindExit => "downwind",
            _ => "pattern",
        };
        string text = JoinNonEmpty("exit", dir, leg, i.AssignedRunway);
        return i.TargetAltitude.HasValue ? $"{text} ↑ {FormatAltitudeCompact(i.TargetAltitude.Value)}" : text;
    }

    /// <summary>"CNDEL6 departure, ↑ 5,000": the typed-leg SID the aircraft flies, and its climb.</summary>
    private static string FormatDepartureProcedureStatus(AircraftStatusView i)
    {
        string text = string.IsNullOrEmpty(i.ActiveSidId) ? "departure procedure" : $"{i.ActiveSidId} departure";
        return i.TargetAltitude.HasValue ? $"{text}, ↑ {FormatAltitudeCompact(i.TargetAltitude.Value)}" : text;
    }

    /// <summary>"right 360" for a TurnR360 phase, "left 270" for TurnL270; any other turn phase reads "turning".</summary>
    private static string FormatTurnPhase(string phase)
    {
        if ((phase.Length < 6) || !phase[5..].All(char.IsAsciiDigit))
        {
            return "turning";
        }

        return phase[4] switch
        {
            'L' => $"left {phase[5..]}",
            'R' => $"right {phase[5..]}",
            _ => "turning",
        };
    }

    private static string FormatHeadingLateral(TurnDirection? dir, MagneticHeading hdg) =>
        dir is null ? $"hdg {hdg.ToDisplayString()}" : $"{dir.ToString()!.ToLowerInvariant()} turn hdg {hdg.ToDisplayString()}";

    private static string FormatApproachNavStatus(AircraftStatusView i)
    {
        string text = i.ActiveApproachId ?? "";
        if (i.NavigationRouteCount > 0)
        {
            text = $"{text} → {i.NavigationRouteDisplay}";
        }
        return text;
    }

    private static string FormatFinalApproachStatus(AircraftStatusView i)
    {
        if (!string.IsNullOrEmpty(i.ActiveApproachId))
        {
            return AppendClosedTraffic(i, $"{i.ActiveApproachId} final");
        }
        string rwy = string.IsNullOrEmpty(i.ClearedRunway) ? i.AssignedRunway : i.ClearedRunway;
        return AppendClosedTraffic(i, $"final {rwy}");
    }

    /// <summary>The final leg of a closed-traffic circuit names the circuit like every other leg: "Final 28R, closed traffic".</summary>
    private static string AppendClosedTraffic(AircraftStatusView i, string text) =>
        i.CircuitEnd == CircuitEnd.Closed ? $"{text}, closed traffic" : text;

    private static string FormatFallbackPhase(AircraftStatusView i)
    {
        if (i.CurrentPhase.StartsWith("Holding Short", StringComparison.Ordinal))
        {
            string target = i.CurrentPhase.Length > 14 ? i.CurrentPhase[14..] : "";
            if (string.IsNullOrEmpty(target))
            {
                return "holding short";
            }
            string twy = i.CurrentTaxiway;
            if (target.StartsWith("spot ", StringComparison.Ordinal))
            {
                return string.IsNullOrEmpty(twy) ? $"holding short of {target}" : $"holding short of {target} on {twy}";
            }
            target = RunwayIdentifier.ToDisplayDesignator(target);
            bool isRunway = char.IsDigit(target[0]);
            if (isRunway)
            {
                // A departure in the queue names its entry point the same way the ground datablock does:
                // the taxiway for an intersection departure, nothing at all for a full-length one. Aircraft
                // holding short to cross keep the plain "where it is stopped" taxiway.
                string entry = i.RunwayQueuePosition > 0 ? i.RunwayQueueIntersection : twy;
                string runwayHold = string.IsNullOrEmpty(entry) ? $"holding short {target}" : $"holding short {target} @ {entry}";
                return AppendQueuePosition(runwayHold, i.RunwayQueuePosition);
            }
            return string.IsNullOrEmpty(twy) ? $"holding short of {target}" : $"holding short of {target} on {twy}";
        }

        if (i.CurrentPhase.StartsWith("Following ", StringComparison.Ordinal))
        {
            // A follower holds its place in the departure line, so it carries the ordinal like every other
            // ground state that shows one — without it the aircraft behind would read as next up.
            return AppendQueuePosition("following " + i.CurrentPhase[10..], i.RunwayQueuePosition);
        }

        if (i.CurrentPhase.StartsWith("Turn", StringComparison.Ordinal))
        {
            return FormatTurnPhase(i.CurrentPhase);
        }

        return i.CurrentPhase;
    }

    private static bool ShouldKeepHeadingSuffix(string phase)
    {
        return phase switch
        {
            "ProceedToFix" or "InterceptCourse" or "HoldingPattern" or "HoldingAtFix" => true,
            _ when phase.StartsWith("Turn", StringComparison.Ordinal) => true,
            _ => false,
        };
    }

    /// <summary>The command verb an RPO typed for a pre-issued clearance, for the Info column.</summary>
    private static string PendingClearanceVerb(ClearanceType? clearance) =>
        clearance switch
        {
            ClearanceType.ClearedToLand => "CLAND",
            ClearanceType.ClearedTouchAndGo => "TG",
            ClearanceType.ClearedStopAndGo => "SG",
            ClearanceType.ClearedLowApproach => "LA",
            ClearanceType.ClearedForOption => "COPT",
            _ => "",
        };

    private static (string Text, AircraftStatusSeverity Severity) ComputeNoPhaseStatus(AircraftStatusView i)
    {
        if (i.IsOnGround && i.GroundSpeed < 5)
        {
            return ("on ground", AircraftStatusSeverity.Normal);
        }

        if (!i.IsOnGround && i.VerticalSpeed > 300)
        {
            return (FormatClimbDescentStatus(i, descending: false), AircraftStatusSeverity.Normal);
        }

        if (!i.IsOnGround && i.VerticalSpeed < -300)
        {
            return (FormatClimbDescentStatus(i, descending: true), AircraftStatusSeverity.Normal);
        }

        if (!i.IsOnGround)
        {
            if (i.NavigationRouteCount > 0)
            {
                return ($"→ {i.NavigationRouteDisplay}", AircraftStatusSeverity.Normal);
            }
            if (!string.IsNullOrEmpty(i.NavigatingTo))
            {
                return ($"→ {i.NavigatingTo}", AircraftStatusSeverity.Normal);
            }
            return ($"{FormatAltitudeCompact(i.Altitude)}, on course", AircraftStatusSeverity.Normal);
        }

        return ("taxiing", AircraftStatusSeverity.Normal);
    }

    private static string AppendHeadingIfAssigned(AircraftStatusView i, string text, bool keep)
    {
        if (keep && i.AssignedHeading.HasValue)
        {
            return $"{text}, hdg {i.AssignedHeading.Value.ToDisplayString()}";
        }
        return text;
    }

    private static string FormatClimbDescentStatus(AircraftStatusView i, bool descending)
    {
        string text = FormatClimbDescentPrefix(i, descending);
        if (i.NavigationRouteCount > 0)
        {
            text = $"{text} → {i.NavigationRouteDisplay}";
        }
        return text;
    }

    /// <summary>
    /// Leading part of the climb/descent status. A via clearance names the procedure ("DVIA RAZRR5" /
    /// "CVIA CNDEL6") in place of the verb or assigned altitude; otherwise the plain "↓ 11,000" or "climbing".
    /// </summary>
    private static string FormatClimbDescentPrefix(AircraftStatusView i, bool descending)
    {
        if (descending && i.StarViaMode && !string.IsNullOrEmpty(i.ActiveStarId))
        {
            return $"DVIA {i.ActiveStarId}";
        }
        if ((!descending) && i.SidViaMode && !string.IsNullOrEmpty(i.ActiveSidId))
        {
            return $"CVIA {i.ActiveSidId}";
        }
        if (i.AssignedAltitude.HasValue)
        {
            return $"{(descending ? "↓" : "↑")} {FormatAltitudeCompact(i.AssignedAltitude.Value)}";
        }
        return descending ? "descending" : "climbing";
    }

    /// <summary>Compact altitude rendering: flight levels above FL180, otherwise feet with thousands separators.</summary>
    public static string FormatAltitudeCompact(double altitude)
    {
        if (altitude >= 18000)
        {
            return $"FL{altitude / 100:F0}";
        }
        return altitude.ToString("N0", CultureInfo.InvariantCulture);
    }

    /// <summary>Uppercases the first character if it is a lowercase letter, so the Info column reads like a sentence.</summary>
    internal static string CapitalizeFirst(string s)
    {
        if (string.IsNullOrEmpty(s) || !char.IsLower(s[0]))
        {
            return s;
        }
        return char.ToUpperInvariant(s[0]) + s[1..];
    }

    private static List<string> BuildNavigationRoute(ControlTargets targets)
    {
        if (targets.NavigationRoute.Count == 0)
        {
            return [];
        }

        var names = new List<string>(targets.NavigationRoute.Count);
        foreach (NavigationTarget nav in targets.NavigationRoute)
        {
            // Skip synthetic arc-densification vertices — they are path points, not fixes a
            // controller reads in a status line.
            if (NavigationTarget.IsSyntheticArcName(nav.Name))
            {
                continue;
            }
            names.Add(nav.Name);
        }

        return names;
    }

    private static string? ExtractCrossingRunwayId(PhaseList? phases)
    {
        if (phases?.CurrentPhase is CrossingRunwayPhase crossing)
        {
            return crossing.RunwayId;
        }
        return null;
    }

    private static string? ExtractPatternEntryKind(PhaseList? phases)
    {
        if (phases?.CurrentPhase is PatternEntryPhase entry)
        {
            return entry.Kind.ToString();
        }
        return null;
    }

    private static string? ExtractExitingRunwayId(PhaseList? phases)
    {
        if (phases is null)
        {
            return null;
        }
        Phase? current = phases.CurrentPhase;
        if (current is RunwayExitPhase exit)
        {
            return exit.RunwayId;
        }
        if (current is HoldingAfterExitPhase holding)
        {
            return holding.RunwayId;
        }
        if (current is HoldingInPositionPhase { TailInsideRunway: { } tailInside })
        {
            return tailInside;
        }
        return null;
    }

    private static string? ExtractHeldShortOfRunway(PhaseList? phases) =>
        phases?.CurrentPhase switch
        {
            HoldingAfterExitPhase holding => holding.HeldShortOfRunway,
            HoldingInPositionPhase holding => holding.HeldShortOfRunway,
            _ => null,
        };

    /// <summary>
    /// The departure instruction a takeoff clearance left on the line-up, lined-up-and-waiting or takeoff phase, read from the
    /// current phase on through the takeoff chain; null outside it or before a clearance names one.
    /// </summary>
    private static DepartureInstruction? ExtractDepartureIntent(PhaseList? phases)
    {
        if (phases?.CurrentPhase is null)
        {
            return null;
        }

        for (int k = phases.CurrentIndex; k < phases.Phases.Count; k++)
        {
            Phase phase = phases.Phases[k];
            switch (phase)
            {
                case LinedUpAndWaitingPhase { Departure: { } luaw }:
                    return luaw;
                case TakeoffPhase { Departure: { } takeoff }:
                    return takeoff;
                case HelicopterTakeoffPhase { Departure: { } helicopter }:
                    return helicopter;
            }

            if (!IsTakeoffFamily(phase))
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>The phase family a takeoff clearance puts the aircraft in: line-up, lined-up-and-waiting, or rolling.</summary>
    private static bool IsTakeoffFamily(Phase? phase) => phase is LineUpPhase or LinedUpAndWaitingPhase or TakeoffPhase or HelicopterTakeoffPhase;

    /// <summary>
    /// The SID a takeoff clearance put on the initial climb ahead of a lining-up, lined-up or rolling aircraft. The climb makes
    /// it the active SID only when it starts, so until then the takeoff status reads it from the pending climb.
    /// </summary>
    private static string? PendingDepartureSidId(PhaseList? phases)
    {
        if ((phases is null) || !IsTakeoffFamily(phases.CurrentPhase))
        {
            return null;
        }

        return phases.Phases.Skip(phases.CurrentIndex).OfType<InitialClimbPhase>().FirstOrDefault()?.DepartureSidId;
    }

    /// <summary>
    /// Where the circuit the aircraft flies ends. On a pattern leg or on final, the first circuit end ahead decides: a pattern
    /// exit (its leg from the leg before it), a touch-and-go, stop-and-go or low approach (closed traffic), or a full-stop
    /// landing (none). A cycle terminator that ends the list with a circuit to follow goes round again, so it too is closed. A low
    /// approach that ends in the climb-out (<see cref="LowApproachClimbOut.Follows"/>) ends no circuit.
    /// </summary>
    private static CircuitEnd? ExtractCircuitEnd(AircraftState aircraft)
    {
        if (aircraft.Phases is not { CurrentPhase: { } current } phases)
        {
            return null;
        }

        int index = phases.CurrentIndex;
        return current switch
        {
            PatternExitPhase => ExitLegBefore(phases.Phases, index),
            TouchAndGoPhase or StopAndGoPhase or LowApproachPhase => CircuitEndAtTerminator(aircraft, phases, current),
            UpwindPhase or CrosswindPhase or DownwindPhase or BasePhase or FinalApproachPhase => CircuitEndAhead(aircraft, phases.Phases, index + 1),
            _ => null,
        };
    }

    /// <summary>
    /// A touch-and-go, stop-and-go or low approach that ends the list goes round again when PhaseRunner has a circuit to append
    /// after it (<see cref="PhaseRunner.NextCircuitDirection"/>).
    /// </summary>
    private static CircuitEnd? CircuitEndAtTerminator(AircraftState aircraft, PhaseList phases, Phase terminator) =>
        ((phases.CurrentIndex == phases.Phases.Count - 1) && (PhaseRunner.NextCircuitDirection(aircraft, terminator) is not null))
            ? CircuitEnd.Closed
            : null;

    private static CircuitEnd? CircuitEndAhead(AircraftState aircraft, List<Phase> phases, int start)
    {
        for (int k = start; k < phases.Count; k++)
        {
            switch (phases[k])
            {
                case PatternExitPhase:
                    return ExitLegBefore(phases, k);
                case TouchAndGoPhase or StopAndGoPhase or LowApproachPhase:
                    return LowApproachClimbOut.Follows(aircraft, phases[k]) ? null : CircuitEnd.Closed;
                case LandingPhase or HelicopterLandingPhase:
                    return null;
            }
        }

        return null;
    }

    /// <summary>A pattern exit after a crosswind leg leaves on the downwind; one straight off the upwind leaves on the crosswind.</summary>
    private static CircuitEnd? ExitLegBefore(List<Phase> phases, int exitIndex)
    {
        for (int k = exitIndex - 1; k >= 0; k--)
        {
            switch (phases[k])
            {
                case CrosswindPhase:
                    return CircuitEnd.DownwindExit;
                case UpwindPhase:
                    return CircuitEnd.CrosswindExit;
            }
        }

        return null;
    }
}
