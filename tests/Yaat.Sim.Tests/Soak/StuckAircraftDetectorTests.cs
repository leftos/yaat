using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Soak;
using Yaat.Sim.Soak.Detectors;

namespace Yaat.Sim.Tests.Soak;

public class StuckAircraftDetectorTests
{
    private const double OrphanIas = 250;
    private const double OrphanAltitude = 8000;

    private static SoakTickContext Context(double elapsed, IReadOnlyList<AircraftState> snapshot) =>
        new()
        {
            ElapsedSeconds = elapsed,
            Snapshot = [.. snapshot],
            Anomalies = [],
            Conflicts = [],
            EramConflicts = [],
            LogRecords = [],
        };

    private static IReadOnlyList<SoakFinding> Run(List<AircraftState> snapshot, int until, Action<int>? beforeTick = null)
    {
        var aggregator = new FindingAggregator();
        var detector = new StuckAircraftDetector(aggregator);
        for (int t = 0; t <= until; t++)
        {
            beforeTick?.Invoke(t);
            detector.Observe(Context(t, snapshot));
        }

        detector.Finish(Context(until, snapshot));
        return aggregator.Finish(until);
    }

    private static (AirportGroundLayout Layout, RunwayInfo Runway, GroundNode Bar) Oak28R() =>
        RunwayBarFixture.RunwayBar("OAK", "28R") ?? throw new InvalidOperationException("no OAK 28R bar");

    private static AircraftState OnGround(string callsign, LatLon position, Phase phase)
    {
        var aircraft = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
            Position = position,
            IsOnGround = true,
            AirportId = "OAK",
            FlightPlan = new AircraftFlightPlan
            {
                FlightRules = "IFR",
                Departure = "KOAK",
                Destination = "KLAX",
            },
            Phases = new PhaseList(),
        };
        aircraft.Phases.Add(phase);
        return aircraft;
    }

    private static AircraftState StoppedTaxier(string callsign = "AAL1") =>
        OnGround(callsign, GeoMath.ProjectPoint(Oak28R().Bar.Position, new TrueHeading(90), 0.2), new TaxiingPhase());

    private static void AssertStuck(IReadOnlyList<SoakFinding> findings, string subject, double first, string message)
    {
        SoakFinding finding = Assert.Single(findings);
        Assert.Equal(StuckAircraftDetector.DetectorId, finding.DetectorId);
        Assert.Equal(subject, finding.SubjectKey);
        Assert.Equal(SoakTier.Progress, finding.Tier);
        Assert.Equal("Warning", finding.Severity);
        Assert.Equal(first, finding.SimTimeFirst);
        Assert.Equal(message, finding.Message);
        Assert.Equal(["AAL1"], finding.Aircraft);
    }

    [Fact]
    public void StoppedTaxier_181s_Opens()
    {
        Assert.Equal("stuck-aircraft", StuckAircraftDetector.DetectorId);
        AssertStuck(Run([StoppedTaxier()], 181), "AAL1", 180, "Taxiing: no net movement for 180s");
    }

    [Fact]
    public void StoppedTaxier_179s_MakesNoFinding() => Assert.Empty(Run([StoppedTaxier()], 179));

    [Fact]
    public void HeldForReleaseTaxier_181s_Opens()
    {
        AircraftState taxier = StoppedTaxier();
        taxier.Ground.HeldForRelease = true;

        AssertStuck(Run([taxier], 181), "AAL1", 180, "Taxiing: no net movement for 180s");
    }

    [Fact]
    public void Moving50Ft_ResetsTheStall()
    {
        AircraftState taxier = StoppedTaxier();
        IReadOnlyList<SoakFinding> findings = Run(
            [taxier],
            281,
            t =>
            {
                if (t == 100)
                {
                    taxier.Position = GeoMath.ProjectPoint(taxier.Position, new TrueHeading(270), 51.0 / GeoMath.FeetPerNm);
                }
            }
        );

        AssertStuck(findings, "AAL1", 280, "Taxiing: no net movement for 180s");
    }

    [Fact]
    public void Yielding599s_MakesNoFinding()
    {
        AircraftState taxier = StoppedTaxier();
        taxier.Ground.AutoYieldTarget = "UAL2";

        Assert.Empty(Run([taxier], 599));
    }

    [Fact]
    public void Yielding601s_Opens()
    {
        AircraftState taxier = StoppedTaxier();
        taxier.Ground.AutoYieldTarget = "UAL2";

        AssertStuck(Run([taxier], 601), "AAL1", 600, "Taxiing: no net movement for 600s while yielding to UAL2");
    }

    [Fact]
    public void YieldedThenReleased_KeepsTheYieldingThreshold()
    {
        AircraftState taxier = StoppedTaxier();
        taxier.Ground.AutoYieldTarget = "UAL2";
        void release(int t)
        {
            if (t == 10)
            {
                taxier.Ground.AutoYieldTarget = null;
            }
        }

        Assert.Empty(Run([taxier], 599, release));
        taxier.Ground.AutoYieldTarget = "UAL2";
        AssertStuck(Run([taxier], 601, release), "AAL1", 600, "Taxiing: no net movement for 600s");
    }

    [Fact]
    public void OrderedHold_MakesNoFinding()
    {
        AircraftState taxier = StoppedTaxier();
        taxier.Ground.Hold = HoldDirective.HoldPosition;

        Assert.Empty(Run([taxier], 700));
    }

    [Fact]
    public void NonMovementPhase_MakesNoFinding()
    {
        AircraftState linedUp = OnGround("AAL1", Oak28R().Bar.Position, new LinedUpAndWaitingPhase());

        Assert.Empty(Run([linedUp], 700));
    }

    private static RunwayInfo Oak28L() => NavigationDatabase.Instance.GetRunway("OAK", "28L") ?? throw new InvalidOperationException("no OAK 28L");

    private static AircraftState HoldingShort(string callsign, HoldShortReason reason)
    {
        (_, RunwayInfo runway, GroundNode bar) = Oak28R();
        var point = new HoldShortPoint
        {
            NodeId = bar.Id,
            Reason = reason,
            TargetName = runway.Designator,
        };
        AircraftState holding = OnGround(callsign, bar.Position, new HoldingShortPhase(point, HoldShortArrival.HeldShort));
        holding.Phases!.AssignedRunway = runway;
        return holding;
    }

    private static AircraftState DepartureTaxier(string callsign, RunwayInfo? runway, string? yieldTo)
    {
        AircraftState taxier = StoppedTaxier(callsign);
        taxier.Phases!.AssignedRunway = runway;
        taxier.Ground.AutoYieldTarget = yieldTo;
        return taxier;
    }

    [Fact]
    public void DepartureChainEndingAtItsRunwayHoldShort_IsExempt()
    {
        AircraftState holding = HoldingShort("UAL3", HoldShortReason.DestinationRunway);
        AircraftState middle = DepartureTaxier("SWA2", Oak28R().Runway, "UAL3");
        AircraftState taxier = DepartureTaxier("AAL1", Oak28R().Runway, "SWA2");

        Assert.Empty(Run([taxier, middle, holding], 700));
    }

    [Fact]
    public void FollowerBehindALeadHoldingShortOfItsRunway_IsExempt()
    {
        AircraftState holding = HoldingShort("UAL3", HoldShortReason.DestinationRunway);
        AircraftState follower = OnGround("AAL1", GeoMath.ProjectPoint(Oak28R().Bar.Position, new TrueHeading(90), 0.2), new FollowingPhase("UAL3"));
        follower.Phases!.AssignedRunway = Oak28R().Runway;

        Assert.Empty(Run([follower, holding], 700));
    }

    [Fact]
    public void FollowerWithAFlightPlanForAnotherAirportBehindALeadHoldingShort_OpensAt600s()
    {
        AircraftState holding = HoldingShort("UAL3", HoldShortReason.DestinationRunway);
        AircraftState follower = OnGround("AAL1", GeoMath.ProjectPoint(Oak28R().Bar.Position, new TrueHeading(90), 0.2), new FollowingPhase("UAL3"));
        follower.Phases!.AssignedRunway = Oak28R().Runway;
        follower.FlightPlan.Departure = "KSFO";
        follower.FlightPlan.Destination = "KOAK";
        follower.Ground.AutoYieldTarget = "UAL3";

        AssertStuck(Run([follower, holding], 601), "AAL1", 600, "Following UAL3: no net movement for 600s while yielding to UAL3");
    }

    [Fact]
    public void VfrLocalFollowerBehindALeadHoldingShort_IsExempt()
    {
        AircraftState holding = HoldingShort("UAL3", HoldShortReason.DestinationRunway);
        AircraftState follower = OnGround("AAL1", GeoMath.ProjectPoint(Oak28R().Bar.Position, new TrueHeading(90), 0.2), new FollowingPhase("UAL3"));
        follower.Phases!.AssignedRunway = Oak28R().Runway;
        follower.FlightPlan.Departure = "";
        follower.FlightPlan.Destination = "";
        follower.Ground.AutoYieldTarget = "UAL3";

        Assert.Empty(Run([follower, holding], 700));
    }

    [Fact]
    public void FollowerWithoutARunwayBehindALeadDepartingThatRunway_IsExempt()
    {
        (_, RunwayInfo runway, GroundNode bar) = Oak28R();
        AircraftState holding = HoldingShort("UAL3", HoldShortReason.DestinationRunway);
        var follow = new FollowingPhase("UAL3") { LeadDeparture = new FollowingPhase.LeadDepartureBar(bar.Id, runway.Designator) };
        AircraftState follower = OnGround("AAL1", GeoMath.ProjectPoint(bar.Position, new TrueHeading(90), 0.2), follow);

        Assert.Null(follower.Phases!.AssignedRunway);
        Assert.Empty(Run([follower, holding], 700));
    }

    [Fact]
    public void ArrivalExitingTheRunwayWithItsLandingRunway_OpensAt600s()
    {
        AircraftState holding = HoldingShort("UAL3", HoldShortReason.DestinationRunway);
        AircraftState arrival = OnGround("AAL1", GeoMath.ProjectPoint(Oak28R().Bar.Position, new TrueHeading(90), 0.2), new RunwayExitPhase());
        arrival.Phases!.AssignedRunway = Oak28R().Runway;
        arrival.Ground.AutoYieldTarget = "UAL3";

        AssertStuck(Run([arrival, holding], 601), "AAL1", 600, "Runway Exit: no net movement for 600s while yielding to UAL3");
    }

    [Fact]
    public void ArrivalClearingTheRunwayWithItsLandingRunway_OpensAt600s()
    {
        GroundNode bar = Oak28R().Bar;
        AircraftState holding = HoldingShort("UAL3", HoldShortReason.DestinationRunway);
        var clear = new ClearRunwayPhase(bar.Id, bar.Id);
        AircraftState arrival = OnGround("AAL1", GeoMath.ProjectPoint(bar.Position, new TrueHeading(90), 0.2), clear);
        arrival.Phases!.AssignedRunway = Oak28R().Runway;
        arrival.Ground.AutoYieldTarget = "UAL3";

        AssertStuck(Run([arrival, holding], 601), "AAL1", 600, "Clearing Runway: no net movement for 600s while yielding to UAL3");
    }

    [Fact]
    public void ArrivalBehindADepartureHoldingShort_OpensAt600s()
    {
        AircraftState holding = HoldingShort("UAL3", HoldShortReason.DestinationRunway);
        AircraftState arrival = DepartureTaxier("AAL1", null, "UAL3");

        AssertStuck(Run([arrival, holding], 601), "AAL1", 600, "Taxiing: no net movement for 600s while yielding to UAL3");
    }

    [Fact]
    public void DepartureForAnotherRunwayBehindAHoldShort_OpensAt600s()
    {
        AircraftState holding = HoldingShort("UAL3", HoldShortReason.DestinationRunway);
        AircraftState other = DepartureTaxier("AAL1", Oak28L(), "UAL3");

        AssertStuck(Run([other, holding], 601), "AAL1", 600, "Taxiing: no net movement for 600s while yielding to UAL3");
    }

    [Theory]
    [InlineData(HoldShortReason.RunwayCrossing)]
    [InlineData(HoldShortReason.ExplicitHoldShort)]
    public void ChainEndingAtANonDepartureHoldShort_OpensAt600s(HoldShortReason reason)
    {
        AircraftState holding = HoldingShort("UAL3", reason);
        AircraftState taxier = DepartureTaxier("AAL1", Oak28R().Runway, "UAL3");

        AssertStuck(Run([taxier, holding], 601), "AAL1", 600, "Taxiing: no net movement for 600s while yielding to UAL3");
    }

    [Fact]
    public void RepeatingChain_IsNotExempt()
    {
        AircraftState first = DepartureTaxier("AAL1", Oak28R().Runway, "SWA2");
        AircraftState second = DepartureTaxier("SWA2", Oak28R().Runway, "AAL1");

        IReadOnlyList<SoakFinding> findings = Run([first, second], 601);

        Assert.Equal(["AAL1", "SWA2"], findings.Select(f => f.SubjectKey));
        Assert.All(findings, f => Assert.Equal(600, f.SimTimeFirst));
    }

    [Fact]
    public void WaitEdgeToTheBarHolder_IsExempt()
    {
        AircraftState holding = HoldingShort("UAL3", HoldShortReason.DestinationRunway);
        AircraftState taxier = DepartureTaxier("AAL1", Oak28R().Runway, null);
        taxier.Ground.WaitBlockersLastPass = ["UAL3"];

        Assert.Empty(Run([taxier, holding], 700));
    }

    [Fact]
    public void WaitEdgeToADepartureForAnotherRunway_Opens()
    {
        AircraftState holding = HoldingShort("UAL3", HoldShortReason.DestinationRunway);
        AircraftState other = DepartureTaxier("SWA2", Oak28L(), "UAL3");
        AircraftState taxier = DepartureTaxier("AAL1", Oak28R().Runway, null);
        taxier.Ground.WaitBlockersLastPass = ["SWA2"];

        AssertStuck(Run([taxier, other, holding], 181), "AAL1", 180, "Taxiing: no net movement for 180s");
    }

    [Fact]
    public void WaitEdgeToAnArrival_Opens()
    {
        AircraftState holding = HoldingShort("UAL3", HoldShortReason.DestinationRunway);
        AircraftState arrival = DepartureTaxier("SWA2", null, "UAL3");
        AircraftState taxier = DepartureTaxier("AAL1", Oak28R().Runway, null);
        taxier.Ground.WaitBlockersLastPass = ["SWA2"];

        AssertStuck(Run([taxier, arrival, holding], 181), "AAL1", 180, "Taxiing: no net movement for 180s");
    }

    [Fact]
    public void WaitEdgesToTheBarHolderAndToOneNotQueued_Opens()
    {
        AircraftState holding = HoldingShort("UAL3", HoldShortReason.DestinationRunway);
        AircraftState linedUp = OnGround("SWA2", GeoMath.ProjectPoint(Oak28R().Bar.Position, new TrueHeading(0), 0.3), new LinedUpAndWaitingPhase());
        AircraftState taxier = DepartureTaxier("AAL1", Oak28R().Runway, null);
        taxier.Ground.WaitBlockersLastPass = ["UAL3", "SWA2"];

        AssertStuck(Run([taxier, linedUp, holding], 181), "AAL1", 180, "Taxiing: no net movement for 180s");
    }

    [Fact]
    public void WaitEdgesAtEachOther_AreNotExempt()
    {
        AircraftState first = DepartureTaxier("AAL1", Oak28R().Runway, null);
        AircraftState second = DepartureTaxier("SWA2", Oak28R().Runway, null);
        first.Ground.WaitBlockersLastPass = ["SWA2"];
        second.Ground.WaitBlockersLastPass = ["AAL1"];

        IReadOnlyList<SoakFinding> findings = Run([first, second], 181);

        Assert.Equal(["AAL1", "SWA2"], findings.Select(f => f.SubjectKey));
        Assert.All(findings, f => Assert.Equal(180, f.SimTimeFirst));
    }

    [Fact]
    public void BarHolderWithItsOwnYieldTarget_EndsTheChainExempt()
    {
        AircraftState holding = HoldingShort("UAL3", HoldShortReason.DestinationRunway);
        holding.Ground.AutoYieldTarget = "SWA2";
        AircraftState linedUp = OnGround("SWA2", GeoMath.ProjectPoint(Oak28R().Bar.Position, new TrueHeading(0), 0.3), new LinedUpAndWaitingPhase());
        AircraftState taxier = DepartureTaxier("AAL1", Oak28R().Runway, "UAL3");

        Assert.Empty(Run([taxier, linedUp, holding], 700));
    }

    private static (AircraftState Aircraft, LatLon Fix) Orphan()
    {
        TestVnasData.EnsureInitialized();
        (double lat, double lon) = NavigationDatabase.Instance.GetFixPosition("OAK") ?? throw new InvalidOperationException("no OAK fix");
        var fix = new LatLon(lat, lon);
        var aircraft = new AircraftState
        {
            Callsign = "AAL1",
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(fix, new TrueHeading(90), 20),
            TrueHeading = new TrueHeading(90),
            Altitude = OrphanAltitude,
            IndicatedAirspeed = OrphanIas,
            IsOnGround = false,
            AirportId = "OAK",
            FlightPlan = new AircraftFlightPlan
            {
                FlightRules = "IFR",
                Departure = "KSFO",
                Destination = "KOAK",
            },
        };
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "OAK", Position = fix });
        return (aircraft, fix);
    }

    private static void FlyOneSecond(AircraftState aircraft) =>
        aircraft.Position = GeoMath.ProjectPoint(aircraft.Position, aircraft.TrueHeading, OrphanIas / 3600.0);

    [Fact]
    public void Orphan1201sRising_Opens()
    {
        (AircraftState aircraft, LatLon fix) = Orphan();
        double distanceAtOpen = 0;
        IReadOnlyList<SoakFinding> findings = Run(
            [aircraft],
            1201,
            t =>
            {
                if (t > 0)
                {
                    FlyOneSecond(aircraft);
                }

                if (t == 1200)
                {
                    distanceAtOpen = GeoMath.DistanceNm(aircraft.Position, fix);
                }
            }
        );

        string expected = string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"orphaned: 8000 ft, hdg 90, 250 kt, {distanceAtOpen:F1} nm from OAK and rising for 1200s"
        );
        AssertStuck(findings, "orphan|AAL1", 1200, expected);
    }

    [Fact]
    public void OrphanHeadingChange_ResetsTheWindow()
    {
        (AircraftState aircraft, _) = Orphan();
        IReadOnlyList<SoakFinding> findings = Run(
            [aircraft],
            1300,
            t =>
            {
                if (t == 600)
                {
                    aircraft.TrueHeading = new TrueHeading(100);
                }

                if (t > 0)
                {
                    FlyOneSecond(aircraft);
                }
            }
        );

        Assert.Empty(findings);
    }

    private static IReadOnlyList<SoakFinding> RunOrphan(AircraftState aircraft, Action<int> at600)
    {
        return Run(
            [aircraft],
            1300,
            t =>
            {
                if (t == 600)
                {
                    at600(t);
                }

                if (t > 0)
                {
                    FlyOneSecond(aircraft);
                }
            }
        );
    }

    [Fact]
    public void OrphanConstantDistance_MakesNoFinding()
    {
        (AircraftState aircraft, _) = Orphan();

        Assert.Empty(Run([aircraft], 1300));
    }

    [Fact]
    public void OrphanFallingDistance_ResetsTheWindow()
    {
        (AircraftState aircraft, _) = Orphan();

        Assert.Empty(RunOrphan(aircraft, _ => aircraft.Position = GeoMath.ProjectPoint(aircraft.Position, new TrueHeading(270), 0.2)));
    }

    [Fact]
    public void OrphanAltitudeBand_ResetsTheWindow()
    {
        (AircraftState aircraft, _) = Orphan();

        Assert.Empty(RunOrphan(aircraft, _ => aircraft.Altitude = OrphanAltitude + 150));
    }

    [Fact]
    public void OrphanSpeedBand_ResetsTheWindow()
    {
        (AircraftState aircraft, _) = Orphan();

        Assert.Empty(RunOrphan(aircraft, _ => aircraft.IndicatedAirspeed = OrphanIas + 15));
    }

    [Fact]
    public void OrphanLastFixChange_ResetsTheWindow()
    {
        (AircraftState aircraft, LatLon fix) = Orphan();

        Assert.Empty(
            RunOrphan(
                aircraft,
                _ =>
                {
                    aircraft.Targets.NavigationRoute.Clear();
                    aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "OAKX", Position = fix });
                }
            )
        );
    }

    private static IReadOnlyList<SoakFinding> RunFlying(AircraftState aircraft) =>
        Run(
            [aircraft],
            1300,
            t =>
            {
                if (t > 0)
                {
                    FlyOneSecond(aircraft);
                }
            }
        );

    [Fact]
    public void OrphanOnAnAssignedHeadingWithAnEmptyRoute_OpensFromItsDestinationAt1200s()
    {
        (AircraftState aircraft, _) = Orphan();
        (double Lat, double Lon) koak =
            NavigationDatabase.Instance.GetAirportPosition("KOAK") ?? throw new InvalidOperationException("no KOAK position");
        var destination = new LatLon(koak.Lat, koak.Lon);
        aircraft.Targets.NavigationRoute.Clear();
        aircraft.Targets.AssignedMagneticHeading = new MagneticHeading(90);
        double distanceAtOpen = 0;
        IReadOnlyList<SoakFinding> findings = Run(
            [aircraft],
            1201,
            t =>
            {
                if (t > 0)
                {
                    FlyOneSecond(aircraft);
                }

                if (t == 1200)
                {
                    distanceAtOpen = GeoMath.DistanceNm(aircraft.Position, destination);
                }
            }
        );

        string expected = string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"orphaned: 8000 ft, hdg 90, 250 kt, {distanceAtOpen:F1} nm from KOAK and rising for 1200s"
        );
        AssertStuck(findings, "orphan|AAL1", 1200, expected);
    }

    [Fact]
    public void OrphanWithAnEmptyRouteAndNoAssignedHeading_MakesNoFinding()
    {
        (AircraftState aircraft, _) = Orphan();
        aircraft.Targets.NavigationRoute.Clear();

        Assert.Empty(RunFlying(aircraft));
    }

    [Fact]
    public void OrphanOnAnAssignedHeadingWithAnEmptyDestination_MakesNoFinding()
    {
        (AircraftState aircraft, _) = Orphan();
        aircraft.Targets.NavigationRoute.Clear();
        aircraft.Targets.AssignedMagneticHeading = new MagneticHeading(90);
        aircraft.FlightPlan.Destination = "";

        Assert.Empty(RunFlying(aircraft));
    }
}
