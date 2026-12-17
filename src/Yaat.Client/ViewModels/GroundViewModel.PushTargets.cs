using System.Diagnostics;
using Yaat.Client.ContextMenus;
using Yaat.Sim;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;

namespace Yaat.Client.ViewModels;

/// <summary>The Push back to… mapping from planned push targets to menu targets, and the records a live plan carries.</summary>
public partial class GroundViewModel
{
    /// <summary>Two held poses this close, feet, are one push origin: an in-flight plan for one serves the other.</summary>
    public const double SameHeldPoseFt = 1.0;

    /// <summary>Two held poses whose headings differ by no more than this, degrees, are one push origin.</summary>
    public const double SameHeldPoseDeg = 1.0;

    /// <summary>
    /// <paramref name="targets"/> as menu targets to show before any is checked against the aircraft about: every one the
    /// aircraft flies (<see cref="PushTargetLiveCheck.IsFlyable"/>), none blocked. It plans nothing, so the UI thread can
    /// wait for it, and a target no check will keep never shows.
    /// </summary>
    private static List<MenuPushTarget> ToUncheckedMenuTargets(
        AirportGroundLayout layout,
        IReadOnlyList<PrecomputedPushTarget> targets,
        PushLiveCheckInputs inputs
    )
    {
        PushTargetLiveCheckRequest request = LiveCheckRequestOf(layout, inputs);
        return [.. targets.Where(t => PushTargetLiveCheck.IsFlyable(t, request)).Select(t => ToMenuTarget(t, null, null, inputs.Position))];
    }

    /// <summary>
    /// <paramref name="targets"/> as menu targets, each checked live (<see cref="PushTargetLiveCheck.Check"/>): an
    /// unflyable one left out, a blocked one naming its blocker, one whose push would wait on the stand naming the aircraft it
    /// waits for. A check may plan the push again past a parked aircraft, so
    /// this runs off the UI thread.
    /// </summary>
    private static List<MenuPushTarget> ToMenuTargets(
        AirportGroundLayout layout,
        IReadOnlyList<PrecomputedPushTarget> targets,
        PushLiveCheckInputs inputs
    )
    {
        PushTargetLiveCheckRequest request = LiveCheckRequestOf(layout, inputs);
        var rows = new List<MenuPushTarget>(targets.Count);
        foreach (PrecomputedPushTarget target in targets)
        {
            PushTargetLiveVerdict verdict = PushTargetLiveCheck.Check(target, request);
            if (verdict.Outcome != PushTargetLiveOutcome.Unflyable)
            {
                rows.Add(ToMenuTarget(target, verdict.BlockerCallsign, verdict.WaitsForCallsign, inputs.Position));
            }
        }

        return rows;
    }

    /// <summary>The live check's request for one pass over the targets, with a fresh replan memo.</summary>
    private static PushTargetLiveCheckRequest LiveCheckRequestOf(AirportGroundLayout layout, PushLiveCheckInputs inputs) =>
        new()
        {
            Layout = layout,
            Subject = inputs.Subject,
            Actual = inputs.Actual,
            Others = inputs.Others,
            Replans = new PushReplanMemo(),
        };

    /// <summary>
    /// <paramref name="target"/> as a menu target, blocked by <paramref name="blockedBy"/> or waiting for
    /// <paramref name="waitsFor"/> when either is set.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The target's command does not start with <see cref="MenuPushTarget.PushVerb"/>, so the menu could neither send its
    /// facings nor force it.
    /// </exception>
    private static MenuPushTarget ToMenuTarget(PrecomputedPushTarget target, string? blockedBy, string? waitsFor, LatLon position)
    {
        if (!target.Command.StartsWith(MenuPushTarget.PushVerb, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Push target '{target.Name}' has command '{target.Command}', which does not start with '{MenuPushTarget.PushVerb}'."
            );
        }

        return new(
            MenuKindOf(target.Kind),
            target.Name,
            string.IsNullOrEmpty(target.Note) ? null : target.Note,
            target.PathLengthFt,
            target.Command,
            FacingChoices(target, position),
            blockedBy,
            waitsFor
        );
    }

    private static MenuPushTargetKind MenuKindOf(PushTargetKind kind) =>
        kind switch
        {
            PushTargetKind.Taxilane => MenuPushTargetKind.Taxilane,
            PushTargetKind.Taxiway => MenuPushTargetKind.Taxiway,
            PushTargetKind.Spot => MenuPushTargetKind.Spot,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown push target kind."),
        };

    /// <summary>
    /// A target's stored true facings as magnetic 8-point cardinals at <paramref name="position"/>, a cardinal both
    /// share given once: each sending <c>{command} FACE {cardinal}</c>.
    /// </summary>
    private static List<MenuPushFacing> FacingChoices(PrecomputedPushTarget target, LatLon position) =>
        [
            .. target
                .Facings.Select(trueDeg => SnapToCardinal(MagneticDeclination.TrueToMagnetic(trueDeg, position)))
                .Distinct(StringComparer.Ordinal)
                .Select(cardinal => new MenuPushFacing(cardinal, $"{target.Command} FACE {cardinal}")),
        ];

    /// <summary>The aircraft and its neighbours, as one Push back to… open saw them, for the live check.</summary>
    private sealed record PushLiveCheckInputs(
        NeighbourCandidate Subject,
        AircraftFootprint Actual,
        IReadOnlyList<NeighbourCandidate> Others,
        LatLon Position
    );

    /// <summary>
    /// Where a push plan starts: the aircraft's named stand (<see cref="AtStand"/>), or the pose it is held at after a
    /// pushback (<see cref="Held"/>). Exactly one of the two is set.
    /// </summary>
    private sealed class PushOrigin
    {
        private PushOrigin(string? stand, PushbackPose? heldPose)
        {
            Stand = stand;
            HeldPose = heldPose;
        }

        /// <summary>The stand's name, or null for a held origin.</summary>
        public string? Stand { get; }

        /// <summary>The held position and true heading, or null for a stand origin.</summary>
        public PushbackPose? HeldPose { get; }

        /// <summary>The stand's name, or the held position (<see cref="PushTargetPlanner.HeldDescription"/>), for the log.</summary>
        public string Name =>
            this switch
            {
                { Stand: { } stand } => stand,
                { HeldPose: { } heldPose } => PushTargetPlanner.HeldDescription(heldPose),
                _ => throw new UnreachableException("A push origin is either a stand or a held pose."),
            };

        /// <summary>A push off the named stand.</summary>
        public static PushOrigin AtStand(string stand) => new(stand, null);

        /// <summary>A push from where the aircraft is held after a pushback.</summary>
        public static PushOrigin Held(PushbackPose heldPose) => new(null, heldPose);

        /// <summary>
        /// Whether <paramref name="other"/> starts from the same origin: the same stand by name, or a held pose within
        /// <see cref="SameHeldPoseFt"/> and <see cref="SameHeldPoseDeg"/> of this one. A stand never matches a held pose.
        /// </summary>
        public bool SameAs(PushOrigin other) =>
            (this, other) switch
            {
                ({ Stand: { } stand }, { Stand: { } otherStand }) => string.Equals(stand, otherStand, StringComparison.Ordinal),
                ({ HeldPose: { } heldPose }, { HeldPose: { } otherPose }) => CloseTo(heldPose, otherPose),
                _ => false,
            };

        private static bool CloseTo(PushbackPose a, PushbackPose b) =>
            ((GeoMath.DistanceNm(a.Position, b.Position) * GeoMath.FeetPerNm) <= SameHeldPoseFt)
            && (new TrueHeading(a.NoseTrueDeg).AbsAngleTo(new TrueHeading(b.NoseTrueDeg)) <= SameHeldPoseDeg);
    }

    /// <summary>
    /// One aircraft's background live plan that has not landed yet: the layout, push origin and design group it plans
    /// for, and the list it fills.
    /// </summary>
    private sealed record InFlightPushPlan(AirportGroundLayout Layout, PushOrigin Origin, AirplaneDesignGroup Group, PushTargetList List)
    {
        /// <summary>Whether this plan is for <paramref name="origin"/> on <paramref name="layout"/> as <paramref name="group"/>.</summary>
        public bool IsFor(AirportGroundLayout layout, PushOrigin origin, AirplaneDesignGroup group) =>
            ReferenceEquals(Layout, layout) && Origin.SameAs(origin) && (Group == group);
    }

    /// <summary>Everything one background live plan of a push origin reads, taken on the UI thread.</summary>
    private sealed record LivePushPlanRequest(
        AirportGroundLayout Layout,
        AirportSidecarCatalog Sidecars,
        PushOrigin Origin,
        AirplaneDesignGroup Group,
        PushLiveCheckInputs Check
    );
}
