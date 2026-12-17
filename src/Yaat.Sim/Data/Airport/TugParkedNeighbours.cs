using System.Runtime.CompilerServices;

namespace Yaat.Sim.Data.Airport;

/// <summary>
/// A parked or held neighbour the aircraft already touches or overlaps where it stands, found when a tug move is
/// planned: a placement error the tow must not paper over, so the move is refused naming both aircraft.
/// </summary>
/// <param name="AircraftCallsign">The aircraft the move was planned for.</param>
/// <param name="NeighbourCallsign">The neighbour it overlaps.</param>
/// <param name="ClearanceFt">Their outline clearance, feet; under <see cref="GroundOutlineSweep.OutlineClearanceSlackFt"/>.</param>
/// <param name="TowedNoseFirst">The planned move opens with a pull, so a tug and towbar lead the aircraft's nose.</param>
public sealed record TugStartOverlap(string AircraftCallsign, string NeighbourCallsign, double ClearanceFt, bool TowedNoseFirst)
{
    /// <summary>The refusal the simulation answers the tug command with, and the push-route preview shows.</summary>
    public string Refusal =>
        $"Unable, {AircraftCallsign} is up against {NeighbourCallsign} — their outlines overlap; reposition one of them before towing";
}

/// <summary>
/// The parked or held aircraft a tug move is planned around, as <see cref="TugMovePlanner"/> sees them: a candidate
/// that would swing into one is dropped at planning time while another way is open. A path past an aircraft at its stand
/// keeps its floor or is refused; one into an aircraft held or holding is accepted when no other way is open, and
/// <see cref="GroundConflictDetector"/> makes the tug wait short of it until it moves. One body for the simulation, which plans the
/// move that flies, and the client, which previews it.
/// </summary>
public static class TugParkedNeighbours
{
    /// <summary>
    /// How far from the aircraft a parked or held neighbour is fed to <see cref="TugMovePlanner"/>, feet: a swing radius
    /// about the start pose, wide enough to hold every aircraft a candidate could swing into as it comes off the stand,
    /// and short enough that a ramp's worth of parked aircraft is not swept against every candidate.
    ///
    /// <para>The range is anchored on the start pose alone, so a longer relocation runs out of it — an SFO stand-to-spot
    /// move can cover more than 500 ft (D15 to spot 6A is about 521 ft). A neighbour near the far end therefore has no say
    /// in the first choice of template, a judgement call; the path kept is judged against it all the same
    /// (<see cref="BuildDistant"/>), and when that path swings into an aircraft at its stand, or none is kept, a faced goal is
    /// planned again around the distant neighbours as well.</para>
    /// </summary>
    public const double RangeFt = 400.0;

    /// <summary>
    /// The parked or held aircraft within <see cref="RangeFt"/> of the aircraft, excluding the aircraft itself (by
    /// callsign) and any neighbour it already touches where it stands — <see cref="FindStartOverlap"/> refuses the
    /// move for that one instead.
    /// </summary>
    /// <param name="aircraft">The aircraft the move is planned for.</param>
    /// <param name="others">Every aircraft the caller can see; may include the aircraft itself.</param>
    /// <returns>The neighbours to plan around.</returns>
    public static IReadOnlyList<TugParkedNeighbour> Build(NeighbourCandidate aircraft, IEnumerable<NeighbourCandidate> others)
    {
        var aircraftFootprint = AircraftFootprint.FromType(aircraft.AircraftType);
        var near = new List<TugParkedNeighbour>();
        foreach (NeighbourCandidate other in others)
        {
            if (!IsParkedOrHeldOther(aircraft, other))
            {
                continue;
            }

            if (!IsInRange(aircraft, other))
            {
                continue;
            }

            // A neighbour the aircraft already touches where it stands is no candidate's to avoid — every candidate
            // fouls it at its first sample — and FindStartOverlap refuses the move naming both aircraft. Planning
            // around it would answer that placement error with the wrong message.
            var otherFootprint = AircraftFootprint.FromType(other.AircraftType);
            if (ClearanceFt(aircraft, aircraftFootprint, aTowedNoseFirst: false, other, otherFootprint) < GroundOutlineSweep.OutlineClearanceSlackFt)
            {
                continue;
            }

            near.Add(NeighbourOf(other, otherFootprint));
        }

        return near;
    }

    /// <summary>
    /// The parked or held aircraft further than <see cref="RangeFt"/> from the aircraft (<see cref="TugRequest.DistantNeighbours"/>):
    /// the planner judges the path it keeps against those within reach of it.
    /// </summary>
    /// <param name="aircraft">The aircraft the move is planned for.</param>
    /// <param name="others">Every aircraft the caller can see; may include the aircraft itself.</param>
    /// <returns>The distant neighbours.</returns>
    public static IReadOnlyList<TugParkedNeighbour> BuildDistant(NeighbourCandidate aircraft, IEnumerable<NeighbourCandidate> others) =>
        [
            .. others
                .Where(other => IsParkedOrHeldOther(aircraft, other) && !IsInRange(aircraft, other))
                .Select(other => NeighbourOf(other, AircraftFootprint.FromType(other.AircraftType))),
        ];

    private static bool IsInRange(NeighbourCandidate aircraft, NeighbourCandidate other) =>
        (GeoMath.DistanceNm(aircraft.Position, other.Position) * GeoMath.FeetPerNm) <= RangeFt;

    /// <summary>
    /// The parked or held aircraft, excluding the aircraft itself (by callsign), within both outlines' reach plus
    /// <see cref="GroundOutlineSweep.WingtipBufferFt"/> of any sample of a flown path: every one the sweep could find
    /// under its floor anywhere along it, however far from the start. Unlike <see cref="Build"/> it applies no range
    /// about the start and keeps a neighbour the aircraft already touches; a caller reads
    /// <see cref="FindStartOverlap(NeighbourCandidate, AircraftFootprint, bool, IEnumerable{NeighbourCandidate})"/> first.
    /// </summary>
    /// <param name="aircraft">The aircraft the path is flown for.</param>
    /// <param name="mover">Its dimensions; its reach is taken with the tug lead, which covers both kinds of move.</param>
    /// <param name="flown">The flown moves.</param>
    /// <param name="others">Every aircraft the caller can see; may include the aircraft itself.</param>
    /// <returns>The neighbours to sweep the path against.</returns>
    public static IReadOnlyList<TugParkedNeighbour> WithinReachOfPath(
        NeighbourCandidate aircraft,
        AircraftFootprint mover,
        IReadOnlyList<TugMoveTrace> flown,
        IEnumerable<NeighbourCandidate> others
    )
    {
        var near = new List<TugParkedNeighbour>();
        foreach (NeighbourCandidate other in others)
        {
            if (!IsParkedOrHeldOther(aircraft, other))
            {
                continue;
            }

            var otherFootprint = AircraftFootprint.FromType(other.AircraftType);
            if (IsWithinReachOfPath(mover, flown, other.Position, otherFootprint, obstacleTowedNoseFirst: false))
            {
                near.Add(NeighbourOf(other, otherFootprint));
            }
        }

        return near;
    }

    /// <summary>
    /// Whether any sample of a flown path comes within both outlines' reach plus <see cref="GroundOutlineSweep.WingtipBufferFt"/>
    /// of an aircraft standing at <paramref name="position"/>.
    /// </summary>
    /// <param name="mover">The towed aircraft's dimensions; its reach is taken with the tug lead.</param>
    /// <param name="flown">The flown moves.</param>
    /// <param name="position">Where the other aircraft stands.</param>
    /// <param name="footprint">The other aircraft's dimensions.</param>
    /// <param name="obstacleTowedNoseFirst">The other aircraft is on a tug pull, so a tug and towbar lead its nose.</param>
    /// <returns>True when the path comes within reach.</returns>
    internal static bool IsWithinReachOfPath(
        AircraftFootprint mover,
        IReadOnlyList<TugMoveTrace> flown,
        LatLon position,
        AircraftFootprint footprint,
        bool obstacleTowedNoseFirst
    )
    {
        double withinFt =
            GroundOutlineSize.Of(mover, towedNoseFirst: true).ReachFt
            + GroundOutlineSize.Of(footprint, towedNoseFirst: obstacleTowedNoseFirst).ReachFt
            + GroundOutlineSweep.WingtipBufferFt;
        foreach (TugMoveTrace trace in flown)
        {
            if (trace.Samples.Count == 0)
            {
                continue;
            }

            if ((GeoMath.DistanceNm(trace.Samples[0].Position, position) * GeoMath.FeetPerNm) > (withinFt + TraceRadiusFt(trace)))
            {
                continue;
            }

            if (trace.Samples.Any(p => (GeoMath.DistanceNm(p.Position, position) * GeoMath.FeetPerNm) <= withinFt))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The farthest any sample of <paramref name="trace"/> lies from its first sample, feet, computed once per trace.</summary>
    private static double TraceRadiusFt(TugMoveTrace trace) =>
        TraceRadii
            .GetValue(
                trace,
                static t => new TraceRadius(
                    t.Samples.Count == 0 ? 0.0 : t.Samples.Max(s => GeoMath.DistanceNm(t.Samples[0].Position, s.Position) * GeoMath.FeetPerNm)
                )
            )
            .RadiusFt;

    private sealed record TraceRadius(double RadiusFt);

    private static readonly ConditionalWeakTable<TugMoveTrace, TraceRadius> TraceRadii = [];

    /// <summary>
    /// The first parked or held aircraft whose outline the aircraft already touches or overlaps where it stands, with
    /// a tug and towbar ahead of its nose when the planned move opens with a pull; null when every one is clear. No
    /// range applies: an overlap is a contact wherever the pair stands.
    /// </summary>
    /// <param name="aircraft">The aircraft the move was planned for, where it stands now.</param>
    /// <param name="footprint">The dimensions the aircraft's outline is read with.</param>
    /// <param name="plan">The planned move; its first leg says whether a tug leads the nose.</param>
    /// <param name="others">Every aircraft the caller can see; may include the aircraft itself.</param>
    /// <returns>The overlap, or null.</returns>
    public static TugStartOverlap? FindStartOverlap(
        NeighbourCandidate aircraft,
        AircraftFootprint footprint,
        TugPlan plan,
        IEnumerable<NeighbourCandidate> others
    ) => FindStartOverlap(aircraft, footprint, (plan.Moves.Count > 0) && (plan.Moves[0].Move.Kind == PushbackLegKind.Pull), others);

    /// <summary>
    /// The first parked or held aircraft whose outline the aircraft already touches or overlaps where it stands, with a
    /// tug and towbar ahead of its nose when <paramref name="towedNoseFirst"/>; null when every one is clear. No range
    /// applies: an overlap is a contact wherever the pair stands.
    /// </summary>
    /// <param name="aircraft">The aircraft the move is for, where it stands now.</param>
    /// <param name="footprint">The dimensions the aircraft's outline is read with.</param>
    /// <param name="towedNoseFirst">The move opens with a pull, so a tug and towbar lead the nose.</param>
    /// <param name="others">Every aircraft the caller can see; may include the aircraft itself.</param>
    /// <returns>The overlap, or null.</returns>
    public static TugStartOverlap? FindStartOverlap(
        NeighbourCandidate aircraft,
        AircraftFootprint footprint,
        bool towedNoseFirst,
        IEnumerable<NeighbourCandidate> others
    )
    {
        foreach (NeighbourCandidate other in others)
        {
            if (!IsParkedOrHeldOther(aircraft, other))
            {
                continue;
            }

            double clearanceFt = ClearanceFt(aircraft, footprint, towedNoseFirst, other, AircraftFootprint.FromType(other.AircraftType));
            if (clearanceFt < GroundOutlineSweep.OutlineClearanceSlackFt)
            {
                return new TugStartOverlap(aircraft.Callsign, other.Callsign, clearanceFt, towedNoseFirst);
            }
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="other"/> is a parked or held aircraft other than <paramref name="aircraft"/>. A dry-run
    /// dispatch plans against a clone standing exactly where the original does, so the callsign — not the reference —
    /// is what tells the aircraft apart from itself.
    /// </summary>
    private static bool IsParkedOrHeldOther(NeighbourCandidate aircraft, NeighbourCandidate other) =>
        !string.Equals(other.Callsign, aircraft.Callsign, StringComparison.OrdinalIgnoreCase)
        && GroundConflictDetector.IsParkedOrHeld(other.IsImmobile, other.PhaseName, other.GroundSpeedKts, other.TargetSpeedKts);

    private static TugParkedNeighbour NeighbourOf(NeighbourCandidate other, AircraftFootprint footprint) =>
        new()
        {
            Callsign = other.Callsign,
            Position = other.Position,
            TrueHeadingDeg = other.TrueHeadingDeg,
            Footprint = footprint,
            StandName = other.StandName,
            AtStand = IsAtStand(other),
            TowedNoseFirst = false,
        };

    /// <summary>
    /// Whether an aircraft is at parking (<see cref="TugParkedNeighbour.AtStand"/>), read by its phase's name as the simulation
    /// and the wire carry it.
    /// </summary>
    internal static bool IsAtStand(NeighbourCandidate aircraft) => aircraft.PhaseName == AtParkingPhaseName;

    private const string AtParkingPhaseName = "At Parking";

    private static double ClearanceFt(
        NeighbourCandidate a,
        AircraftFootprint aFootprint,
        bool aTowedNoseFirst,
        NeighbourCandidate b,
        AircraftFootprint bFootprint
    ) =>
        GroundOutline.ClearanceBetween(
            new PushbackPose(a.Position, a.TrueHeadingDeg),
            aFootprint,
            aTowedNoseFirst,
            new PushbackPose(b.Position, b.TrueHeadingDeg),
            bFootprint
        );
}
