using Microsoft.Extensions.Logging;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Soak;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// YAAT-3786: <c>PUSH TE FACE S</c> from KOAK stand 24 was refused, its one push onto TE's line running past TE's dead end
/// #239. A taxiway push that would overshoot a dead end now gets a faced stop inside the end, and off a stand the push-near
/// template: a straight push back along the stand heading to about one turn radius from TE's line, then the turn and the
/// pull onto TE, ending inside the dead end facing south.
/// </summary>
public sealed class Yaat3786OakStand24PushTeFaceSouthTests : IDisposable
{
    private const string BundlePath = "TestData/yaat3785-oak-s1-oak7-eval-prep-recording.yaat-bug-report-bundle.zip";

    private const string Callsign = "SWA3318";

    /// <summary>The restore point: a second before the recorded <c>PUSH TE FACE S</c>, with SWA3318 parked on stand 24.</summary>
    private const int RestoreSeconds = 2744;

    /// <summary>TE's dead end the push used to run past.</summary>
    private const int DeadEndNodeId = 239;

    /// <summary>The facing the owner watched the push-near shape end on, degrees true.</summary>
    private const double SouthFacingTrueDeg = 261.0;

    private const int TowBudgetSeconds = 600;

    /// <summary>How far past its stop a faced arrival may end, feet: the planner's stop-overshoot tolerance.</summary>
    private const double StopToleranceFt = 3.0;

    private readonly ITestOutputHelper _output;

    private readonly CapturingSimLogProvider _log = new(LogLevel.Debug, 20_000);

    public Yaat3786OakStand24PushTeFaceSouthTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    public void Dispose() => _log.Dispose();

    [Fact]
    public void RecordedStand24Push_FliesPushNearOntoTe()
    {
        if (Restore() is not { } restored)
        {
            return;
        }

        (SimulationEngine engine, AirportGroundLayout layout, AircraftState aircraft) = restored;
        var start = new PushbackPose(aircraft.Position, aircraft.TrueHeading.Degrees);
        CommandResult result = engine.SendCommand(Callsign, "PUSH TE FACE S");
        _output.WriteLine($"PUSH TE FACE S: {result.Success} \"{result.Message}\"; moves {Describe(QueuedMoves(aircraft))}");
        Assert.True(result.Success, result.Message);
        Assert.DoesNotContain("forced", result.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Contains(_log.Drain(), r => r.Message.Contains("chose T3N push-near", StringComparison.Ordinal));
        AssertMoves(
            FlownMoves(aircraft, start),
            [
                (PushbackLegKind.Push, TugMoveShape.Straight, 56.0),
                (PushbackLegKind.Push, TugMoveShape.ToPoint, 73.0),
                (PushbackLegKind.Push, TugMoveShape.TurnTo, 44.0),
                (PushbackLegKind.Pull, TugMoveShape.ViaLine, 111.0),
            ]
        );

        Flight flight = Fly(engine, aircraft, start);
        _output.WriteLine(
            $"reversals {flight.Reversals}, first at {flight.FirstReversalFromStandFt:F1} ft from the stand; nose turned "
                + $"{flight.NoseTurnNearStandDeg:F1}° within 100 ft of the stand; ended {aircraft.Position} {aircraft.TrueHeading.Degrees:F1}°"
        );

        GroundNode deadEnd = layout.Nodes[DeadEndNodeId];
        (double insideFt, double offLineFt) = InsideTheDeadEnd(deadEnd, aircraft.Position);
        _output.WriteLine($"ended {insideFt:F1} ft inside #{DeadEndNodeId}, {offLineFt:F1} ft off TE's line");
        Assert.InRange(insideFt, -StopToleranceFt, 30.0);
        Assert.InRange(offLineFt, 0.0, 3.0);
        Assert.InRange(TugMovePlanner.AbsDiffDeg(aircraft.TrueHeading.Degrees, SouthFacingTrueDeg), 0.0, 2.0);
        Assert.Equal(1, flight.Reversals);
        Assert.True(flight.FirstReversalFromStandFt >= 150.0, $"the first reversal came {flight.FirstReversalFromStandFt:F1} ft from the stand");
        Assert.True(flight.NoseTurnNearStandDeg < 5.0, $"the nose turned {flight.NoseTurnNearStandDeg:F1}° within 100 ft of the stand");
    }

    [Fact]
    public void RecordedStand24Push_FaceNorth_Unchanged()
    {
        if (Restore() is not { } restored)
        {
            return;
        }

        (SimulationEngine engine, _, AircraftState aircraft) = restored;
        var start = new PushbackPose(aircraft.Position, aircraft.TrueHeading.Degrees);
        CommandResult result = engine.SendCommand(Callsign, "PUSH TE FACE N");
        List<(PushbackLegKind Kind, TugMoveShape Shape, double Ft)> moves = FlownMoves(aircraft, start);
        _output.WriteLine($"PUSH TE FACE N: {result.Success} \"{result.Message}\"; moves {string.Join(", ", moves)}");
        Assert.True(result.Success, result.Message);

        // Recorded on base efdcf1133: Push Straight 56.0, Push ViaLine 139.0; 134.0 on chord steps (YAAT-4083).
        AssertMoves(moves, [(PushbackLegKind.Push, TugMoveShape.Straight, 56.0), (PushbackLegKind.Push, TugMoveShape.ViaLine, 134.0)]);
    }

    private (SimulationEngine Engine, AirportGroundLayout Layout, AircraftState Aircraft)? Restore()
    {
        var groundData = RecordingGroundData.VersionPinned(BundlePath, "SWA3318 parked on OAK stand 24, which only the tower-cab map adds");
        if (groundData.GetLayout("OAK") is not { } layout)
        {
            return null;
        }

        RecordingArchive? archive = RecordingLoader.OpenArchive(BundlePath);
        if (archive is null)
        {
            _output.WriteLine($"missing fixture {BundlePath} — skipping");
            return null;
        }

        using (archive)
        {
            SimLogBuilder.CreateForTest(_output).EnableCategory("TugMovePlanner", LogLevel.Debug).CaptureInto(_log).InitializeSimLog();
            var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
            engine.Replay(archive.ToBaseSessionRecording(), RestoreSeconds);
            AircraftState aircraft = Assert.IsType<AircraftState>(engine.FindAircraft(Callsign));
            Assert.IsType<AtParkingPhase>(aircraft.Phases?.CurrentPhase);
            return (engine, layout, aircraft);
        }
    }

    /// <summary>
    /// Ticks the tow to its end: how many times it reversed, how far from the stand the first reversal began, and the most
    /// the nose turned from its stand heading while the reference point was within 100 ft of the stand.
    /// </summary>
    private static Flight Fly(SimulationEngine engine, AircraftState aircraft, PushbackPose start)
    {
        int reversals = 0;
        double firstReversalFt = double.NaN;
        double noseTurnDeg = 0.0;
        PushbackLegKind? lastKind = null;
        for (int second = 0; (second < TowBudgetSeconds) && (aircraft.Phases?.CurrentPhase is not HoldingAfterPushbackPhase); second++)
        {
            engine.TickOneSecond();
            double fromStandFt = GeoMath.DistanceNm(start.Position, aircraft.Position) * GeoMath.FeetPerNm;
            if (fromStandFt <= 100.0)
            {
                noseTurnDeg = Math.Max(noseTurnDeg, TugMovePlanner.AbsDiffDeg(aircraft.TrueHeading.Degrees, start.NoseTrueDeg));
            }

            if (aircraft.Phases?.CurrentPhase is not PushbackPhase { Move.Kind: var kind })
            {
                continue;
            }

            if ((lastKind is { } last) && (last != kind))
            {
                reversals++;
                firstReversalFt = double.IsNaN(firstReversalFt) ? fromStandFt : firstReversalFt;
            }

            lastKind = kind;
        }

        Assert.IsType<HoldingAfterPushbackPhase>(aircraft.Phases?.CurrentPhase);
        return new Flight(reversals, firstReversalFt, noseTurnDeg);
    }

    /// <summary>
    /// How far inside TE's dead end <paramref name="position"/> lies along TE's end edge, feet (negative past the end),
    /// and how far off that edge's line.
    /// </summary>
    private static (double InsideFt, double OffLineFt) InsideTheDeadEnd(GroundNode deadEnd, LatLon position)
    {
        GroundEdge edge = deadEnd.Edges.OfType<GroundEdge>().Single(e => e.MatchesTaxiway("TE"));
        List<LatLon> points = EdgeGeometry.PointsFrom(edge, deadEnd);
        var inward = new TrueHeading(GeoMath.BearingTo(points[0], points[1]));
        double insideFt = GeoMath.AlongTrackDistanceNm(position, deadEnd.Position, inward) * GeoMath.FeetPerNm;
        double offLineFt = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(position, deadEnd.Position, inward)) * GeoMath.FeetPerNm;
        return (insideFt, offLineFt);
    }

    /// <summary>The queued tow's moves, each with the length it flies from <paramref name="start"/>, feet.</summary>
    private static List<(PushbackLegKind Kind, TugMoveShape Shape, double Ft)> FlownMoves(AircraftState aircraft, PushbackPose start)
    {
        List<TugMove> moves = QueuedMoves(aircraft);
        TugSimulation flown = TugKinematics.Simulate(start, moves, AircraftFootprint.FromType(aircraft.AircraftType), TugMovePlanner.StepFt);
        return [.. moves.Zip(flown.Moves).Select(p => (p.First.Kind, p.First.Shape, p.Second.PathLengthFt))];
    }

    /// <summary>The moves' kinds and shapes exactly, and their lengths within 2 ft.</summary>
    private static void AssertMoves(
        List<(PushbackLegKind Kind, TugMoveShape Shape, double Ft)> actual,
        (PushbackLegKind Kind, TugMoveShape Shape, double Ft)[] expected
    )
    {
        Assert.Equal(expected.Select(e => (e.Kind, e.Shape)), actual.Select(a => (a.Kind, a.Shape)));
        Assert.All(expected.Zip(actual), p => Assert.InRange(p.Second.Ft, p.First.Ft - 2.0, p.First.Ft + 2.0));
    }

    private static List<TugMove> QueuedMoves(AircraftState aircraft) =>
        [.. Assert.IsType<PhaseList>(aircraft.Phases).Phases.OfType<PushbackPhase>().Select(p => p.Move)];

    private static string Describe(IReadOnlyList<TugMove> moves) => string.Join(", ", moves.Select(m => $"{m.Kind} {m.Shape}"));

    private readonly record struct Flight(int Reversals, double FirstReversalFromStandFt, double NoseTurnNearStandDeg);
}
