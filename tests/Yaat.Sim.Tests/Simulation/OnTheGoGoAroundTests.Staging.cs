using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>The staged arrivals of the on-the-go go-around tests, and what their flight is asserted against.</summary>
public partial class OnTheGoGoAroundTests
{
    internal static bool IsWaitingOnTheGo(CommandBlock block) => !block.IsApplied && (block.Trigger?.Type == BlockTriggerType.AfterCycleTerminator);

    /// <summary>An IFR arrival: the final approach course it flies (true), its missed approach point (null with none) and the field.</summary>
    internal sealed record Arrival(SimulationEngine Engine, string Callsign, TrueHeading Course, LatLon? Map, double FieldFt)
    {
        public List<string> Warnings { get; } = Collect(Engine);

        /// <summary>Set by <see cref="AssertFlies"/>: the side the aircraft first turned to.</summary>
        public bool TurnedRight { get; set; }

        /// <summary>Set by <see cref="AssertFlies"/>: the aircraft was past KOAK 30's threshold when it turned.</summary>
        public bool TurnedPastTheThreshold { get; set; }

        public AircraftState Aircraft => Engine.FindAircraft(Callsign) ?? throw new InvalidOperationException($"{Callsign} left the world");

        public TrueHeading TrueOf(double magnetic) => new MagneticHeading(magnetic).ToTrue(Aircraft.Declination);

        public bool MayTurn =>
            (Aircraft.Altitude - FieldFt >= NoTurnAglFt)
            && ((Map is not { } map) || (GeoMath.AlongTrackDistanceNm(Aircraft.Position, map, Course) >= 0.0));

        public void Send(string command)
        {
            CommandResult result = Engine.SendCommand(Callsign, command);
            Assert.True(result.Success, $"{command}: {result.Message}");
        }

        /// <summary>Sends each of <paramref name="lines"/>, separated by a bar.</summary>
        public void SendAll(string lines)
        {
            foreach (string line in lines.Split('|'))
            {
                Send(line);
            }
        }

        public void Tick(int seconds)
        {
            for (int t = 0; t < seconds; t++)
            {
                Engine.TickOneSecond();
            }
        }

        public void TickUntil(Func<AircraftState, bool> done)
        {
            for (int t = 0; !done(Aircraft); t++)
            {
                Assert.True(t < HangGuardSeconds, $"hung on {Aircraft.Phases?.CurrentPhase?.Name} at {Aircraft.Altitude:F0} ft");
                Engine.TickOneSecond();
            }
        }

        public void AssertNothingWaits() => Assert.DoesNotContain(Aircraft.Queue.Blocks, block => !block.IsApplied);

        public void AssertWarnedOf(string by, string lost)
        {
            Tick(1);
            Assert.Single(Warnings, w => w.Contains(by, StringComparison.Ordinal) && w.Contains(lost, StringComparison.Ordinal));
        }

        private static List<string> Collect(SimulationEngine engine)
        {
            var warnings = new List<string>();
            engine.WarningEmitted += (_, warning) => warnings.Add(warning);
            return warnings;
        }
    }

    /// <summary>
    /// The aircraft climbs, never down and never past <paramref name="altitudeFt"/>, holds the final approach course until it may
    /// turn, turns within five seconds of that, and stays on <paramref name="magneticHeading"/> at the altitude.
    /// </summary>
    internal static void AssertFlies(Arrival arrival, double magneticHeading, double altitudeFt)
    {
        double startFt = arrival.Aircraft.Altitude;
        int? free = arrival.MayTurn ? 0 : null;
        int? turned = null;
        var threshold = new LatLon(Oak30().ThresholdLatitude, Oak30().ThresholdLongitude);
        for (int t = 1; !Settled(arrival, magneticHeading, altitudeFt); t++)
        {
            AircraftState before = arrival.Aircraft;
            Assert.True(
                t < HangGuardSeconds,
                $"on {before.TrueHeading} for {arrival.TrueOf(magneticHeading)} at {before.Altitude:F0} ft for {altitudeFt:F0}, turned {turned}"
            );
            arrival.Tick(1);
            AircraftState aircraft = arrival.Aircraft;
            Assert.InRange(aircraft.Altitude, startFt - 60, Math.Max(startFt, altitudeFt) + 60);
            free ??= arrival.MayTurn ? t : null;
            double right = arrival.Course.SignedAngleTo(aircraft.TrueHeading);
            if ((turned is null) && (Math.Abs(right) > 3))
            {
                Assert.True(free is not null, $"t={t}: turned to {aircraft.TrueHeading} at {aircraft.Altitude:F0} ft before it may");
                turned = t;
                arrival.TurnedRight = right > 0;
                arrival.TurnedPastTheThreshold = GeoMath.AlongTrackDistanceNm(aircraft.Position, threshold, arrival.Course) >= 0;
            }
        }

        if (turned is { } at)
        {
            Assert.InRange(at - Assert.NotNull(free), 0, 5);
        }

        arrival.Tick(120);
        Assert.True(
            Settled(arrival, magneticHeading, altitudeFt),
            $"left it for {arrival.Aircraft.TrueHeading} at {arrival.Aircraft.Altitude:F0} ft"
        );
    }

    private static bool Settled(Arrival arrival, double magneticHeading, double altitudeFt) =>
        (arrival.Aircraft.TrueHeading.AbsAngleTo(arrival.TrueOf(magneticHeading)) < 2) && (Math.Abs(arrival.Aircraft.Altitude - altitudeFt) < 50);

    internal static void AssertFliesThePublishedMissed(Arrival arrival) =>
        arrival.TickUntil(ac => ac.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true });

    internal static void RoundTrip(SimulationEngine engine)
    {
        string json = JsonSerializer.Serialize(engine.CaptureSnapshot());
        engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json)!);
    }

    internal static RunwayInfo Oak30() =>
        NavigationDatabase.Instance.GetRunway("OAK", "30") ?? throw new InvalidOperationException("OAK 30 not in navdata");

    /// <summary>
    /// The B738 cleared for the KOAK ILS 30 and flown to <paramref name="toThresholdNm"/> from the threshold, given
    /// <paramref name="instruction"/> (none when null) at 6 NM.
    /// </summary>
    internal static Arrival OnTheIls30(string? instruction, double toThresholdNm)
    {
        Arrival arrival = OnFinalToOak30();
        arrival.Send("CAPP I30 OAK");
        if (instruction is not null)
        {
            arrival.Send(instruction);
        }

        return FlownTo(arrival, toThresholdNm);
    }

    /// <summary>The same on a visual approach, whose turn waits for the threshold as an ILS's does.</summary>
    internal static Arrival OnTheVisual30(double toThresholdNm)
    {
        Arrival arrival = OnFinalToOak30();
        arrival.Send("RFIS");
        arrival.Send("CVA 30");
        return FlownTo(arrival, toThresholdNm);
    }

    /// <summary>Moves the aircraft 100 ft past the threshold, 60 ft above the field.</summary>
    private static void PutLowPastTheThreshold(Arrival arrival)
    {
        arrival.Aircraft.Position = GeoMath.ProjectPoint(arrival.Map!.Value, arrival.Course, 100.0 / GeoMath.FeetPerNm);
        arrival.Aircraft.Altitude = arrival.FieldFt + 60;
    }

    private static Arrival FlownTo(Arrival arrival, double toThresholdNm)
    {
        RunwayInfo runway = Oak30();
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        arrival.TickUntil(ac => GeoMath.DistanceNm(ac.Position, threshold) <= toThresholdNm);
        return arrival;
    }

    /// <summary>The B738 6 NM out on the OAK 30 final approach course, level at 1,900 ft and 170 kt, not yet cleared.</summary>
    private static Arrival OnFinalToOak30()
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        engine.LoadScenario(IfrOnFinalAtOak30, 7, MagneticDeclination.EvaluationDateUtc);
        RunwayInfo runway = Oak30();
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        var arrival = new Arrival(engine, Ifr, runway.TrueHeading, threshold, runway.ElevationFt);
        AircraftState aircraft = arrival.Aircraft;
        aircraft.Position = GeoMath.ProjectPoint(threshold, runway.TrueHeading.ToReciprocal(), 6);
        aircraft.TrueHeading = runway.TrueHeading;
        aircraft.TrueTrack = runway.TrueHeading;
        aircraft.Altitude = 1900;
        aircraft.VerticalSpeed = 0;
        aircraft.Targets.TargetAltitude = 1900;
        aircraft.IndicatedAirspeed = 170;
        return arrival;
    }

    /// <summary>The B738 on the ILS 30, moved 9 NM out, outside its final approach fix.</summary>
    private static Arrival OutsideTheFafOfTheIls30()
    {
        Arrival arrival = OnTheIls30(null, 6.0);
        arrival.Aircraft.Position = GeoMath.ProjectPoint(arrival.Map!.Value, arrival.Course.ToReciprocal(), 9);
        return arrival;
    }

    /// <summary>
    /// A C172 cleared for <paramref name="approachId"/>, on its final approach 1.5 NM before its named missed approach point
    /// <paramref name="map"/>.
    /// </summary>
    private static Arrival InsideTheFafOf(string airport, string approachId, string map, List<string> route)
    {
        Arrival arrival = OnTheFinalOf(airport, approachId, route);
        Assert.True(
            GeoMath.DistanceNm(DctKeepsApproachTestKit.FixPosition(map), arrival.Map!.Value) < 0.01,
            $"{map} is not the missed approach point"
        );
        return arrival;
    }

    /// <summary>
    /// A C172 cleared for <paramref name="approachId"/>, on its final approach 1.5 NM before its missed approach point: the
    /// procedure's named one, else the runway threshold.
    /// </summary>
    internal static Arrival OnTheFinalOf(string airport, string approachId, List<string> route)
    {
        AircraftState aircraft = DctKeepsApproachTestKit.InboundAircraft(airport, approachId, route, 0);
        SimulationEngine engine = DctKeepsApproachTestKit.NewEngine(airport[1..]);
        engine.World.AddAircraft(aircraft);
        DctKeepsApproachTestKit.Send(engine, aircraft, $"CAPP {approachId}");
        ApproachClearance clearance = Assert.IsType<ApproachClearance>(aircraft.Phases?.ActiveApproach);
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(clearance.Procedure);
        RunwayInfo runway = aircraft.Phases!.AssignedRunway!;
        LatLon at = ApproachCommandHandler.ExtractNamedMapFixPosition(procedure) ?? new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        var arrival = new Arrival(engine, aircraft.Callsign, clearance.FinalApproachCourse, at, runway.ElevationFt);
        arrival.TickUntil(ac =>
            (ac.Phases?.CurrentPhase is FinalApproachPhase) && (GeoMath.AlongTrackDistanceNm(ac.Position, at, clearance.FinalApproachCourse) >= -1.5)
        );
        return arrival;
    }
}
