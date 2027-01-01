using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>What the predicted path of a taxier makes of a line it leaves the runway over.</summary>
public sealed partial class HoldLinePassTests
{
    /// <summary>
    /// The arrival 40 ft short of G's line on its way out over it, the line uncleared for the way back: its predicted path goes on
    /// past the line, as the aircraft does.
    /// </summary>
    [Fact]
    public void OnTheWayOutOverTheLine_ThePredictedPathGoesOnPastIt()
    {
        if (RouteWhileExitingAtG("TAXI C G RWY 28L") is not { } staged)
        {
            return;
        }

        (HoldShortPoint line, int exit, _) = TwicePassed(staged);
        Assert.False(line.IsCleared);
        TaxiRouteSegment arrival = staged.Route.Segments[exit];
        staged.Route.CurrentSegmentIndex = exit;
        var heading = new TrueHeading(arrival.Edge.ArrivalBearing);
        const double shortFt = 40.0;
        LatLon bar = arrival.Edge.ToNode.Position;
        LatLon from = GeoMath.ProjectPoint(bar, heading.ToReciprocal(), shortFt / GeoMath.FeetPerNm);
        var start = new FirstTurnStart(from, heading.Degrees, Type, AircraftCategory.Piston, staged.Layout);
        var navigator = new GroundNavigator { MaxSpeedKts = 10.0 };

        PursuitHead head = navigator.PursuitHeadFrom(staged.Route, start, 10.0, 400.0, 400.0);

        output.WriteLine($"{head.Poses.Count} poses to {head.Poses[^1].AlongFt:F1} ft, on segment {head.EndSegmentIndex}, the line ends {exit}");
        Assert.True(head.EndSegmentIndex > exit, $"the predicted path stops {Ft(head.Poses[^1].Position, bar):F1} ft from the line");
        Assert.True(head.Poses[^1].AlongFt > shortFt + AircraftLength.ResolveFt(Type), "the predicted path does not clear the line");
    }

    /// <summary>A dry run's copy of a hold point carries every member of it.</summary>
    [Fact]
    public void CopyOfAHoldPoint_CarriesEveryMember()
    {
        var hold = new HoldShortPoint
        {
            NodeId = 7,
            Reason = HoldShortReason.RunwayCrossing,
            TargetName = "28R/10L",
        };
        foreach (System.Reflection.PropertyInfo member in typeof(HoldShortPoint).GetProperties())
        {
            System.Type type = Nullable.GetUnderlyingType(member.PropertyType) ?? member.PropertyType;
            if (type == typeof(bool))
            {
                member.SetValue(hold, true);
            }
            else if (type == typeof(int))
            {
                member.SetValue(hold, 7);
            }
            else if (type == typeof(double))
            {
                member.SetValue(hold, 37.5);
            }
        }

        HoldShortPoint copy = hold.Copy();

        Assert.NotSame(hold, copy);
        Assert.All(typeof(HoldShortPoint).GetProperties(), member => Assert.Equal(member.GetValue(hold), member.GetValue(copy)));
        copy.IsCleared = false;
        Assert.True(hold.IsCleared);
    }
}
