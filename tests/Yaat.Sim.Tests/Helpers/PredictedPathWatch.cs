using System.Globalization;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Helpers;

/// <summary>
/// Predicts each watched taxier's path once a second as the ground conflict detector does (the navigator's own dry run) and then
/// measures how far the outline it flies runs from the predicted one at the same distance along the track.
/// </summary>
/// <param name="taxiers">The aircraft to watch.</param>
internal sealed class PredictedPathWatch(IReadOnlyList<AircraftState> taxiers)
{
    /// <summary>How far ahead each path is predicted, feet: the detector's own look-ahead.</summary>
    private const double LookAheadFt = 800.0;

    /// <summary>How long a limited aircraft's prediction is compared for, sub-ticks: 2 s, since the detector judges again every pass.</summary>
    private const int LimitedSubTicks = 2 * SimulationEngine.PhysicsSubTickRate;

    private readonly List<Prediction> _open = [];
    private int _sub;

    /// <summary>The worst gap while no detector limit had touched the aircraft since the prediction.</summary>
    public Gap Free { get; private set; } = new(0.0, "nothing compared", 0);

    /// <summary>The worst gap within <see cref="LimitedSubTicks"/> of a prediction whose aircraft the detector limited meanwhile.</summary>
    public Gap LimitedSoon { get; private set; } = new(0.0, "nothing compared", 0);

    /// <summary>How many paths were predicted, and how many sub-ticks they took to fly dry.</summary>
    public (int Paths, int DrySubTicks) Built { get; private set; }

    /// <summary>A gap between the predicted and the flown outline, feet, and the staging it was read at.</summary>
    internal sealed record Gap(double Ft, string At, int Compared);

    private sealed class Prediction(AircraftState aircraft, IReadOnlyList<PursuitPose> poses, string madeAt)
    {
        public AircraftState Aircraft { get; } = aircraft;
        public IReadOnlyList<PursuitPose> Poses { get; } = poses;
        public string MadeAt { get; } = madeAt;
        public TaxiRoute? Route { get; } = aircraft.Ground.AssignedTaxiRoute;
        public PursuitPose Last { get; set; } = new(aircraft.Position, aircraft.TrueHeading.Degrees, 0.0);
        public int Next { get; set; }
        public bool Limited { get; set; }
        public int SubTicks { get; set; }
    }

    /// <summary>Reads the aircraft after one physics sub-tick: closes the predictions it has flown past and opens the new second's.</summary>
    public void Sample()
    {
        _open.RemoveAll(p => !Follow(p));
        if (_sub++ % SimulationEngine.PhysicsSubTickRate == 0)
        {
            _open.AddRange(taxiers.Select(Predict).OfType<Prediction>());
        }
    }

    private string At => FormattableString.Invariant($"t={_sub / (double)SimulationEngine.PhysicsSubTickRate:F2}");

    private Prediction? Predict(AircraftState ac)
    {
        if (
            (ac.Phases?.CurrentPhase is not TaxiingPhase { Navigator: { HasPrimitive: true } navigator })
            || (ac.Ground is not { AssignedTaxiRoute: { IsComplete: false } route, Layout: { } layout })
        )
        {
            return null;
        }

        FirstTurnStart start = GroundConflictDetector.FirstTurnStartOf(ac, layout);
        IReadOnlyList<PursuitPose> poses = navigator.PlaysTurnAbout
            ? navigator.TurnAboutHeadFrom(route, start, ac.GroundSpeed, LookAheadFt)
            : navigator.PursuitHeadFrom(route, start, ac.GroundSpeed, LookAheadFt, LookAheadFt).Poses;
        Built = (Built.Paths + 1, Built.DrySubTicks + poses.Count);
        return new Prediction(ac, poses, FormattableString.Invariant($"{At} at {ac.GroundSpeed:F1} kt"));
    }

    /// <summary>Compares the predicted poses the aircraft has just rolled past; false once the prediction is used up or its route is gone.</summary>
    private bool Follow(Prediction p)
    {
        AircraftState ac = p.Aircraft;
        if ((ac.Phases?.CurrentPhase is not TaxiingPhase) || !ReferenceEquals(ac.Ground.AssignedTaxiRoute, p.Route))
        {
            return false;
        }

        p.Limited |= ac.Ground.SpeedLimit is not null;
        p.SubTicks++;
        double steppedFt = GeoMath.DistanceNm(p.Last.Position, ac.Position) * GeoMath.FeetPerNm;
        var flown = new PursuitPose(ac.Position, ac.TrueHeading.Degrees, p.Last.AlongFt + steppedFt);
        for (; (p.Next < p.Poses.Count) && (p.Poses[p.Next].AlongFt <= flown.AlongFt); p.Next++)
        {
            Compare(p, p.Poses[p.Next], Between(p.Last, flown, p.Poses[p.Next].AlongFt));
        }

        p.Last = flown;
        return p.Next < p.Poses.Count;
    }

    private void Compare(Prediction p, PursuitPose predicted, PursuitPose flown)
    {
        double ft = OutlineGapFt(AircraftFootprint.FromType(p.Aircraft.AircraftType), predicted, flown);
        string limit = p.Aircraft.Ground.SpeedLimit?.ToString("F1", CultureInfo.InvariantCulture) ?? "-";
        string at = string.Create(
            CultureInfo.InvariantCulture,
            $"{p.Aircraft.Callsign} predicted {p.MadeAt}, {predicted.AlongFt:F1} ft along, flown {At} at {p.Aircraft.GroundSpeed:F1} kt, "
                + $"nose {predicted.HeadingTrueDeg:F2} / {flown.HeadingTrueDeg:F2}, limit {limit}"
        );
        if (!p.Limited)
        {
            Free = Worse(Free, ft, at);
        }
        else if (p.SubTicks <= LimitedSubTicks)
        {
            LimitedSoon = Worse(LimitedSoon, ft, at);
        }
    }

    /// <summary>What the watch read, for a test's output.</summary>
    public string Report =>
        FormattableString.Invariant($"free: {Free.Compared} poses, worst {Free.Ft:F3} ft: {Free.At}\n")
        + FormattableString.Invariant($"limited, first 2 s: {LimitedSoon.Compared} poses, worst {LimitedSoon.Ft:F3} ft: {LimitedSoon.At}\n")
        + FormattableString.Invariant($"{Built.Paths} paths, {Built.DrySubTicks} dry sub-ticks");

    private static Gap Worse(Gap had, double ft, string at) =>
        (ft > had.Ft) ? new Gap(ft, at, had.Compared + 1) : had with { Compared = had.Compared + 1 };

    private static PursuitPose Between(PursuitPose from, PursuitPose to, double alongFt)
    {
        double fraction = (to.AlongFt > from.AlongFt) ? Math.Clamp((alongFt - from.AlongFt) / (to.AlongFt - from.AlongFt), 0.0, 1.0) : 1.0;
        var position = new LatLon(
            from.Position.Lat + ((to.Position.Lat - from.Position.Lat) * fraction),
            from.Position.Lon + ((to.Position.Lon - from.Position.Lon) * fraction)
        );
        double turnDeg = GeoMath.SignedBearingDifference(from.HeadingTrueDeg, to.HeadingTrueDeg);
        return new PursuitPose(position, from.HeadingTrueDeg + (turnDeg * fraction), alongFt);
    }

    /// <summary>The farthest the nose, the tail or a wingtip of one pose lies from the same point of the other, feet.</summary>
    private static double OutlineGapFt(AircraftFootprint footprint, PursuitPose a, PursuitPose b)
    {
        (double OffDeg, double ReachFt)[] points =
        [
            (0.0, footprint.LengthFt / 2.0),
            (180.0, footprint.LengthFt / 2.0),
            (90.0, footprint.WingspanFt / 2.0),
            (270.0, footprint.WingspanFt / 2.0),
        ];
        return points.Max(p => GeoMath.DistanceNm(PointOf(a, p), PointOf(b, p)) * GeoMath.FeetPerNm);
    }

    private static LatLon PointOf(PursuitPose pose, (double OffDeg, double ReachFt) point) =>
        GeoMath.ProjectPointRaw(pose.Position, pose.HeadingTrueDeg + point.OffDeg, point.ReachFt / GeoMath.FeetPerNm);
}
