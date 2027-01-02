using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Routes;
using Yaat.ControllerAi.Rules;
using Yaat.ControllerAi.Services;
using static Yaat.ControllerAi.Tests.RouteConflictTests;

namespace Yaat.ControllerAi.Tests;

/// <summary>A taxi that waits for the one aircraft in its way, and when the asker stands by instead.</summary>
public partial class TaxiChoiceTests
{
    /// <summary>Across the asker's first choice at place 2, from the north.</summary>
    private static readonly FieldRoute AcrossAtTwo = Route((5, 1000, 1000), (2, 1000, 0), (6, 1000, -1000));

    /// <summary>Across the asker's first choice at place 3, from the north.</summary>
    private static readonly FieldRoute AcrossAtThree = Route((9, 2000, 1000), (3, 2000, 0), (10, 2000, -1000));

    private static readonly FieldRoute FarAway = Route((60, 5000, 9000), (61, 6000, 9000));

    /// <summary>What the host answers; the form the asker could be told to wait in.</summary>
    private TrafficConditionForm? _hostsForm = TrafficConditionForm.GiveWay;

    [Fact]
    public void Junction_OneRollingTarget_IsGivenWayTo()
    {
        _routes.Reroute = null;

        TaxiChoice choice = Choose(Rolling(Blocker, AcrossAtTwo));

        AssertConditional(TrafficConditionForm.GiveWay, $"gives way to {Blocker}", choice);
        AssertReroutedAround((1, 2));
    }

    [Fact]
    public void HeadOn_OneRollingTarget_WaitsBehind()
    {
        _routes.Reroute = null;
        _hostsForm = TrafficConditionForm.Behind;

        AssertConditional(TrafficConditionForm.Behind, $"behind {Blocker}", Choose(Rolling(Blocker, Against)));
    }

    [Fact]
    public void TargetThatRollsInLineBehindAnother_IsGivenWayTo()
    {
        _routes.Reroute = null;

        TaxiChoice choice = Choose(Rolling(Blocker, AcrossAtTwo) with { HeldUpBy = [new HeldUp(Bystander, HoldCause.InTrail)] });

        AssertConditional(TrafficConditionForm.GiveWay, $"gives way to {Blocker}", choice);
    }

    [Fact]
    public void Junction_WithNoValidTarget_StandsBy()
    {
        _routes.Reroute = null;

        TaxiChoice.Standby standby = Assert.IsType<TaxiChoice.Standby>(Choose(Driving(Blocker, AcrossAtTwo)));

        Assert.Equal((StandbyCause.TrafficOnRoute, true, null), (standby.Cause, standby.BlockerHasRoute, standby.NeverEnds));
        Assert.Equal($"{Blocker} crossing on the route", standby.Logged);
    }

    [Theory]
    [InlineData("two blockers")]
    [InlineData("not rolling")]
    [InlineData("on the ramp")]
    [InlineData("pending order")]
    [InlineData("held up")]
    [InlineData("no form")]
    public void Junction_StandsBy_WhenTheTargetCannotBeWaitedFor(string because)
    {
        _routes.Reroute = null;
        AircraftPicture target = Rolling(Blocker, AcrossAtTwo);
        List<AircraftPicture> others = [];
        switch (because)
        {
            case "two blockers":
                others.Add(Rolling("DAL3", AcrossAtThree));
                break;
            case "not rolling":
                target = target with { Rolling = false };
                break;
            case "on the ramp":
                target = target with { OnMovementArea = false };
                break;
            case "pending order":
                target = target with { Told = [new PendingOrder(OrderKind.Other, null, FromAi: false)] };
                break;
            case "held up":
                target = target with { HeldUpBy = [new HeldUp(Bystander, HoldCause.Yields)] };
                break;
            default:
                _hostsForm = null;
                break;
        }

        Assert.Null(Assert.IsType<TaxiChoice.Standby>(Choose([target, .. others])).NeverEnds);
    }

    /// <summary>A crossing aircraft that waits on the asker holds it no more than it did before a junction counted.</summary>
    [Fact]
    public void JunctionBlockerThatWaitsOnTheAsker_IsNoReasonToWait_NorToGoRound()
    {
        _waits.Set("test", Blocker, Asker);

        AssertIssued(_routes.First, "", Choose(Rolling(Blocker, AcrossAtTwo)));
    }

    /// <summary>The crossing aircraft waits on the asker and the head-on one does not: the asker stands by for that one, in no circle.</summary>
    [Fact]
    public void HeadOnBesideAJunctionBlockerThatWaitsOnTheAsker_IsStoodByFor()
    {
        _routes.Reroute = null;
        _waits.Set("test", "DAL3", Asker);

        TaxiChoice choice = Choose(Rolling(Blocker, Against), Rolling("DAL3", AcrossAtTwo));

        TaxiChoice.Standby standby = Assert.IsType<TaxiChoice.Standby>(choice);
        Assert.Equal(($"{Blocker} head-on on the route", null), (standby.Logged, standby.NeverEnds));
    }

    /// <summary>The blocker waits on the asker, and a third aircraft crosses the reroute that breaks the circle.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RerouteOutOfACircle_IsIssued_ThoughAThirdAircraftCrossesIt(bool isHeadOn)
    {
        _waits.Set("test", Blocker, Asker);
        AircraftPicture third = Rolling("DAL3", Route((80, -3000, 3000), (70, 0, 3000), (81, 1000, 3000)));

        TaxiChoice choice = Choose(isHeadOn ? Driving(Blocker, Against) : At(Blocker, 1500, 0), third);

        AssertIssued(_routes.Reroute, RerouteText, choice);
    }

    /// <summary>A crossing aircraft is given way to where the host allows it, and holds the asker on its exit no other way.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AskerOnItsExitClearOfTheRunway_GivesWayAtAJunction_OrIsTaxiedPlain(bool hostAllowsIt)
    {
        _asker = _asker with { StoppedOnRunwayExit = true };
        _hostsForm = hostAllowsIt ? TrafficConditionForm.GiveWay : null;

        TaxiChoice choice = Choose(Rolling(Blocker, AcrossAtTwo));

        if (hostAllowsIt)
        {
            AssertConditional(TrafficConditionForm.GiveWay, $"gives way to {Blocker}", choice);
            return;
        }

        AssertIssued(_routes.First, "", choice);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AskerOnItsExitClearOfTheRunway_WaitsBehindAHeadOn_OrStandsBy(bool hostAllowsIt)
    {
        _routes.Reroute = null;
        _asker = _asker with { StoppedOnRunwayExit = true };
        _hostsForm = hostAllowsIt ? TrafficConditionForm.Behind : null;

        TaxiChoice choice = Choose(Rolling(Blocker, Against));

        if (hostAllowsIt)
        {
            AssertConditional(TrafficConditionForm.Behind, $"behind {Blocker}", choice);
            return;
        }

        AssertStandsByFor($"{Blocker} head-on on the route", choice);
    }

    /// <summary>A condition names one aircraft: one more that crosses keeps it from being given, and holds the asker no more than before.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AskerOnItsExitClearOfTheRunway_IsGivenNoCondition_WhenASecondAircraftCrosses(bool isHeadOn)
    {
        _routes.Reroute = null;
        _asker = _asker with { StoppedOnRunwayExit = true };
        _hostsForm = TrafficConditionForm.Behind;

        TaxiChoice choice = Choose(Rolling(Blocker, isHeadOn ? Against : AcrossAtTwo), Rolling("DAL3", AcrossAtThree));

        if (isHeadOn)
        {
            AssertStandsByFor($"{Blocker} head-on on the route", choice);
            return;
        }

        AssertIssued(_routes.First, "", choice);
    }

    [Fact]
    public void AskerOnItsExitClearOfTheRunway_IsGivenNoCondition_WhenTheCrossingAircraftWaitsOnIt()
    {
        _asker = _asker with { StoppedOnRunwayExit = true };
        _waits.Set("test", Blocker, Asker);

        AssertIssued(_routes.First, "", Choose(Rolling(Blocker, AcrossAtTwo)));
    }

    /// <summary>An aircraft with its tail inside a runway is moved clear of it, and is told to wait for nobody.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AskerWithItsTailInsideARunway_IsNotHeldForAJunction_AndStandsByForAHeadOn(bool isOnItsExit)
    {
        _routes.Reroute = null;
        _asker = _asker with { StoppedOnRunwayExit = isOnItsExit, TailInsideRunway = true };

        AssertIssued(_routes.First, "", Choose(Rolling(Blocker, AcrossAtTwo)));
        _hostsForm = TrafficConditionForm.Behind;
        AssertStandsByFor($"{Blocker} head-on on the route", Choose(Rolling(Blocker, Against)));
    }

    /// <summary>The blocker rolls in line behind another, which rolls on with an order to wait for the asker, in the picture or not yet.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TargetBehindOneToldToWaitForTheAsker_IsNotWaitedFor(bool isInThePicture)
    {
        _routes.Reroute = null;
        AircraftPicture ahead = Rolling(Bystander, FarAway);
        if (isInThePicture)
        {
            ahead = ahead with { Told = [new PendingOrder(OrderKind.Other, Asker, FromAi: false)] };
        }
        else
        {
            _issued[Bystander] = new IssuedRoute(FarAway, Now, InFlight: true, WaitsFor: Asker);
        }

        TaxiChoice choice = Choose(Rolling(Blocker, AcrossAtTwo) with { HeldUpBy = [new HeldUp(Bystander, HoldCause.InTrail)] }, ahead);

        AssertStandsByFor($"{Blocker} crossing on the route", choice);
    }

    /// <summary>The picture does not say whom an aircraft told to follow another follows.</summary>
    [Fact]
    public void TargetToldToFollowAnother_IsNotWaitedFor()
    {
        _routes.Reroute = null;

        TaxiChoice choice = Choose(Rolling(Blocker, AcrossAtTwo) with { Place = new Place(PlaceKind.Following, null) });

        AssertStandsByFor($"{Blocker} crossing on the route", choice);
    }

    /// <summary>
    /// A third aircraft drives the first choice the other way 450 s from now, long after the asker on a plain taxi. Nothing says how long an
    /// asker told to wait where it stands is there; one that gives way down its route is no later for it.
    /// </summary>
    [Theory]
    [InlineData(TrafficConditionForm.Behind, true)]
    [InlineData(TrafficConditionForm.Behind, false)]
    [InlineData(TrafficConditionForm.GiveWay, true)]
    public void AThirdAircraftAgainstTheRouteMuchLater_KeepsTheAskerFromWaitingBehind(TrafficConditionForm form, bool thirdRolls)
    {
        _routes.Reroute = null;
        _hostsForm = form;
        FieldRoute muchLater = Route((90, 3000, -9000), (4, 3000, 0), (3, 2000, 0), (91, 2000, -9000));
        AircraftPicture third = Rolling("DAL3", muchLater) with { Rolling = thirdRolls };

        TaxiChoice choice = Choose(Rolling(Blocker, AcrossAtTwo), third);

        if (form == TrafficConditionForm.GiveWay)
        {
            AssertConditional(form, $"gives way to {Blocker}", choice);
            return;
        }

        AssertStandsByFor($"{Blocker} crossing on the route", choice);
    }

    /// <summary>
    /// The blocker was told to wait for the asker, and the instruction is not dispatched yet. Rolling, it drives on, so the asker stands
    /// by with no condition; standing, it is in a circle of waits with the asker, which drives up to it.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BlockerJustToldToWaitForTheAsker_IsNeverWaitedForInTurn(bool rolling)
    {
        _routes.Reroute = null;
        _issued[Blocker] = new IssuedRoute(Route((60, 5000, 0), (61, 6000, 0)), Now, InFlight: true, WaitsFor: Asker);

        TaxiChoice choice = Choose(Rolling(Blocker, AcrossAtTwo) with { Rolling = rolling });

        if (rolling)
        {
            Assert.Null(Assert.IsType<TaxiChoice.Standby>(choice).NeverEnds);
            return;
        }

        AssertIssued(_routes.First, "", choice);
    }

    /// <summary>
    /// The asker stops clear of the wings of the one it gives way to. A wider one that comes to the junction first in the same line, held up
    /// so that nothing says when, cannot pass the asker there, and the one behind it never passes either.
    /// </summary>
    [Theory]
    [InlineData(150, 300, false, false, true, TrafficConditionForm.GiveWay)]
    [InlineData(100, 300, false, false, false, TrafficConditionForm.GiveWay)]
    [InlineData(150, 1600, false, false, false, TrafficConditionForm.GiveWay)]
    [InlineData(150, 300, true, false, false, TrafficConditionForm.GiveWay)]
    [InlineData(150, 300, false, true, false, TrafficConditionForm.GiveWay)]
    [InlineData(150, 300, false, false, false, TrafficConditionForm.Behind)]
    public void Junction_BeforeAWiderAircraftHeldUpInTheSameLine_IsNotGivenWayAt(
        double wingspanFt,
        double toTheJunctionFt,
        bool startIsKnown,
        bool fromTheOtherSide,
        bool standsBy,
        TrafficConditionForm form
    )
    {
        _routes.Reroute = null;
        _hostsForm = form;
        AircraftPicture heldUp = Rolling("DAL3", fromTheOtherSide ? Route((15, 1000, -1000), (2, 1000, 0), (16, 1000, 1000)) : AcrossAtTwo);
        heldUp = heldUp with
        {
            Kind = heldUp.Kind with { WingspanFt = wingspanFt },
            Position = new FieldPoint(1000, fromTheOtherSide ? -toTheJunctionFt : toTheJunctionFt),
            Facing = fromTheOtherSide ? North : South,
            HeldUpBy = [new HeldUp(Bystander, HoldCause.Yields)],
            Route = heldUp.Route! with { StartsInSeconds = startIsKnown ? 1000 : null },
        };

        AircraftPicture behindIt = Rolling(Blocker, AcrossAtTwo) with { HeldUpBy = [new HeldUp("DAL3", HoldCause.InTrail)] };

        TaxiChoice choice = Choose(behindIt, heldUp, At(Bystander, 0, 9000));

        if (standsBy)
        {
            Assert.Null(Assert.IsType<TaxiChoice.Standby>(choice).NeverEnds);
            return;
        }

        AssertConditional(form, (form == TrafficConditionForm.Behind) ? $"behind {Blocker}" : $"gives way to {Blocker}", choice);
    }

    private TrafficConditionForm? ConditionFor(WordedRoute route, RouteConflict conflict)
    {
        Assert.Same(_routes.First, route);
        return _hostsForm;
    }

    private static AircraftPicture Rolling(string id, FieldRoute route) =>
        Driving(id, route) with
        {
            Rolling = true,
            OnMovementArea = true,
            Place = new Place(PlaceKind.Taxiing, null),
        };

    /// <summary>The asker stands by in a wait that ends.</summary>
    private static void AssertStandsByFor(string logged, TaxiChoice choice)
    {
        TaxiChoice.Standby standby = Assert.IsType<TaxiChoice.Standby>(choice);
        Assert.Equal((logged, null), (standby.Logged, standby.NeverEnds));
    }

    private void AssertConditional(TrafficConditionForm form, string why, TaxiChoice choice)
    {
        TaxiChoice.Issue issue = Assert.IsType<TaxiChoice.Issue>(choice);
        Assert.Same(_routes.First, issue.Route);
        Assert.Equal((new TrafficCondition(form, Blocker), why), (issue.Condition, issue.Why));
    }
}
