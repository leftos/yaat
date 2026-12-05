using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Phases;

/// <summary>
/// Builds a short human-readable label for the phase chain that is about to be
/// cleared by a dispatcher-side phase reset. Used by the phase-cancellation
/// warning surfaced through <c>AircraftState.PendingWarnings</c>.
///
/// Recognises pattern chains (returns <c>"pattern to RWY 28R"</c>), the
/// approach families (returns <c>"approach to RWY 28R"</c>), the published missed approach, its fixes, its hold or an
/// instrument go-around with it queued behind (returns <c>"missed approach"</c>), and any other go-around: one that re-enters
/// the pattern, given a heading or altitude, off a visual or with no published missed approach (returns <c>"go-around"</c>);
/// falls back to the active phase's <see cref="Phase.Name"/> for everything else.
/// </summary>
public static class PhaseClearSummary
{
    /// <summary>
    /// Returns a label describing what will be cancelled, or <c>null</c> when
    /// there is no active phase to describe.
    /// </summary>
    public static string? Build(PhaseList phases)
    {
        Phase? current = phases.CurrentPhase;
        if (current is null)
        {
            return null;
        }

        // Walk pending phases from the current index forward. A pattern chain is
        // recognised when at least two pattern-family phases remain (e.g. Pattern
        // Entry → Downwind → Base → Final → Landing). A bare [FinalApproach, Landing]
        // is an instrument approach, NOT a pattern — so it only counts as a pattern
        // when a genuine VFR circuit is present: a real circuit leg (any pattern-family
        // phase other than Final/Landing) remains, or closed-traffic is set
        // (TrafficDirection, the same signal FinalApproachPhase uses for IsPatternTraffic).
        // The runway tag is AssignedRunway — the runway the phases being cleared are actually flown
        // to. Cross-runway closed traffic sets AssignedRunway to the pattern runway at clearance
        // time, so it reads the same there; an armed option-clearance modifier (COPT MLT 28L on the
        // 28R final) sets only PatternRunway, and reading that would tag a 28R approach as 28L.
        int patternFamilyCount = 0;
        int totalRemaining = 0;
        bool hasCircuitLeg = false;
        for (int i = phases.CurrentIndex; i < phases.Phases.Count; i++)
        {
            Phase p = phases.Phases[i];
            if (p.Status is not (PhaseStatus.Active or PhaseStatus.Pending))
            {
                continue;
            }

            totalRemaining++;
            if (IsPatternFamily(p))
            {
                patternFamilyCount++;
            }

            if (IsCircuitLeg(p))
            {
                hasCircuitLeg = true;
            }
        }

        bool isVfrPattern = hasCircuitLeg || phases.TrafficDirection is not null;
        if (patternFamilyCount >= 2 && patternFamilyCount == totalRemaining && isVfrPattern)
        {
            string? runwayId = phases.AssignedRunway?.Designator;
            return runwayId is not null ? $"pattern to RWY {RunwayIdentifier.ToDisplayDesignator(runwayId)}" : "pattern";
        }

        // The published missed approach is not the approach (7110.65 §4-8-9.a; AIM 5-4-21.h): its fixes and its hold read as
        // the missed approach, whatever runway the approach was cleared to.
        if (AirborneFollowHelper.IsOnMissedApproach(current))
        {
            return "missed approach";
        }

        if (current is FinalApproachPhase or InterceptCoursePhase or ApproachNavigationPhase or ProcedureTurnPhase or HoldingPatternPhase)
        {
            string? runwayId = phases.AssignedRunway?.Designator ?? phases.ActiveApproach?.RunwayId;
            return runwayId is not null ? $"approach to RWY {RunwayIdentifier.ToDisplayDesignator(runwayId)}" : "approach";
        }

        // A go-around with the published missed approach queued behind it flies the missed approach, by the test the
        // altitude-on-cancel uses (ApproachDirectTo.IsFlyingTheMissed); any other go-around is not the approach.
        if (current is GoAroundPhase goAround)
        {
            return (!goAround.ReenterPattern && ApproachDirectTo.IsFlyingTheMissed(phases)) ? "missed approach" : "go-around";
        }

        return current.Name;
    }

    /// <summary>
    /// True for a phase that belongs to a VFR circuit or the final/landing pair an instrument approach
    /// shares with it. Shared with the destination-change teardown so "flying a pattern" means one thing.
    /// </summary>
    internal static bool IsPatternFamily(Phase p) =>
        p
            is PatternEntryPhase
                or UpwindPhase
                or CrosswindPhase
                or DownwindPhase
                or BasePhase
                or MidfieldCrossingPhase
                or TeardropReentryPhase
                or VfrFollowPhase
                or FinalApproachPhase
                or LandingPhase;

    // A genuine VFR-circuit leg: a pattern-family phase other than the Final/Landing
    // pair an instrument approach also uses. Its presence distinguishes a closed-traffic
    // pattern from a straight-in instrument final.
    private static bool IsCircuitLeg(Phase p) => IsPatternFamily(p) && p is not (FinalApproachPhase or LandingPhase);
}
