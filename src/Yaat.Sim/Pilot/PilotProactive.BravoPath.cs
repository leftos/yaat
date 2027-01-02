using Yaat.Sim.Data.Airspace;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Pilot;

/// <summary>Where the predicted path (<see cref="BravoPathPredictor.PredictFlown"/>) enters a Class B or C, and the call that asks for it.</summary>
public static partial class PilotProactive
{
    /// <summary>
    /// The first entry into an uncleared Class B within the run's horizon (<see cref="InPhaseRun.HorizonSeconds"/>: 60 s from
    /// the in-phase tick, 600 s from a dispatch) along the path the aircraft will fly
    /// (<see cref="BravoPathPredictor.PredictFlown"/>: the phase's own, or for a phase with no path source 60 s of what its
    /// targets have it fly), at the path's altitude, with whether it is vertical (from inside the volume's footprint). Null
    /// when there is none, or when the aircraft is cleared into it.
    /// </summary>
    private static (AirspaceBoundaryCrossing? Crossing, bool Vertical) FindPathBravoEntry(
        AircraftState aircraft,
        AirspaceDatabase airspace,
        InPhaseRun run
    )
    {
        var running = new RunningPhase(run.Phases, run.Current, run.Context, run.Pending);
        PredictedPath path = BravoPathPredictor.PredictFlown(aircraft, running, run.HorizonSeconds);
        if (
            (BravoPathPredictor.FirstEntry(path, airspace, marginNm: 0, onlyArea: null) is not { } entry)
            || EntryGateSatisfied(aircraft, entry.Volume)
        )
        {
            return (null, false);
        }

        return (CrossingAt(entry, run.HorizonSeconds), entry.Vertical);
    }

    private static AirspaceBoundaryCrossing CrossingAt(BravoPathEntry entry, double lookaheadSeconds) =>
        new()
        {
            Volume = entry.Volume,
            Intersection = entry.Point,
            DistanceNm = entry.AlongNm,
            LookaheadSeconds = lookaheadSeconds,
            TimeToEntrySeconds = entry.Seconds,
            EntryAltitudeFtMsl = entry.AltitudeFt,
        };

    /// <summary>
    /// The first Class B or C a free-flying aircraft's path enters within <see cref="BravoPathPredictor.TriggerLookaheadSeconds"/>,
    /// or null when there is none or its entry gate is met.
    /// </summary>
    private static AirspaceBoundaryCrossing? FindUnmetEntry(AircraftState aircraft, AirspaceDatabase airspace, PredictedPath path)
    {
        const double horizon = BravoPathPredictor.TriggerLookaheadSeconds;
        BravoPathEntry? entry = BravoPathPredictor.FirstEntry(BravoPathPredictor.Cut(path, horizon), airspace.Volumes);
        return ((entry is null) || EntryGateSatisfied(aircraft, entry.Volume)) ? null : CrossingAt(entry, horizon);
    }

    /// <summary>
    /// The side a boundary orbit goes to (<see cref="AirspaceAvoidance.OrbitSide"/>): a circle of the radius the aircraft turns
    /// on now (<see cref="BravoPathPredictor.TurnMarginNm"/>) is kept out of the Class B or C <paramref name="crossing"/>
    /// enters, each of its volumes whose band holds the present altitude or the altitude at the entry.
    /// </summary>
    private static TurnDirection OrbitSide(AircraftState aircraft, AirspaceDatabase airspace, AirspaceBoundaryCrossing crossing)
    {
        AirspaceClass entered = crossing.Volume.Class;
        string area = AirspaceDatabase.ClassBAreaName(crossing.Volume);
        List<AirspaceVolume> closed =
        [
            .. airspace.Volumes.Where(v =>
                (v.Class == entered)
                && string.Equals(AirspaceDatabase.ClassBAreaName(v), area, StringComparison.OrdinalIgnoreCase)
                && (v.ContainsAltitude(aircraft.Altitude) || v.ContainsAltitude(crossing.EntryAltitudeFtMsl))
            ),
        ];
        return AirspaceAvoidance.OrbitSide(
            aircraft.TrueTrack,
            aircraft.Position,
            BravoPathPredictor.TurnMarginNm(aircraft),
            crossing.Intersection,
            point => closed.Exists(v => v.ContainsLateral(point))
        );
    }

    /// <summary>
    /// The Class B entry a VFR pilot asks for along what it is flying now, <paramref name="lookaheadSeconds"/> of travel ahead
    /// (<see cref="FindRequestableBravoEntry(AircraftState, AirspaceDatabase, PredictedPath)"/>). The airborne check-in
    /// (<see cref="PilotResponder.CheckInBravoEntry"/>) asks with its own lookahead. No path is built with no Class B in reach.
    /// </summary>
    internal static AirspaceBoundaryCrossing? FindRequestableBravoEntry(AircraftState aircraft, AirspaceDatabase airspace, double lookaheadSeconds) =>
        BravoPathPredictor.AnyBravoWithin(airspace, aircraft, lookaheadSeconds)
            ? FindRequestableBravoEntry(aircraft, airspace, BravoPathPredictor.PredictFlown(aircraft, running: null, lookaheadSeconds))
            : null;

    /// <summary>
    /// The Class B entry a VFR pilot asks for, or null: the first Class B entry along <paramref name="path"/>, whatever Class C
    /// it enters before, entered through its side (a climb into a shelf from beneath it is not asked for), into a Class B the
    /// pilot is not cleared into. A pilot cleared into one Class B still asks for a different one ahead; one told to remain
    /// outside a Class B does not ask for it again: its one ask is scheduled (<see cref="TickRemainOutsideBravoAsk"/>).
    /// </summary>
    private static AirspaceBoundaryCrossing? FindRequestableBravoEntry(AircraftState aircraft, AirspaceDatabase airspace, PredictedPath path)
    {
        if ((BravoPathPredictor.FirstEntry(path, airspace.BravoVolumes) is not { } entry) || entry.Volume.ContainsLateral(aircraft.Position))
        {
            return null;
        }

        string area = ImplicitBravoClearance.AreaName(entry.Volume);
        return (aircraft.IsClearedIntoBravo(area) || aircraft.IsRemainOutsideBravo(area)) ? null : CrossingAt(entry, path.Points[^1].Seconds);
    }

    /// <summary>
    /// The pilot calls for a Class B clearance ahead of the boundary (7110.65 §7-9-2.a; AIM 3-2-3) when <paramref name="path"/>
    /// enters Class B through its side within <see cref="ImplicitBravoClearance.EntryLookaheadSeconds"/>, and records it
    /// as an open airspace-entry request, which the tracker repeats until the controller answers. Like the arrival
    /// approach request, it waits until the pilot is in contact with the student, the frequency queue is clear, and no
    /// other request is open. A pilot the student has sent to another frequency (<c>CT</c>/<c>FCA</c>) no longer calls
    /// the student. A climb into a shelf from beneath it draws no call: the pilot levels off under the shelf by choice
    /// and says nothing.
    /// </summary>
    private static void TryRequestBravoClearance(
        AircraftState aircraft,
        SimScenarioState scenario,
        AirspaceDatabase airspace,
        Func<string, LatLon?> airportLookup,
        PredictedPath path
    )
    {
        if (!CanRequestBravoClearance(aircraft, scenario.StudentPosition))
        {
            return;
        }

        if (FindRequestableBravoEntry(aircraft, airspace, path) is not { } crossing)
        {
            return;
        }

        AirspaceVolume volume = crossing.Volume;
        string ident = ImplicitBravoClearance.AreaName(volume);
        BravoClearanceWording wording = ImplicitBravoClearance.WordingFor(aircraft, volume.Ident, airspace, airportLookup);
        PilotSpeechText line = PilotResponder.BuildBravoClearanceRequest(aircraft, wording);
        PilotResponder.QueueSoloPilotTransmission(aircraft, line, PilotTransmissionKind.Proactive, initialContact: false);
        PilotPendingRequest request = PilotRequestTracker.RecordRequest(
            aircraft,
            PilotPendingRequestKind.AirspaceEntry,
            scenario.ElapsedSeconds,
            line,
            PilotRequestContext.Airspace(AirspaceClass.Bravo, ident, ResolveReference(crossing, airportLookup))
        );
        request.BravoWording = wording;
    }
}
