using Xunit;
using Yaat.Client.Tests.TestHelpers;
using Yaat.Sim;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Testing;
using static Yaat.Sim.AircraftStatusDescriber;

namespace Yaat.Client.Tests;

/// <summary>
/// Exercises the shared <see cref="AircraftStatusDescriber"/> projection that produces the Aircraft
/// List "Info" column text. The status is computed server-side from <see cref="AircraftStatusView"/>
/// (an AircraftState projection) and shipped in the DTO; these assertions pin the exact strings.
/// </summary>
public class SmartStatusTests
{
    private static string Text(AircraftStatusView v) => Describe(v).Text;

    private static AircraftStatusSeverity Severity(AircraftStatusView v) => Describe(v).Severity;

    [Fact]
    public void FinalApproach_NoLandingClearance_Critical()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "FinalApproach",
            LandingClearance = "",
            AssignedRunway = "28R",
        };
        Assert.Equal("No landing clnc · Final 28R", Text(v));
        Assert.Equal(AircraftStatusSeverity.Critical, Severity(v));
    }

    [Fact]
    public void FinalApproach_NoLandingClearance_AutoCtl_Normal()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "FinalApproach",
            LandingClearance = "",
            IsAutoClearedToLand = true,
            ActiveApproachId = "ILS28R",
        };
        Assert.Equal("ILS28R final", Text(v));
        Assert.Equal(AircraftStatusSeverity.Normal, Severity(v));
    }

    [Fact]
    public void FinalApproach_WithLandingClearance_Normal()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "FinalApproach",
            LandingClearance = "ClearedToLand",
            ActiveApproachId = "ILS28R",
        };
        Assert.Equal("ILS28R final", Text(v));
        Assert.Equal(AircraftStatusSeverity.Normal, Severity(v));
    }

    [Fact]
    public void FinalApproach_ClosedTrafficNoLandingClearance_KeepsCriticalAndSaysClosedTraffic()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "FinalApproach",
            LandingClearance = "",
            AssignedRunway = "28R",
            CircuitEnd = CircuitEnd.Closed,
        };
        Assert.Equal("No landing clnc · Final 28R, closed traffic", Text(v));
        Assert.Equal(AircraftStatusSeverity.Critical, Severity(v));
    }

    [Fact]
    public void Landing_NoLandingClearance_Critical()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "Landing",
            LandingClearance = "",
            AssignedRunway = "28R",
        };
        Assert.Equal("Landing — no clnc! · Landing 28R", Text(v));
        Assert.Equal(AircraftStatusSeverity.Critical, Severity(v));
    }

    [Fact]
    public void LandingH_NoLandingClearance_Critical()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "Landing-H",
            LandingClearance = "",
            AssignedRunway = "28R",
        };
        Assert.Equal("Landing — no clnc! · Landing 28R", Text(v));
        Assert.Equal(AircraftStatusSeverity.Critical, Severity(v));
    }

    [Fact]
    public void Landing_NoLandingClearance_AutoCtl_Normal()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "Landing",
            LandingClearance = "",
            AssignedRunway = "28R",
            IsAutoClearedToLand = true,
        };
        Assert.Equal("Landing 28R", Text(v));
        Assert.Equal(AircraftStatusSeverity.Normal, Severity(v));
    }

    [Fact]
    public void Taxiing_WithQueuePosition_AppendsOrdinal()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "Taxiing",
            AssignedRunway = "28R",
            RunwayQueuePosition = 2,
        };
        Assert.Equal("Taxi to RWY 28R (#2)", Text(v));
        Assert.Equal(AircraftStatusSeverity.Normal, Severity(v));
    }

    [Fact]
    public void Taxiing_NoQueuePosition_HasNoOrdinal()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "Taxiing",
            AssignedRunway = "28R",
            RunwayQueuePosition = 0,
        };
        Assert.Equal("Taxi to RWY 28R", Text(v));
    }

    [Fact]
    public void Taxiing_ToAnIntersection_NamesTheEntryTaxiway()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "Taxiing",
            AssignedRunway = "28R",
            RunwayQueuePosition = 2,
            RunwayQueueIntersection = "E",
        };
        Assert.Equal("Taxi to RWY 28R @ E (#2)", Text(v));
    }

    [Fact]
    public void HoldingShortOfRunway_WithQueuePosition_AppendsOrdinal()
    {
        var v = new AircraftStatusView { CurrentPhase = "Holding Short 28R", RunwayQueuePosition = 1 };
        Assert.Equal("Holding short 28R (#1)", Text(v));
    }

    [Fact]
    public void HoldingShortOfRunway_AtAnIntersection_NamesTheEntryTaxiway()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "Holding Short 28R",
            CurrentTaxiway = "E",
            RunwayQueuePosition = 1,
            RunwayQueueIntersection = "E",
        };
        Assert.Equal("Holding short 28R @ E (#1)", Text(v));
    }

    [Fact]
    public void HoldingShortOfRunway_FullLength_OmitsTheTaxiway()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "Holding Short 28R",
            CurrentTaxiway = "B",
            RunwayQueuePosition = 1,
            RunwayQueueIntersection = "",
        };
        Assert.Equal("Holding short 28R (#1)", Text(v));
    }

    /// <summary>
    /// A follower holds its place in the departure line, so its status carries the ordinal like every other
    /// ground state that shows one. Without it the aircraft behind the follower reads as next up.
    /// </summary>
    [Fact]
    public void Following_WithQueuePosition_AppendsOrdinal()
    {
        var v = new AircraftStatusView { CurrentPhase = "Following UAL123", RunwayQueuePosition = 2 };
        Assert.Equal("Following UAL123 (#2)", Text(v));
    }

    /// <summary>A follower that is not in any line — an arrival trailing a departure — shows no ordinal.</summary>
    [Fact]
    public void Following_WithoutQueuePosition_OmitsTheOrdinal()
    {
        var v = new AircraftStatusView { CurrentPhase = "Following UAL123", RunwayQueuePosition = 0 };
        Assert.Equal("Following UAL123", Text(v));
    }

    [Fact]
    public void HoldingShortToCross_KeepsItsCurrentTaxiway()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "Holding Short 28R",
            CurrentTaxiway = "B",
            RunwayQueuePosition = 0,
        };
        Assert.Equal("Holding short 28R @ B", Text(v));
    }

    [Fact]
    public void HandoffPeer_Warning()
    {
        var v = new AircraftStatusView
        {
            HandoffPeer = "conn123",
            HandoffPeerSectorCode = "NR",
            Altitude = 5000,
        };
        Assert.Equal("HO → NR · 5,000, on course", Text(v));
        Assert.Equal(AircraftStatusSeverity.Warning, Severity(v));
    }

    [Fact]
    public void HandoffPeer_NoSectorCode_UsesConnectionId()
    {
        var v = new AircraftStatusView
        {
            HandoffPeer = "conn123",
            HandoffPeerSectorCode = null,
            Altitude = 5000,
        };
        Assert.Equal("HO → conn123 · 5,000, on course", Text(v));
        Assert.Equal(AircraftStatusSeverity.Warning, Severity(v));
    }

    [Fact]
    public void Airborne_NoPhase_NoSid_NoAlt_NoRoute_NotDelayed_Warning()
    {
        var v = new AircraftStatusView
        {
            IsOnGround = false,
            CurrentPhase = "",
            ActiveSidId = "",
            ActiveStarId = "",
            AssignedAltitude = null,
            VerticalSpeed = 0,
            Altitude = 5000,
        };
        Assert.Equal("No altitude asgn · 5,000, on course", Text(v));
        Assert.Equal(AircraftStatusSeverity.Warning, Severity(v));
    }

    [Fact]
    public void Airborne_NoPhase_WithSid_NoWarning()
    {
        var v = new AircraftStatusView
        {
            IsOnGround = false,
            CurrentPhase = "",
            ActiveSidId = "OAK5",
            AssignedAltitude = null,
            VerticalSpeed = 500,
        };
        Assert.NotEqual("No altitude asgn", Text(v));
        Assert.NotEqual(AircraftStatusSeverity.Warning, Severity(v));
    }

    [Fact]
    public void Delayed_NoAltWarning_Suppressed()
    {
        var v = new AircraftStatusView
        {
            IsOnGround = false,
            CurrentPhase = "",
            ActiveSidId = "",
            ActiveStarId = "",
            AssignedAltitude = null,
            IsDelayed = true,
            VerticalSpeed = 0,
        };
        Assert.NotEqual("No altitude asgn", Text(v));
    }

    [Fact]
    public void AtParking_WithSpot()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "At Parking",
            ParkingSpot = "A12",
            IsOnGround = true,
        };
        Assert.Equal("At parking A12", Text(v));
        Assert.Equal(AircraftStatusSeverity.Normal, Severity(v));
    }

    [Fact]
    public void AtParking_NoSpot()
    {
        Assert.Equal(
            "At parking",
            Text(
                new AircraftStatusView
                {
                    CurrentPhase = "At Parking",
                    ParkingSpot = "",
                    IsOnGround = true,
                }
            )
        );
    }

    [Fact]
    public void Pushback() => Assert.Equal("Pushing back", Text(new AircraftStatusView { CurrentPhase = "Pushback", IsOnGround = true }));

    [Fact]
    public void HoldingShort_WithTarget() =>
        Assert.Equal("Holding short 28R", Text(new AircraftStatusView { CurrentPhase = "Holding Short 28R", IsOnGround = true }));

    [Fact]
    public void HoldingShort_RunwayWithCurrentTaxiway()
    {
        Assert.Equal(
            "Holding short 28R @ E",
            Text(
                new AircraftStatusView
                {
                    CurrentPhase = "Holding Short 28R",
                    CurrentTaxiway = "E",
                    IsOnGround = true,
                }
            )
        );
    }

    [Fact]
    public void HoldingShort_TaxiwayWithCurrentTaxiway()
    {
        Assert.Equal(
            "Holding short of E on C",
            Text(
                new AircraftStatusView
                {
                    CurrentPhase = "Holding Short E",
                    CurrentTaxiway = "C",
                    IsOnGround = true,
                }
            )
        );
    }

    [Fact]
    public void HoldingShort_TaxiwayNoCurrentTaxiway() =>
        Assert.Equal("Holding short of E", Text(new AircraftStatusView { CurrentPhase = "Holding Short E", IsOnGround = true }));

    [Fact]
    public void Taxiing_WithRunway_WithRoute()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "Taxiing",
            AssignedRunway = "28R",
            TaxiRoute = "A B C D E",
            IsOnGround = true,
        };
        Assert.Equal("Taxi to RWY 28R via A B C D E", Text(v));
    }

    [Fact]
    public void Taxiing_NoRunway_NoRoute()
    {
        Assert.Equal(
            "Taxiing",
            Text(
                new AircraftStatusView
                {
                    CurrentPhase = "Taxiing",
                    AssignedRunway = "",
                    TaxiRoute = "",
                    IsOnGround = true,
                }
            )
        );
    }

    [Fact]
    public void LinedUpAndWaiting()
    {
        Assert.Equal(
            "LUAW 28R",
            Text(
                new AircraftStatusView
                {
                    CurrentPhase = "LinedUpAndWaiting",
                    AssignedRunway = "28R",
                    IsOnGround = true,
                }
            )
        );
    }

    [Fact]
    public void Takeoff() => Assert.Equal("Takeoff 28R", Text(new AircraftStatusView { CurrentPhase = "Takeoff", AssignedRunway = "28R" }));

    [Fact]
    public void LiningUp_CrossRunway_ShowsDepartureRunway()
    {
        // Cross-runway closed traffic (takeoff 33, pattern 28R): AssignedRunway is the
        // pattern runway, but the lineup/takeoff status must show the departure runway.
        Assert.Equal(
            "Lining up 33",
            Text(
                new AircraftStatusView
                {
                    CurrentPhase = "LiningUp",
                    AssignedRunway = "28R",
                    LineupRunway = "33",
                    IsOnGround = true,
                }
            )
        );
        Assert.Equal(
            "Takeoff 33",
            Text(
                new AircraftStatusView
                {
                    CurrentPhase = "Takeoff",
                    AssignedRunway = "28R",
                    LineupRunway = "33",
                }
            )
        );
    }

    [Fact]
    public void InitialClimb_WithSid()
    {
        Assert.Equal(
            "Departing 28R, OAK5",
            Text(
                new AircraftStatusView
                {
                    CurrentPhase = "InitialClimb",
                    DepartureRunway = "28R",
                    ActiveSidId = "OAK5",
                }
            )
        );
    }

    [Fact]
    public void InitialClimb_Sid_TakesPrecedence_WithTargetAltitude()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "InitialClimb",
            DepartureRunway = "28R",
            ActiveSidId = "OAK5",
            Departure = new OnCourseDeparture(),
            TargetAltitude = 5000,
        };
        Assert.Equal("Departing 28R, OAK5, ↑ 5,000", Text(v));
    }

    [Fact]
    public void InitialClimb_FlyHeading_NoTurn()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "InitialClimb",
            DepartureRunway = "28R",
            Departure = new FlyHeadingDeparture(new MagneticHeading(270), null),
            TargetAltitude = 3000,
        };
        Assert.Equal("Departing 28R, hdg 270, ↑ 3,000", Text(v));
    }

    [Fact]
    public void InitialClimb_FlyHeading_WithTurnDirection()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "InitialClimb",
            DepartureRunway = "28R",
            Departure = new FlyHeadingDeparture(new MagneticHeading(270), TurnDirection.Right),
            TargetAltitude = 3000,
        };
        Assert.Equal("Departing 28R, right turn hdg 270, ↑ 3,000", Text(v));
    }

    [Fact]
    public void InitialClimb_RelativeTurn()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "InitialClimb",
            DepartureRunway = "28R",
            Departure = new RelativeTurnDeparture(90, TurnDirection.Right),
            TargetAltitude = 2000,
        };
        Assert.Equal("Departing 28R, right turn 90°, ↑ 2,000", Text(v));
    }

    [Fact]
    public void InitialClimb_OnCourse()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "InitialClimb",
            DepartureRunway = "28R",
            Departure = new OnCourseDeparture(),
            TargetAltitude = 5000,
        };
        Assert.Equal("Departing 28R, on course, ↑ 5,000", Text(v));
    }

    [Fact]
    public void InitialClimb_DirectFix()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "InitialClimb",
            DepartureRunway = "28R",
            Departure = new DirectFixDeparture("VPMID", 37.5, -122.2, null),
            TargetAltitude = 3000,
        };
        Assert.Equal("Departing 28R, → VPMID, ↑ 3,000", Text(v));
    }

    [Fact]
    public void InitialClimb_RunwayHeading()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "InitialClimb",
            DepartureRunway = "28R",
            Departure = new RunwayHeadingDeparture(),
            TargetAltitude = 3000,
        };
        Assert.Equal("Departing 28R, runway heading, ↑ 3,000", Text(v));
    }

    [Fact]
    public void InitialClimb_DefaultDeparture_Ifr_ShowsRouteFix()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "InitialClimb",
            DepartureRunway = "28R",
            Departure = new DefaultDeparture(),
            NavigatingTo = "SUTRO",
            TargetAltitude = 5000,
        };
        Assert.Equal("Departing 28R, → SUTRO, ↑ 5,000", Text(v));
    }

    [Fact]
    public void InitialClimb_DefaultDeparture_Vfr_RunwayHeading()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "InitialClimb",
            DepartureRunway = "28R",
            Departure = new DefaultDeparture(),
            NavigatingTo = "",
            TargetAltitude = 1400,
        };
        Assert.Equal("Departing 28R, runway heading, ↑ 1,400", Text(v));
    }

    [Fact]
    public void InitialClimb_ClosedTraffic_ViaPatternDirection()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "InitialClimb",
            DepartureRunway = "28R",
            PatternDirection = "Right",
            TargetAltitude = 1400,
        };
        Assert.Equal("Departing 28R, right traffic, ↑ 1,400", Text(v));
    }

    [Fact]
    public void InitialClimb_ClosedTraffic_ViaInstruction()
    {
        // No PatternDirection (e.g. after a snapshot restore where it survives but the
        // instruction degraded) — the live ClosedTrafficDeparture still renders the leg.
        var v = new AircraftStatusView
        {
            CurrentPhase = "InitialClimb",
            DepartureRunway = "28R",
            Departure = new ClosedTrafficDeparture(PatternDirection.Left, null, null),
            TargetAltitude = 1400,
        };
        Assert.Equal("Departing 28R, left traffic, ↑ 1,400", Text(v));
    }

    [Fact]
    public void InitialClimb_TargetAltitude_FlightLevel()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "InitialClimb",
            DepartureRunway = "28R",
            Departure = new OnCourseDeparture(),
            TargetAltitude = 23000,
        };
        Assert.Equal("Departing 28R, on course, ↑ FL230", Text(v));
    }

    [Fact]
    public void InitialClimb_NoDeparture_FallsBackToAssignedHeading()
    {
        // No retained departure instruction (or one not yet set): fall back to the
        // assigned magnetic heading. No target altitude → no vertical suffix.
        var v = new AircraftStatusView
        {
            CurrentPhase = "InitialClimb",
            DepartureRunway = "28R",
            Departure = null,
            AssignedHeading = new MagneticHeading(280),
            NavigatingTo = "",
        };
        Assert.Equal("Departing 28R, hdg 280", Text(v));
    }

    [Fact]
    public void ApproachNav_WithRoute()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "ApproachNav",
            ActiveApproachId = "ILS28R",
            NavigationRouteCount = 3,
            NavigationRouteDisplay = "CEPIN DUMBA AXMUL",
        };
        Assert.Equal("ILS28R → CEPIN DUMBA AXMUL", Text(v));
    }

    [Fact]
    public void HoldingPattern_WithFix() =>
        Assert.Equal("Holding at CEPIN", Text(new AircraftStatusView { CurrentPhase = "HoldingPattern", NavigatingTo = "CEPIN" }));

    [Fact]
    public void Landing_WithClearance()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "Landing",
            LandingClearance = "ClearedToLand",
            ClearedRunway = "28R",
            AssignedRunway = "28R",
        };
        Assert.Equal("Landing 28R", Text(v));
        Assert.Equal(AircraftStatusSeverity.Normal, Severity(v));
    }

    [Fact]
    public void GoAround() => Assert.Equal("Go-around 28R", Text(new AircraftStatusView { CurrentPhase = "GoAround", ClearedRunway = "28R" }));

    [Fact]
    public void PatternDownwind()
    {
        Assert.Equal(
            "Left downwind 28R",
            Text(
                new AircraftStatusView
                {
                    CurrentPhase = "Downwind",
                    PatternDirection = "Left",
                    AssignedRunway = "28R",
                }
            )
        );
    }

    [Fact]
    public void TouchAndGo() => Assert.Equal("Touch-and-go 28R", Text(new AircraftStatusView { CurrentPhase = "TouchAndGo", ClearedRunway = "28R" }));

    [Fact]
    public void NoPhase_OnGround_Stationary()
    {
        Assert.Equal(
            "On ground",
            Text(
                new AircraftStatusView
                {
                    CurrentPhase = "",
                    IsOnGround = true,
                    GroundSpeed = 3,
                }
            )
        );
    }

    [Fact]
    public void NoPhase_Climbing_WithAssignedAlt()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "",
            IsOnGround = false,
            VerticalSpeed = 1500,
            AssignedAltitude = 10000,
            ActiveSidId = "OAK5",
        };
        Assert.Equal("↑ 10,000", Text(v));
    }

    [Fact]
    public void NoPhase_Climbing_NoAssignedAlt()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "",
            IsOnGround = false,
            VerticalSpeed = 1500,
            AssignedAltitude = null,
            ActiveSidId = "OAK5",
        };
        Assert.Equal("Climbing", Text(v));
    }

    [Fact]
    public void NoPhase_Climbing_WithNavRoute()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "",
            IsOnGround = false,
            VerticalSpeed = 1500,
            AssignedAltitude = 24000,
            NavigationRouteCount = 2,
            NavigationRouteDisplay = "OAK SFO",
            ActiveSidId = "OAK5",
        };
        Assert.Equal("↑ FL240 → OAK SFO", Text(v));
    }

    [Fact]
    public void NoPhase_Descending_WithAssignedAlt()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "",
            IsOnGround = false,
            VerticalSpeed = -1500,
            AssignedAltitude = 5000,
            ActiveStarId = "STAR1",
        };
        Assert.Equal("↓ 5,000", Text(v));
    }

    [Fact]
    public void NoPhase_Level_WithNavRoute()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "",
            IsOnGround = false,
            VerticalSpeed = 0,
            NavigationRouteCount = 3,
            NavigationRouteDisplay = "OAK SFO LAX",
            ActiveSidId = "OAK5",
        };
        Assert.Equal("→ OAK SFO LAX", Text(v));
    }

    [Fact]
    public void NoPhase_Level_NavigatingToFix()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "",
            IsOnGround = false,
            VerticalSpeed = 0,
            NavigatingTo = "CEPIN",
            ActiveSidId = "OAK5",
        };
        Assert.Equal("→ CEPIN", Text(v));
    }

    [Fact]
    public void NoPhase_Level_NothingSet()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "",
            IsOnGround = false,
            VerticalSpeed = 0,
            NavigatingTo = "",
            Altitude = 35000,
            ActiveSidId = "OAK5",
        };
        Assert.Equal("FL350, on course", Text(v));
    }

    [Fact]
    public void NoPhase_Level_AssignedHeading()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "",
            IsOnGround = false,
            VerticalSpeed = 0,
            NavigatingTo = "",
            Altitude = 35000,
            AssignedHeading = new MagneticHeading(270),
        };
        Assert.Equal("FL350, on course, hdg 270", Text(v));
    }

    [Fact]
    public void Phase_AssignedHeading_SuppressedOnPatternLeg()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "Downwind",
            PatternDirection = "Left",
            AssignedRunway = "28R",
            AssignedHeading = new MagneticHeading(90),
        };
        Assert.Equal("Left downwind 28R", Text(v));
    }

    [Fact]
    public void Phase_AssignedHeading_KeptOnProceedToFix()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "ProceedToFix",
            NavigatingTo = "OAKEY",
            AssignedHeading = new MagneticHeading(270),
        };
        Assert.Equal("Proceeding to OAKEY, hdg 270", Text(v));
    }

    [Fact]
    public void FormatAltitudeCompact_Below18000() => Assert.Equal("10,000", FormatAltitudeCompact(10000));

    [Fact]
    public void FormatAltitudeCompact_AtOrAbove18000() => Assert.Equal("FL350", FormatAltitudeCompact(35000));

    [Fact]
    public void FormatAltitudeCompact_FL180() => Assert.Equal("FL180", FormatAltitudeCompact(18000));

    [Fact]
    public void HoldPresentPosition() => Assert.Equal("Hold present position", Text(new AircraftStatusView { CurrentPhase = "HPP-L" }));

    [Fact]
    public void STurns() => Assert.Equal("S-turns", Text(new AircraftStatusView { CurrentPhase = "S-Turns" }));

    [Fact]
    public void Following() => Assert.Equal("Following UAL456", Text(new AircraftStatusView { CurrentPhase = "Following UAL456" }));

    [Fact]
    public void TurnPhase() => Assert.Equal("Left 90", Text(new AircraftStatusView { CurrentPhase = "TurnL90" }));

    [Fact]
    public void RunwayExit() => Assert.Equal("Exiting runway", Text(new AircraftStatusView { CurrentPhase = "Runway Exit" }));

    [Fact]
    public void PatternEntry_FallbackWithoutKind() =>
        Assert.Equal("Right pattern entry", Text(new AircraftStatusView { CurrentPhase = "Pattern Entry", PatternDirection = "Right" }));

    [Fact]
    public void MidfieldCrossing() =>
        Assert.Equal("Midfield crossing 28R", Text(new AircraftStatusView { CurrentPhase = "MidfieldCrossing", AssignedRunway = "28R" }));

    [Fact]
    public void InterceptCourse_WithApproach() =>
        Assert.Equal("Intercepting ILS28R", Text(new AircraftStatusView { CurrentPhase = "InterceptCourse", ActiveApproachId = "ILS28R" }));

    [Fact]
    public void InterceptCourse_NoApproach() =>
        Assert.Equal("Intercepting course", Text(new AircraftStatusView { CurrentPhase = "InterceptCourse", ActiveApproachId = null }));

    [Fact]
    public void ProceedToFix() =>
        Assert.Equal("Proceeding to OAKEY", Text(new AircraftStatusView { CurrentPhase = "ProceedToFix", NavigatingTo = "OAKEY" }));

    [Fact]
    public void StopAndGo() => Assert.Equal("Stop-and-go 28R", Text(new AircraftStatusView { CurrentPhase = "StopAndGo", ClearedRunway = "28R" }));

    [Fact]
    public void LowApproach() =>
        Assert.Equal("Low approach 28R", Text(new AircraftStatusView { CurrentPhase = "LowApproach", ClearedRunway = "28R" }));

    [Fact]
    public void AirTaxi() => Assert.Equal("Air taxi", Text(new AircraftStatusView { CurrentPhase = "AirTaxi" }));

    [Fact]
    public void CrossingRunway() => Assert.Equal("Crossing runway", Text(new AircraftStatusView { CurrentPhase = "Crossing Runway" }));

    [Fact]
    public void HoldingAfterExit() => Assert.Equal("Clear of runway", Text(new AircraftStatusView { CurrentPhase = "Holding After Exit" }));

    [Fact]
    public void AlertPriority_HandoffOverridesPhase()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "Taxiing",
            HandoffPeer = "conn1",
            HandoffPeerSectorCode = "NR",
        };
        Assert.Equal("HO → NR · Taxiing", Text(v));
        Assert.Equal(AircraftStatusSeverity.Warning, Severity(v));
    }

    [Fact]
    public void AlertPriority_FinalNoClearanceOverridesHandoff()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "FinalApproach",
            LandingClearance = "",
            HandoffPeer = "conn1",
            AssignedRunway = "28R",
        };
        Assert.Equal("No landing clnc · Final 28R", Text(v));
        Assert.Equal(AircraftStatusSeverity.Critical, Severity(v));
    }

    [Fact]
    public void Alert_PrependsNormalStatus_DoesNotReplaceIt()
    {
        // Warnings prepend to (not replace) the normal phase status, so the controller keeps
        // seeing what the aircraft is doing. Pin the prepend contract explicitly.
        var v = new AircraftStatusView
        {
            CurrentPhase = "FinalApproach",
            LandingClearance = "",
            ActiveApproachId = "ILS28R",
        };
        string text = Text(v);
        Assert.StartsWith("No landing clnc · ", text);
        Assert.Contains("ILS28R final", text);
        Assert.Equal(AircraftStatusSeverity.Critical, Severity(v));
    }

    [Fact]
    public void VfrFollow_Phase_ShowsFollowingCallsign()
    {
        var v = new AircraftStatusView { CurrentPhase = "VFR Follow", FollowingCallsign = "N436MS" };
        Assert.Equal("Following N436MS", Text(v));
        Assert.Equal(AircraftStatusSeverity.Normal, Severity(v));
    }

    [Fact]
    public void Downwind_WithFollowingCallsign_PrefixesFollowState()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "Downwind",
            PatternDirection = "right",
            AssignedRunway = "28R",
            FollowingCallsign = "N436MS",
        };
        Assert.Equal("Following N436MS → right downwind 28R", Text(v));
    }

    [Fact]
    public void FinalApproach_WithFollowingCallsign_PrefixesFollowState()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "FinalApproach",
            LandingClearance = "ClearedToLand",
            ActiveApproachId = "ILS28R",
            FollowingCallsign = "N436MS",
        };
        Assert.Equal("Following N436MS → ILS28R final", Text(v));
    }

    [Fact]
    public void Landing_WithFollowingCallsign_PrefixesFollowState()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "Landing",
            LandingClearance = "ClearedToLand",
            ClearedRunway = "28R",
            FollowingCallsign = "N436MS",
        };
        Assert.Equal("Following N436MS → landing 28R", Text(v));
    }

    [Fact]
    public void VfrFollow_NullFollowingCallsign_FallsBackToGenericLabel() =>
        Assert.Equal("VFR follow", Text(new AircraftStatusView { CurrentPhase = "VFR Follow", FollowingCallsign = null }));

    /// <summary>
    /// A clearance pre-issued while the pattern entry is still queued has no phase to describe it, so
    /// the Info column carries it alongside the en-route status — otherwise the RPO has no reminder that
    /// the aircraft is already cleared for an approach it hasn't started.
    /// </summary>
    [Fact]
    public void QueuedEntry_PreIssuedClearance_AppendsArmedSuffix()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "",
            NavigationRouteCount = 1,
            NavigationRouteDisplay = "VPCOL",
            PendingLandingClearance = "CLAND",
            PendingLandingClearanceRunway = "28R",
        };
        Assert.Equal("→ VPCOL, CLAND 28R armed", Text(v));
        Assert.Equal(AircraftStatusSeverity.Normal, Severity(v));
    }

    /// <summary>A bare pre-issued clearance adopts the entry's runway, so no runway is shown.</summary>
    [Fact]
    public void QueuedEntry_PreIssuedClearanceWithoutRunway_OmitsRunway()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "",
            NavigationRouteCount = 1,
            NavigationRouteDisplay = "VPCOL",
            PendingLandingClearance = "COPT",
        };
        Assert.Equal("→ VPCOL, COPT armed", Text(v));
    }

    /// <summary>A descend via clearance is named in the status instead of the verb, ahead of the fixes still to cross.</summary>
    [Fact]
    public void NoPhase_Descending_StarViaMode_ShowsDviaAndFixes()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "",
            IsOnGround = false,
            VerticalSpeed = -1500,
            ActiveStarId = "RAZRR5",
            StarViaMode = true,
            NavigationRouteCount = 3,
            NavigationRouteDisplay = "NIKKT GOTEE SHIKK",
        };
        Assert.Equal("DVIA RAZRR5 → NIKKT GOTEE SHIKK", Text(v));
        Assert.Equal(AircraftStatusSeverity.Normal, Severity(v));
    }

    /// <summary>A climb via clearance likewise replaces the leading verb with its SID.</summary>
    [Fact]
    public void NoPhase_Climbing_SidViaMode_ShowsCviaAndFixes()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "",
            IsOnGround = false,
            VerticalSpeed = 1500,
            ActiveSidId = "CNDEL6",
            SidViaMode = true,
            NavigationRouteCount = 3,
            NavigationRouteDisplay = "LEJAY CNDEL PORTE",
        };
        Assert.Equal("CVIA CNDEL6 → LEJAY CNDEL PORTE", Text(v));
    }

    /// <summary>The via clearance wins over a still-assigned altitude: the procedure is what the aircraft flies.</summary>
    [Fact]
    public void NoPhase_Descending_StarViaMode_BeatsAssignedAltitude()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "",
            IsOnGround = false,
            VerticalSpeed = -1500,
            AssignedAltitude = 11000,
            ActiveStarId = "RAZRR5",
            StarViaMode = true,
            NavigationRouteCount = 3,
            NavigationRouteDisplay = "NIKKT GOTEE SHIKK",
        };
        Assert.Equal("DVIA RAZRR5 → NIKKT GOTEE SHIKK", Text(v));
    }

    /// <summary>A STAR assigned but descended on a plain DM keeps the altitude arrow.</summary>
    [Fact]
    public void NoPhase_Descending_NoStarViaMode_KeepsAltitude()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "",
            IsOnGround = false,
            VerticalSpeed = -1500,
            AssignedAltitude = 11000,
            ActiveStarId = "RAZRR5",
            StarViaMode = false,
            NavigationRouteCount = 3,
            NavigationRouteDisplay = "NIKKT GOTEE SHIKK",
        };
        Assert.Equal("↓ 11,000 → NIKKT GOTEE SHIKK", Text(v));
    }

    [Fact]
    public void NoPhase_Level_WithRoute_Unchanged()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "",
            IsOnGround = false,
            VerticalSpeed = 0,
            NavigationRouteCount = 2,
            NavigationRouteDisplay = "WNDML FOOTO",
        };
        Assert.Equal("→ WNDML FOOTO", Text(v));
    }

    /// <summary>No STAR to name: the via flag alone does not change the status.</summary>
    [Fact]
    public void NoPhase_Descending_StarViaModeWithoutStar_KeepsTodayText()
    {
        var v = new AircraftStatusView
        {
            CurrentPhase = "",
            IsOnGround = false,
            VerticalSpeed = -1500,
            AssignedAltitude = 11000,
            ActiveStarId = "",
            StarViaMode = true,
        };
        Assert.Equal("↓ 11,000", Text(v));
    }

    // --- Departure intent and circuit end (YAAT-3566), driven through real commands on OAK --------------------------

    [Fact]
    public void ClosedTraffic_Right28R_EveryLegSaysClosedTraffic()
    {
        var dep = Departure.Spawn(new SpawnSpec("N738CP", "C172", """{ "type": "Parking", "parking": "SIG1" }""", "VFR", 2500, ""));
        dep.Send("TAXIAUTO 28R");
        dep.TickUntil(
            ac => ac.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.Reason: HoldShortReason.DestinationRunway },
            "held short of 28R"
        );
        dep.Send("CTO MRT");
        dep.TickUntil(ac => ac.Phases?.CurrentPhase is FinalApproachPhase, "on final");

        dep.AssertTexts("LiningUp", "Lining up 28R, right traffic");
        dep.AssertTexts("Takeoff", "Takeoff 28R, right traffic");
        dep.AssertTexts("Upwind", "Right upwind 28R, closed traffic");
        dep.AssertTexts("Crosswind", "Right crosswind 28R, closed traffic");
        dep.AssertTexts("Downwind", "Right downwind 28R, closed traffic");
        dep.AssertTexts("Base", "Right base 28R, closed traffic");
        dep.AssertTexts("FinalApproach", "No landing clnc · Final 28R, closed traffic");
    }

    [Fact]
    public void RightCrosswindDeparture_28R_NamesTheExitThroughTheExit()
    {
        var dep = Departure.Spawn(new SpawnSpec("N52341", "C172", OnRunway("28R"), "VFR", 2500, ""));
        dep.Send("CTO MRC");
        dep.TickUntil(ac => ac.Phases?.CurrentPhase is null, "out of the pattern");

        dep.AssertTexts("LinedUpAndWaiting", "LUAW 28R", "LUAW 28R, right crosswind dep");
        dep.AssertTexts("Takeoff", "Takeoff 28R, right crosswind dep");
        dep.AssertTexts("Upwind", "Right upwind 28R, right crosswind dep");
        dep.AssertTexts("PatternExit", "Exit right crosswind 28R ↑ 2,500");
    }

    [Fact]
    public void LeftDownwindDeparture_28L_NamesTheExitThroughTheExit()
    {
        var dep = Departure.Spawn(new SpawnSpec("N8215G", "C172", OnRunway("28L"), "VFR", 2500, ""));
        dep.Send("CTO MLD");
        dep.TickUntil(ac => ac.Phases?.CurrentPhase is null, "out of the pattern");

        dep.AssertTexts("Takeoff", "Takeoff 28L, left downwind dep");
        dep.AssertTexts("Upwind", "Left upwind 28L, left downwind dep");
        dep.AssertTexts("Crosswind", "Left crosswind 28L, left downwind dep");
        dep.AssertTexts("PatternExit", "Exit left downwind 28L ↑ 2,500");
    }

    [Fact]
    public void DirectFixDeparture_28R_NamesTheFixFromTheRoll()
    {
        var dep = Departure.Spawn(new SpawnSpec("N4317T", "PA28", OnRunway("28R"), "VFR", 2500, ""));
        dep.Send("CTO DCT VPCOL");
        dep.TickThrough("InitialClimb");

        dep.AssertTexts("Takeoff", "Takeoff 28R, → VPCOL");
        dep.AssertFirstText("InitialClimb", "Departing 28R, → VPCOL, ↑ 2,500");
    }

    [Fact]
    public void FlyHeadingDeparture_30_NamesTheHeadingOnceCleared()
    {
        var dep = Departure.Spawn(new SpawnSpec("SWA1942", "B738", """{ "type": "Parking", "parking": "29" }""", "IFR", 3000, ""));
        dep.Send("TAXIAUTO 30");
        dep.TickUntil(ac => ac.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.Reason: HoldShortReason.DestinationRunway }, "held short of 30");
        dep.Send("LUAW");
        dep.TickUntil(ac => ac.Phases?.CurrentPhase is LinedUpAndWaitingPhase { Status: PhaseStatus.Active }, "lined up");
        dep.Tick(5);
        dep.Send("CTO H270");
        dep.TickThrough("InitialClimb");

        dep.AssertTexts("LiningUp", "Lining up 30");
        dep.AssertTexts("LinedUpAndWaiting", "LUAW 30", "LUAW 30, hdg 270");
        dep.AssertTexts("Takeoff", "Takeoff 30, hdg 270");
        dep.AssertFirstText("InitialClimb", "Departing 30, hdg 270, ↑ 3,000");
    }

    [Fact]
    public void SidDeparture_30_NamesTheSidFromTheRoll()
    {
        var dep = Departure.Spawn(new SpawnSpec("UAL1517", "B738", OnRunway("30"), "IFR", 35000, "CNDEL6 PORTE"));
        dep.Send("CTO, CM 050");
        dep.TickThrough("DepartureProcedure");

        // CNDEL6 off 30 opens with a heading-to-altitude leg, so the takeoff hands straight to the departure procedure.
        dep.AssertTexts("Takeoff", "Takeoff 30, CNDEL6");
        dep.AssertFirstText("DepartureProcedure", "CNDEL6 departure, ↑ 5,000");
    }

    [Fact]
    public void OnCourseDeparture_30_SaysOnCourseFromTheRoll()
    {
        var dep = Departure.Spawn(new SpawnSpec("EJA402", "C68A", OnRunway("30"), "IFR", 35000, "CNDEL6 PORTE"));
        dep.Send("CTO OC 050");
        dep.TickThrough("InitialClimb");

        dep.AssertTexts("Takeoff", "Takeoff 30, on course");
        dep.AssertFirstText("InitialClimb", "Departing 30, on course, ↑ 5,000");
    }

    [Fact]
    public void TouchAndGo_ReentersRightTraffic_AndTheNextCircuitSaysClosedTraffic()
    {
        var dep = Departure.Spawn(new SpawnSpec("N61PW", "C172", OnRunway("28R"), "VFR", 2500, ""));
        dep.Send("CTO MRT");
        dep.TickUntil(ac => ac.Phases?.CurrentPhase is DownwindPhase, "on the downwind");
        dep.Send("TG");
        dep.TickUntil(ac => ac.Phases?.CurrentPhase is TouchAndGoPhase, "touching and going");
        dep.ClearSeen();
        dep.TickUntil(ac => ac.Phases?.CurrentPhase is BasePhase, "on the next base");

        dep.AssertTexts("TouchAndGo", "Touch-and-go 28R, right traffic");
        dep.AssertTexts("Upwind", "Right upwind 28R, closed traffic");
        dep.AssertTexts("Crosswind", "Right crosswind 28R, closed traffic");
        dep.AssertTexts("Downwind", "Right downwind 28R, closed traffic");
    }

    [Fact]
    public void TouchAndGo_ErbUnderLeftClosedTraffic_NamesTheLeftCircuit()
    {
        var dep = Departure.Spawn(new SpawnSpec("N384LT", "C172", OnRunway("28R"), "VFR", 2500, ""));
        dep.Send("CTO MLT");
        dep.TickUntil(ac => ac.Phases?.CurrentPhase is DownwindPhase, "on the downwind");
        dep.Send("ERB 28R");
        dep.Send("TG");
        dep.TickUntil(ac => ac.Phases?.CurrentPhase is TouchAndGoPhase, "touching and going");

        dep.AssertTexts("TouchAndGo", "Touch-and-go 28R, left traffic");
    }

    [Fact]
    public void FinalApproach_ClearedTouchAndGo_ReadsFinal()
    {
        var dep = Departure.Spawn(new SpawnSpec("N61PW", "C172", OnRunway("28R"), "VFR", 2500, ""));
        dep.Send("CTO MRT");
        dep.TickUntil(ac => ac.Phases?.CurrentPhase is DownwindPhase, "on the downwind");
        dep.Send("TG");
        dep.TickUntil(ac => ac.Phases?.CurrentPhase is TouchAndGoPhase, "touching and going");

        dep.AssertTexts("FinalApproach", "Final 28R, closed traffic");
    }

    // --- Raw phase identifiers (YAAT-3567) ---------------------------------------------------------------------------

    [Theory]
    [InlineData("ProcedureTurn", "Procedure turn")]
    [InlineData("TeardropReentry", "Teardrop to right downwind 28R")]
    [InlineData("LevelBelowBravo", "Level below Class B")]
    [InlineData("LevelBelowCharlie", "Level below Class C")]
    [InlineData("HoldOutsideBravo", "Holding outside Class B")]
    [InlineData("HoldOutsideCharlie", "Holding outside Class C")]
    [InlineData("TurnR360", "Right 360")]
    [InlineData("TurnL270", "Left 270")]
    [InlineData("Clearing Runway", "Clearing runway 28R")]
    public void RawPhaseName_ReadsAsWords(string phase, string expected) =>
        Assert.Equal(
            expected,
            Text(
                new AircraftStatusView
                {
                    CurrentPhase = phase,
                    PatternDirection = "Right",
                    AssignedRunway = "28R",
                }
            )
        );

    [Fact]
    public void PatternExit_ReadsTheExitLegAndClimb() =>
        Assert.Equal(
            "Exit right crosswind 28R ↑ 2,500",
            Text(
                new AircraftStatusView
                {
                    CurrentPhase = "PatternExit",
                    PatternDirection = "Right",
                    AssignedRunway = "28R",
                    TargetAltitude = 2500,
                    CircuitEnd = CircuitEnd.CrosswindExit,
                }
            )
        );

    [Fact]
    public void DepartureProcedure_ReadsTheSidAndClimb() =>
        Assert.Equal(
            "CNDEL6 departure, ↑ 5,000",
            Text(
                new AircraftStatusView
                {
                    CurrentPhase = "DepartureProcedure",
                    ActiveSidId = "CNDEL6",
                    TargetAltitude = 5000,
                }
            )
        );

    private static string OnRunway(string runway) => $$"""{ "type": "OnRunway", "runway": "{{runway}}" }""";

    private static readonly Lazy<AirportGroundLayout> OakLayout = new(() =>
        GeoJsonParser.Parse(
            "OAK",
            File.ReadAllText(Path.Combine("TestData", "oak.geojson")),
            "OAK",
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: []),
            FilletMode.Standard
        )
    );

    /// <summary>The scenario fields one smart-status departure is spawned from.</summary>
    private sealed record SpawnSpec(string Callsign, string Type, string Start, string Rules, int Cruise, string Route);

    /// <summary>
    /// One OAK departure spawned from a scenario and driven by commands, with each distinct (phase, Info text) pair it
    /// shows recorded in order after every command and every tick.
    /// </summary>
    private sealed class Departure
    {
        private const int TickBudgetSeconds = 1200;

        private readonly List<(string Phase, string Text)> _seen = [];

        private Departure(SimulationEngine engine, AircraftState aircraft)
        {
            Engine = engine;
            Aircraft = aircraft;
            Record();
        }

        private SimulationEngine Engine { get; }

        private AircraftState Aircraft { get; }

        public static Departure Spawn(SpawnSpec spec)
        {
            TestVnasData.EnsureInitialized();
            var engine = new SimulationEngine(new SingleLayoutGroundData(OakLayout.Value), PushPlanStore.CreateShipped());
            string scenario = $$"""
                {
                  "id": "smart-status-departures",
                  "name": "Smart status departures",
                  "artccId": "ZOA",
                  "primaryAirportId": "OAK",
                  "aircraft": [
                    {
                      "id": "a1",
                      "aircraftId": "{{spec.Callsign}}",
                      "aircraftType": "{{spec.Type}}",
                      "transponderMode": "C",
                      "airportId": "OAK",
                      "startingConditions": {{spec.Start}},
                      "flightplan": {
                        "rules": "{{spec.Rules}}", "departure": "KOAK", "destination": "KSAC", "cruiseAltitude": {{spec.Cruise}},
                        "cruiseSpeed": 120, "route": "{{spec.Route}}", "remarks": "", "aircraftType": "{{spec.Type}}"
                      },
                      "presetCommands": [],
                      "spawnDelay": 0,
                      "difficulty": "Easy"
                    }
                  ]
                }
                """;
            List<string> warnings = engine.LoadScenario(scenario, 42, MagneticDeclination.EvaluationDateUtc);
            Assert.DoesNotContain(warnings, w => w.Contains("error", StringComparison.OrdinalIgnoreCase));
            engine.Scenario!.AutoCrossRunwayMode = AutoCrossRunwayMode.All;
            AircraftState aircraft = engine.FindAircraft(spec.Callsign) ?? throw new InvalidOperationException($"{spec.Callsign} did not spawn");
            return new Departure(engine, aircraft);
        }

        public void Send(string command)
        {
            CommandResult result = Engine.SendCommand(Aircraft.Callsign, command);
            Assert.True(result.Success, $"{command}: {result.Message}");
            Record();
        }

        public void Tick(int seconds)
        {
            for (int second = 0; second < seconds; second++)
            {
                Engine.TickOneSecond();
                Record();
            }
        }

        public void TickUntil(Func<AircraftState, bool> done, string what)
        {
            for (int second = 0; second < TickBudgetSeconds; second++)
            {
                Engine.TickOneSecond();
                Record();
                if (done(Aircraft))
                {
                    return;
                }
            }

            Assert.Fail($"never {what}: {Aircraft.Phases?.CurrentPhase?.Name}\n{Dump()}");
        }

        /// <summary>Ticks until the aircraft has entered the named phase and left it again.</summary>
        public void TickThrough(string phase)
        {
            TickUntil(ac => ac.Phases?.CurrentPhase?.Name == phase, $"in {phase}");
            TickUntil(ac => ac.Phases?.CurrentPhase?.Name != phase, $"out of {phase}");
        }

        public void ClearSeen() => _seen.Clear();

        /// <summary>The first text a phase shows; for a phase whose later text (a level-off dropping the climb) is not under test.</summary>
        public void AssertFirstText(string phase, string expected)
        {
            string? first = _seen.Where(s => s.Phase == phase).Select(s => s.Text).FirstOrDefault();
            if (first != expected)
            {
                Assert.Fail($"{phase}: expected first [{expected}], saw [{first}]\n{Dump()}");
            }
        }

        public void AssertTexts(string phase, params string[] expected)
        {
            string[] actual = [.. _seen.Where(s => s.Phase == phase).Select(s => s.Text).Distinct()];
            if (!actual.SequenceEqual(expected))
            {
                Assert.Fail($"{phase}: expected [{string.Join(" | ", expected)}], saw [{string.Join(" | ", actual)}]\n{Dump()}");
            }
        }

        private void Record()
        {
            string phase = Aircraft.Phases?.CurrentPhase?.Name ?? "";
            string text = Describe(Aircraft, AircraftStatusContext.None).Text;
            if ((_seen.Count == 0) || (_seen[^1] != (phase, text)))
            {
                _seen.Add((phase, text));
            }
        }

        private string Dump() => string.Join("\n", _seen.Select(s => $"  {s.Phase}: {s.Text}"));
    }
}
