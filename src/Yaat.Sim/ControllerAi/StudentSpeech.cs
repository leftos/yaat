using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.ControllerAi;

/// <summary>
/// What an AI position may issue: only what a student on that position could say on the frequency or enter at the scope. Every AI
/// command sink asks before it dispatches; a command refused here is reported as failed with <see cref="Refusal"/>. What it cannot read
/// it refuses. The text is read without its aircraft, so a fix known only from that aircraft's own procedures does not parse here: a
/// brain that needs one brings the aircraft's fix context with it then.
/// </summary>
internal static class StudentSpeech
{
    /// <summary>Why a sink did not dispatch a command.</summary>
    public const string Refusal = "not something a student could say";

    /// <summary>The prefix that takes a command past the room's aircraft assignments.</summary>
    private const string AssignmentOverride = "**";

    /// <summary>
    /// Whether every command of <paramref name="canonical"/>, in every block, passes <see cref="CanSay(ParsedCommand)"/>. Text that does
    /// not parse, or that overrides the room's aircraft assignments, does not.
    /// </summary>
    public static bool CanSay(string canonical) =>
        !canonical.TrimStart().StartsWith(AssignmentOverride, StringComparison.Ordinal)
        && (CommandParser.ParseCompound(canonical).Value is { } compound)
        && compound.Blocks.TrueForAll(block => block.Commands.TrueForAll(CanSay));

    /// <summary>
    /// Whether <paramref name="command"/> is a radio instruction or a track entry a controller makes, no RPO shortcut, and without an
    /// argument only an RPO has. A command the parser could not resolve is none.
    /// </summary>
    public static bool CanSay(ParsedCommand command) =>
        (CompoundPolicy.IsRadioInstruction(command) || TrackEngine.IsTrackCommand(command))
        && !IsRpoShortcut(command)
        && !KeepsFromAutoDelete(command)
        && !PlacesNamedBy(command).Any(IsRawPoint);

    /// <summary>Whether <paramref name="command"/> carries <c>NODEL</c>.</summary>
    private static bool KeepsFromAutoDelete(ParsedCommand command) =>
        command
            is TaxiCommand { NoDelete: true }
                or ReRouteTaxiCommand { Route.NoDelete: true }
                or ExitLeftCommand { NoDelete: true }
                or ExitRightCommand { NoDelete: true }
                or ExitTaxiwayCommand { NoDelete: true }
                or ClearedToLandCommand { NoDelete: true }
                or LandCommand { NoDelete: true };

    /// <summary>Whether a place is a node of the ground graph (<c>#42</c>) or a marked point (<c>~lat/lon/hdg</c>), not a name.</summary>
    private static bool IsRawPoint(string? place) => place is ['#' or '~', ..];

    /// <summary>The places a ground command names, as the grammar writes them.</summary>
    private static IEnumerable<string?> PlacesNamedBy(ParsedCommand command) =>
        command switch
        {
            TaxiCommand taxi => [.. taxi.Path, taxi.DestinationRunway, .. taxi.CrossRunways ?? [], .. HoldShortPlaces(taxi.HoldShorts)],
            ReRouteTaxiCommand reroute => PlacesNamedBy(reroute.Route),
            PushbackCommand push => [push.Taxiway, push.FacingTaxiway, push.Destination?.Token],
            PushbackMultiCommand push => push.Legs.Select(leg => leg.Token),
            PushbackPastCommand push => [push.Taxiway, push.PastTaxiway, push.PastPoint?.Token],
            HoldShortCommand hold => HoldShortPlaces([hold.Target]),
            CrossRunwayCommand cross => [.. cross.RunwayIds, .. HoldShortPlaces(cross.HoldShorts)],
            ResumeCommand resume => [.. resume.CrossRunways, .. HoldShortPlaces(resume.HoldShorts)],
            GiveWayCommand giveWay => [giveWay.Location],
            ExitLeftCommand exit => [exit.Taxiway],
            ExitRightCommand exit => [exit.Taxiway],
            ExitTaxiwayCommand exit => [exit.Taxiway],
            AirTaxiCommand airTaxi => [airTaxi.Destination],
            LandCommand land => [land.SpotName],
            _ => [],
        };

    private static IEnumerable<string?> HoldShortPlaces(IEnumerable<HoldShortTarget> targets) =>
        targets.SelectMany(target => new[] { target.Target, target.OnTaxiway });

    private static bool IsRpoShortcut(ParsedCommand command) => SaysItIsForced(command) || IsShortcutType(CommandDescriber.ToCanonicalType(command));

    private static bool SaysItIsForced(ParsedCommand command) =>
        command
            is SpeedCommand { Force: true }
                or PushbackCommand { Forced: true }
                or PushbackMultiCommand { Forced: true }
                or FollowCommand { Force: true }
                or ClearedApproachCommand { Force: true }
                or JoinApproachCommand { Force: true }
                or PositionTurnAltitudeClearanceCommand { Forced: true }
                or ClearedVisualApproachCommand { Force: true };

    /// <summary>
    /// The routing conveniences, the forced verbs, the warps, the conflict override and the position switch, among them every verb
    /// <see cref="DispatchContext.RefusesRpoOnly"/> refuses in solo training.
    /// </summary>
    private static bool IsShortcutType(CanonicalCommandType type) =>
        type
            is CanonicalCommandType.TaxiAuto
                or CanonicalCommandType.TaxiAll
                or CanonicalCommandType.ForceHeading
                or CanonicalCommandType.ForceAltitude
                or CanonicalCommandType.ForceSpeed
                or CanonicalCommandType.ForceSpeedFinal
                or CanonicalCommandType.ForceDirectTo
                or CanonicalCommandType.AppendForceDirectTo
                or CanonicalCommandType.ForceLanding
                or CanonicalCommandType.ForcedPushback
                or CanonicalCommandType.ForcedPushbackMulti
                or CanonicalCommandType.ClearedApproachForce
                or CanonicalCommandType.JoinApproachForce
                or CanonicalCommandType.PositionTurnAltitudeClearanceForce
                or CanonicalCommandType.ClearedVisualApproachForce
                or CanonicalCommandType.FollowForce
                or CanonicalCommandType.ReportFieldInSightForced
                or CanonicalCommandType.ReportTrafficInSightForced
                or CanonicalCommandType.ForceHandoff
                or CanonicalCommandType.ForceQuicklook
                or CanonicalCommandType.ForceQuicklookClear
                or CanonicalCommandType.Warp
                or CanonicalCommandType.WarpGround
                or CanonicalCommandType.BreakConflict
                or CanonicalCommandType.SetActivePosition;
}
