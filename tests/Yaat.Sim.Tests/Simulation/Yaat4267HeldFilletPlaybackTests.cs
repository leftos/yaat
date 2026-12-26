using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// S1-SFO-3 (Ground Control 28RT) replayed through the DAL935/SKW305 wedge to t=2029, then one physics sub-tick at a time to
/// t=2035: SKW3433, playing a fillet, is held by the ground conflict detector on some passes and let go on others. A pass that
/// holds it neither turns its nose nor moves it, and no pass sets it back along the heading it had: the travel physics drove
/// before a held pass is played on the next pass that plays, not dropped.
/// </summary>
public class Yaat4267HeldFilletPlaybackTests(ITestOutputHelper output)
{
    private const string Callsign = "SKW3433";
    private const int FromSecond = 2029;
    private const int ToSecond = 2035;

    [Fact]
    public void Skw3433HeldOnItsFillet_NeitherTurnsWhileHeldNorRollsBack()
    {
        var groundData = RecordingGroundData.VersionPinned(SfoGiveWayPrefixFixture.BundlePath, "SKW3433 held on its fillet");
        if (groundData.GetLayout("SFO") is null)
        {
            return;
        }

        TestVnasData.EnsureInitialized();
        RecordingArchive? archive = RecordingLoader.OpenArchive(SfoGiveWayPrefixFixture.BundlePath);
        Assert.NotNull(archive);

        using (archive)
        {
            var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
            SfoGiveWayPrefixFixture.ReplayThroughTheWedge(engine, archive.ToBaseSessionRecording(), FromSecond);
            AircraftState skw = Assert.IsType<AircraftState>(engine.FindAircraft(Callsign));
            var watch = new HeldArcWatch(skw, HeldArcWatch.PlaysFillet);
            int subTicks = (ToSecond - FromSecond) * SimulationEngine.PhysicsSubTickRate;
            for (int sub = 1; sub <= subTicks; sub++)
            {
                engine.ReplayOneSubTick();
                watch.Sample(FormattableString.Invariant($"t={FromSecond + (sub / (double)SimulationEngine.PhysicsSubTickRate):F2}"));
            }

            output.WriteLine($"{Callsign}: {watch.HeldArcPasses} held passes on its fillet");
            Assert.True(watch.HeldArcPasses > 0, $"test setup: {Callsign} was never held on its fillet between t={FromSecond} and t={ToSecond}");
        }
    }
}

/// <summary>
/// Watches one aircraft after every physics sub-tick: it never moves back along the heading it had after the last one, and on a
/// pass whose speed limit holds it (below 0.1 kt) while it plays an arc its nose does not turn and it does not move.
/// </summary>
internal sealed class HeldArcWatch(AircraftState aircraft, Func<AircraftState, bool> isPlayingArc)
{
    private const double HeldBelowKts = 0.1;

    private LatLon _lastPosition = aircraft.Position;
    private double _lastHeadingDeg = aircraft.TrueHeading.Degrees;

    /// <summary>How many sampled passes held the aircraft while it played an arc.</summary>
    public int HeldArcPasses { get; private set; }

    /// <summary>Whether the aircraft's taxi is playing a slow turn.</summary>
    public static bool PlaysSlowTurn(AircraftState ac) =>
        ac.Phases?.CurrentPhase is TaxiingPhase { Navigator.CurrentPrimitive: PathPrimitiveSlowTurn };

    /// <summary>Whether the aircraft's taxi is playing a fillet's Bézier.</summary>
    public static bool PlaysFillet(AircraftState ac) => ac.Phases?.CurrentPhase is TaxiingPhase { Navigator.CurrentPrimitive: PathPrimitiveBezier };

    public void Sample(string at)
    {
        string who = aircraft.Callsign;
        double alongFt = AlongFt(_lastPosition, _lastHeadingDeg, aircraft.Position);
        Assert.True(alongFt >= -0.1, FormattableString.Invariant($"{who} rolled back {-alongFt:F2} ft at {at}"));
        if ((aircraft.Ground.SpeedLimit is < HeldBelowKts) && isPlayingArc(aircraft))
        {
            HeldArcPasses++;
            double turnedDeg = GeoMath.SignedBearingDifference(_lastHeadingDeg, aircraft.TrueHeading.Degrees);
            Assert.True(
                Math.Abs(turnedDeg) < 1e-6,
                FormattableString.Invariant($"{who} turned {turnedDeg:+0.00;-0.00} deg on a pass that holds it at {at}")
            );
            Assert.True(GeoMath.DistanceNm(_lastPosition, aircraft.Position) * GeoMath.FeetPerNm < 1e-3, $"{who} moved while held at {at}");
        }

        _lastPosition = aircraft.Position;
        _lastHeadingDeg = aircraft.TrueHeading.Degrees;
    }

    private static double AlongFt(LatLon from, double headingDeg, LatLon to)
    {
        double ft = GeoMath.DistanceNm(from, to) * GeoMath.FeetPerNm;
        return ft < 1e-9 ? 0.0 : ft * Math.Cos(GeoMath.SignedBearingDifference(headingDeg, GeoMath.BearingTo(from, to)) * Math.PI / 180.0);
    }
}
