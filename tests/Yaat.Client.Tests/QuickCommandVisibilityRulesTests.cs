using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Sim;
using Yaat.Sim.Commands;
using Yaat.Sim.Phases;
using Yaat.Sim.Situation;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests;

/// <summary>
/// Pins the owner-reviewed show/hide rules of the default quick lists: each rule shows its entry in the case it allows and
/// hides it in the case it forbids. Widened entries are the phases <c>QuickCommandSimAcceptanceTests</c> proves the sim
/// accepts; narrowed entries are the cases the sim refuses.
/// </summary>
public class QuickCommandVisibilityRulesTests
{
    private static AircraftModel Aircraft(AircraftSituation situation, string phase, bool onGround, string rules) =>
        new()
        {
            Callsign = "TST123",
            Situation = situation,
            CurrentPhase = phase,
            IsOnGround = onGround,
            FlightRules = rules,
        };

    private static MenuContext Context(VfrCommandsForIfr mode) =>
        new(
            new MenuClick("TST123", null, null, []),
            new MenuSession(
                "XX",
                false,
                mode,
                QuickCommandDefaults.For,
                SoloAdvisoryPrefill.TrueValues,
                false,
                CommandScheme.Default(),
                ShowQuickCommandIcons: true,
                ActiveTcp: null,
                ActivePositionCallsign: null,
                ActiveTrackFacilityId: null,
                PrimaryAirportId: null,
                Student: null
            )
        );

    private static bool Shows(AircraftModel aircraft, string id, VfrCommandsForIfr mode)
    {
        QuickCommandResolution resolution = QuickCommandResolver.Resolve(aircraft, Context(mode), _ => true);
        return resolution.Strip.Any(item => item.Entry.Id == id) || resolution.Text.Any(entry => entry.Id == id);
    }

    private static bool Lists(AircraftSituation situation, string id) =>
        QuickCommandDefaults.For(situation).Any(entry => entry is CatalogQuickCommandEntry catalog && catalog.CatalogId == id);

    // --- Dropped entries ---

    [Fact]
    public void PushingBack_NoLongerListsFollow() => Assert.False(Lists(AircraftSituation.PushingBack, MenuIds.GroundFollow));

    [Theory]
    [InlineData(MenuIds.TowerExitLeft)]
    [InlineData(MenuIds.TowerExitRight)]
    public void LinedUp_NoLongerListsTheExits(string id) => Assert.False(Lists(AircraftSituation.LinedUp, id));

    [Fact]
    public void RolloutExit_NoLongerListsHoldShort() => Assert.False(Lists(AircraftSituation.RolloutExit, MenuIds.GroundHoldShort));

    // --- Widened entries ---

    [Theory]
    [InlineData("Pushback", true)]
    [InlineData("Holding After Pushback", true)]
    [InlineData("Taxiing", false)]
    public void PushRoute_ShowsDuringThePush(string phase, bool shown) =>
        Assert.Equal(
            shown,
            Shows(Aircraft(AircraftSituation.PushingBack, phase, onGround: true, "VFR"), MenuIds.GroundPushRoute, VfrCommandsForIfr.None)
        );

    [Theory]
    [InlineData(AircraftSituation.LinedUp, "LiningUp", true)]
    [InlineData(AircraftSituation.LinedUp, "LinedUpAndWaiting", true)]
    [InlineData(AircraftSituation.LinedUp, "Takeoff", false)]
    [InlineData(AircraftSituation.RolloutExit, "Landing", true)]
    [InlineData(AircraftSituation.RolloutExit, "Runway Exit", true)]
    [InlineData(AircraftSituation.RolloutExit, "Clearing Runway", false)]
    public void DrawTaxiRoute_ShowsOnTheRunwayWhereTheSimTakesATaxi(AircraftSituation situation, string phase, bool shown) =>
        Assert.Equal(shown, Shows(Aircraft(situation, phase, onGround: true, "VFR"), MenuIds.GroundDrawTaxiRoute, VfrCommandsForIfr.None));

    [Theory]
    [InlineData("GoAround", "VFR", true)]
    [InlineData("LowApproach", "VFR", true)]
    [InlineData("GoAround", "IFR", false)]
    public void PatternEntry_ShowsAtTheStartOfTheClimbOut(string phase, string rules, bool shown) =>
        Assert.Equal(
            shown,
            Shows(Aircraft(AircraftSituation.GoAround, phase, onGround: false, rules), MenuIds.PatternEnterLeftDownwind, VfrCommandsForIfr.None)
        );

    [Theory]
    [InlineData("LevelBelowBravo", MenuIds.PatternEnterFinal)]
    [InlineData("HoldOutsideCharlie", MenuIds.PatternEnterRightBase)]
    [InlineData("AR anchor AR601", MenuIds.PatternEnterLeftDownwind)]
    public void PatternEntry_ShowsInTheBoundaryAndAnchorHolds(string phase, string id) =>
        Assert.True(Shows(Aircraft(AircraftSituation.Holding, phase, onGround: false, "VFR"), id, VfrCommandsForIfr.None));

    [Fact]
    public void PatternEntry_HiddenInAnUnprovenHold() =>
        Assert.False(
            Shows(Aircraft(AircraftSituation.Holding, "VfrHold", onGround: false, "VFR"), MenuIds.PatternEnterLeftDownwind, VfrCommandsForIfr.None)
        );

    [Fact]
    public void Follow_ShowsWhileFollowing() =>
        Assert.True(
            Shows(Aircraft(AircraftSituation.Taxiing, "Following LEAD1", onGround: true, "VFR"), MenuIds.GroundFollow, VfrCommandsForIfr.None)
        );

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GiveWay_WhileFollowing_ShowsOnlyWithATaxiRoute(bool hasRoute)
    {
        AircraftModel aircraft = Aircraft(AircraftSituation.Taxiing, "Following LEAD1", onGround: true, "VFR");
        aircraft.HasActiveTaxiRoute = hasRoute;
        Assert.Equal(hasRoute, Shows(aircraft, MenuIds.GroundGiveWay, VfrCommandsForIfr.None));
    }

    /// <summary>
    /// Exit left / right are on the Final list and show there, and in All Commands, only while the server lists the exits ahead
    /// (5 NM down to 1 NM), on either side whatever the list holds: on a side with no exit forecast the flyout offers the
    /// "Exit at" box over the runway's exits there and no pilot's choice, and drops out only when the runway has none on that
    /// side (judged when the flyout is built). Inside 1 NM the list is gone and they hide in the quick list until the roll
    /// decelerates.
    /// </summary>
    [Theory]
    [InlineData("both sides", true, true)]
    [InlineData("left only", true, true)]
    [InlineData("right only", true, true)]
    [InlineData("empty", true, true)]
    [InlineData("none", false, false)]
    public void ExitEntries_OnFinal_ShowOnBothSidesWhileAListIsStored(string list, bool left, bool right)
    {
        Assert.True(Lists(AircraftSituation.Final, MenuIds.TowerExitLeft));
        Assert.True(Lists(AircraftSituation.Final, MenuIds.TowerExitRight));
        AircraftModel aircraft = Aircraft(AircraftSituation.Final, "FinalApproach", onGround: false, "IFR");
        var leftRow = new ExitAheadDto("W1", ExitSide.Left, 4300, false, 90);
        var rightRow = new ExitAheadDto("W2", ExitSide.Right, 5200, false, 90);
        aircraft.ExitsAhead = list switch
        {
            "both sides" => [leftRow, rightRow],
            "left only" => [leftRow],
            "right only" => [rightRow],
            "empty" => [],
            _ => null,
        };

        Assert.Equal(left, Shows(aircraft, MenuIds.TowerExitLeft, VfrCommandsForIfr.None));
        Assert.Equal(right, Shows(aircraft, MenuIds.TowerExitRight, VfrCommandsForIfr.None));
        Assert.Equal(list != "none", AircraftCommandApplicability.CanExitRunway(aircraft));
    }

    /// <summary>On the rollout the entries show only once the roll decelerates, whether or not a list is stored.</summary>
    [Theory]
    [InlineData(SituationFlags.RolloutDecelerating, true, true)]
    [InlineData(SituationFlags.RolloutDecelerating, false, true)]
    [InlineData(SituationFlags.None, true, false)]
    [InlineData(SituationFlags.None, false, false)]
    public void ExitEntries_Rollout_ShowOnlyOnceDecelerating(SituationFlags flags, bool listed, bool shown)
    {
        AircraftModel aircraft = Aircraft(AircraftSituation.RolloutExit, "Landing", onGround: true, "IFR");
        aircraft.SituationFlags = flags;
        aircraft.ExitsAhead = listed
            ? [new ExitAheadDto("W1", ExitSide.Left, 900, false, 90), new ExitAheadDto("W2", ExitSide.Right, 1800, true, 90)]
            : null;

        Assert.Equal(shown, Shows(aircraft, MenuIds.TowerExitLeft, VfrCommandsForIfr.None));
        Assert.Equal(shown, Shows(aircraft, MenuIds.TowerExitRight, VfrCommandsForIfr.None));
    }

    /// <summary>Cross shows while taxiing, holding on the ground or rolling out only with a runway to cross next.</summary>
    [Theory]
    [InlineData(AircraftSituation.Taxiing, "Taxiing", "28R", true)]
    [InlineData(AircraftSituation.Taxiing, "Taxiing", null, false)]
    [InlineData(AircraftSituation.HoldingOnGround, "Holding In Position", "28R", true)]
    [InlineData(AircraftSituation.HoldingOnGround, "Holding In Position", null, false)]
    [InlineData(AircraftSituation.RolloutExit, "Runway Exit", "10L", true)]
    [InlineData(AircraftSituation.RolloutExit, "Runway Exit", null, false)]
    [InlineData(AircraftSituation.HoldingOnGround, "Holding After Exit", "28R", true)]
    [InlineData(AircraftSituation.HoldingOnGround, "Holding After Pushback", "28R", true)]
    [InlineData(AircraftSituation.RolloutExit, "Clearing Runway", "10L", true)]
    [InlineData(AircraftSituation.RolloutExit, "Rejected Takeoff", "10L", true)]
    public void CrossRunway_OffAHoldShort_ShowsOnlyWithARunwayToCrossNext(AircraftSituation situation, string phase, string? nextCrossing, bool shown)
    {
        AircraftModel aircraft = Aircraft(situation, phase, onGround: true, "VFR");
        aircraft.AssignedRunway = "28L";
        aircraft.NextCrossingRunway = nextCrossing;
        Assert.Equal(shown, Shows(aircraft, MenuIds.GroundCrossRunway, VfrCommandsForIfr.None));
    }

    /// <summary>Cancel takeoff clearance shows while taxiing only with a takeoff clearance stored for the runway.</summary>
    [Theory]
    [InlineData(SituationFlags.HasTakeoffClearance, true)]
    [InlineData(SituationFlags.None, false)]
    public void CancelTakeoff_WhileTaxiing_ShowsOnlyWithAStoredTakeoffClearance(SituationFlags flags, bool shown)
    {
        AircraftModel aircraft = Aircraft(AircraftSituation.Taxiing, "Taxiing", onGround: true, "VFR");
        aircraft.SituationFlags = flags;
        Assert.Equal(shown, Shows(aircraft, MenuIds.TowerCancelTakeoff, VfrCommandsForIfr.None));
    }

    // --- Narrowed entries ---

    [Theory]
    [InlineData("Takeoff", SituationFlags.HasTakeoffClearance, true)]
    [InlineData("Takeoff", SituationFlags.HasTakeoffClearance | SituationFlags.PastV1, false)]
    [InlineData("LinedUpAndWaiting", SituationFlags.None, false)]
    public void CancelTakeoff_ShowsOnlyClearedForTakeoffAndBelowV1(string phase, SituationFlags flags, bool shown)
    {
        AircraftModel aircraft = Aircraft(AircraftSituation.LinedUp, phase, onGround: true, "VFR");
        aircraft.SituationFlags = flags;
        Assert.Equal(shown, Shows(aircraft, MenuIds.TowerCancelTakeoff, VfrCommandsForIfr.None));
    }

    [Theory]
    [InlineData(SituationFlags.None, true)]
    [InlineData(SituationFlags.ApproachClearedForDescent, false)]
    public void ClearedApproach_HiddenOnceClearedForTheApproach(SituationFlags flags, bool shown)
    {
        AircraftModel aircraft = Aircraft(AircraftSituation.Approach, "InterceptCourse", onGround: false, rules: "IFR");
        aircraft.SituationFlags = flags;
        Assert.Equal(shown, Shows(aircraft, MenuIds.ApproachCleared, VfrCommandsForIfr.None));
    }

    /// <summary>
    /// The one-click Cleared {expected approach} shows to an IFR aircraft expecting an instrument approach once it was given
    /// an EAPP or is established on that approach's final, and hides once cleared for the approach, while a deferred
    /// clearance is pending, for a visual expectation, for a VFR aircraft and with no expected approach.
    /// </summary>
    [Theory]
    [InlineData("I28R", "IFR", SituationFlags.ExpectedApproachAdvised, true)]
    [InlineData("I28R", "IFR", SituationFlags.EstablishedOnExpectedFinal, true)]
    [InlineData("I28R", "IFR", SituationFlags.None, false)]
    [InlineData("I28R", "IFR", SituationFlags.ExpectedApproachAdvised | SituationFlags.ApproachClearedForDescent, false)]
    [InlineData("I28R", "IFR", SituationFlags.EstablishedOnExpectedFinal | SituationFlags.ApproachClearancePending, false)]
    [InlineData("VIS28R", "IFR", SituationFlags.ExpectedApproachAdvised, false)]
    [InlineData("I28R", "VFR", SituationFlags.ExpectedApproachAdvised, false)]
    [InlineData("", "IFR", SituationFlags.ExpectedApproachAdvised, false)]
    public void ClearedExpectedApproach_ShowsOnlyWhenAdvisedOrEstablishedAndUncleared(string expected, string rules, SituationFlags flags, bool shown)
    {
        AircraftModel aircraft = Aircraft(AircraftSituation.Approach, "InterceptCourse", onGround: false, rules);
        aircraft.ExpectedApproach = expected;
        aircraft.SituationFlags = flags;
        Assert.Equal(shown, Shows(aircraft, MenuIds.ApproachClearedExpected, VfrCommandsForIfr.None));
    }

    /// <summary>Advised or established but on the ground (the EAPP stamp survives the landing): hidden, as the sim's airborne gate.</summary>
    [Theory]
    [InlineData(SituationFlags.ExpectedApproachAdvised)]
    [InlineData(SituationFlags.EstablishedOnExpectedFinal)]
    public void ClearedExpectedApproach_OnTheGround_IsHidden(SituationFlags flags)
    {
        AircraftModel aircraft = Aircraft(AircraftSituation.Approach, "InterceptCourse", onGround: true, rules: "IFR");
        aircraft.ExpectedApproach = "I28R";
        aircraft.SituationFlags = flags;
        Assert.False(Shows(aircraft, MenuIds.ApproachClearedExpected, VfrCommandsForIfr.None));
    }

    /// <summary>After a go-around, Cleared {expected approach} waits for an assigned altitude, as Cleared approach does (§4-8-1).</summary>
    [Theory]
    [InlineData(3000.0, true)]
    [InlineData(null, false)]
    public void ClearedExpectedApproach_AfterAGoAround_ShowsOnlyWithAnAssignedAltitude(double? altitude, bool shown)
    {
        AircraftModel aircraft = Aircraft(AircraftSituation.GoAround, "GoAround", onGround: false, rules: "IFR");
        aircraft.ExpectedApproach = "I28R";
        aircraft.SituationFlags = SituationFlags.ExpectedApproachAdvised;
        aircraft.AssignedAltitude = altitude;
        Assert.Equal(shown, Shows(aircraft, MenuIds.ApproachClearedExpected, VfrCommandsForIfr.None));
    }

    /// <summary>
    /// Cleared for takeoff and Line up and wait are on the Taxiing and Holding short lists, and each shows there by its flag alone,
    /// whatever else the flags say of the bar.
    /// </summary>
    [Theory]
    [InlineData(AircraftSituation.Taxiing, "Taxiing", SituationFlags.TakesTakeoffClearance | SituationFlags.TakesLineUp, true, true)]
    [InlineData(AircraftSituation.Taxiing, "Crossing Runway", SituationFlags.TakesTakeoffClearance | SituationFlags.TakesLineUp, true, true)]
    [InlineData(AircraftSituation.Taxiing, "Taxiing", SituationFlags.TakesTakeoffClearance, true, false)]
    [InlineData(AircraftSituation.Taxiing, "Taxiing", SituationFlags.None, false, false)]
    [InlineData(AircraftSituation.HoldingShort, "Holding Short B", SituationFlags.TakesLineUp, false, true)]
    [InlineData(AircraftSituation.HoldingShort, "Holding Short 28L", SituationFlags.HoldShortIsDepartureRunway, false, false)]
    public void DepartureClearances_ShowByTheirFlags(AircraftSituation situation, string phase, SituationFlags flags, bool cto, bool luaw)
    {
        AircraftModel aircraft = Aircraft(situation, phase, onGround: true, "VFR");
        aircraft.AssignedRunway = "28L";
        aircraft.SituationFlags = flags;
        Assert.True(Lists(situation, MenuIds.TowerLineUpAndWait));
        Assert.Equal(cto, Shows(aircraft, MenuIds.TowerClearedForTakeoff, VfrCommandsForIfr.None));
        Assert.Equal(luaw, Shows(aircraft, MenuIds.TowerLineUpAndWait, VfrCommandsForIfr.None));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GiveWay_WhileTaxiing_ShowsOnlyWithATaxiRoute(bool hasRoute)
    {
        AircraftModel aircraft = Aircraft(AircraftSituation.Taxiing, "Taxiing", onGround: true, "VFR");
        aircraft.HasActiveTaxiRoute = hasRoute;
        Assert.Equal(hasRoute, Shows(aircraft, MenuIds.GroundGiveWay, VfrCommandsForIfr.None));
    }

    [Theory]
    [InlineData("NIMI5", true)]
    [InlineData("", false)]
    public void ClimbViaSid_ShowsOnlyWithASid(string sid, bool shown)
    {
        AircraftModel aircraft = Aircraft(AircraftSituation.Departing, "InitialClimb", onGround: false, rules: "IFR");
        aircraft.ActiveSidId = sid;
        Assert.Equal(shown, Shows(aircraft, MenuIds.ProceduresClimbViaSid, VfrCommandsForIfr.None));
    }

    [Theory]
    [InlineData("SERFR4", true)]
    [InlineData("", false)]
    public void DescendViaStar_ShowsOnlyWithAStar(string star, bool shown)
    {
        AircraftModel aircraft = Aircraft(AircraftSituation.IfrArrival, "", onGround: false, rules: "IFR");
        aircraft.ActiveStarId = star;
        Assert.Equal(shown, Shows(aircraft, MenuIds.ProceduresDescendViaStar, VfrCommandsForIfr.None));
    }

    // --- Other rulings ---

    [Theory]
    [InlineData("", true)]
    [InlineData("ClearedToLand", false)]
    public void ClearedToLand_OnFinal_HiddenOnceCleared(string clearance, bool shown)
    {
        AircraftModel aircraft = Aircraft(AircraftSituation.Final, "FinalApproach", onGround: false, rules: "IFR");
        aircraft.LandingClearance = clearance;
        Assert.Equal(shown, Shows(aircraft, MenuIds.TowerClearedToLand, VfrCommandsForIfr.None));
    }

    [Theory]
    [InlineData(3000.0, true)]
    [InlineData(null, false)]
    public void ClearedApproach_AfterAGoAround_ShowsOnlyWithAnAssignedAltitude(double? altitude, bool shown)
    {
        AircraftModel aircraft = Aircraft(AircraftSituation.GoAround, "GoAround", onGround: false, rules: "IFR");
        aircraft.AssignedAltitude = altitude;
        Assert.Equal(shown, Shows(aircraft, MenuIds.ApproachCleared, VfrCommandsForIfr.None));
    }

    [Theory]
    [InlineData(AircraftSituation.Holding, "HoldingPattern")]
    [InlineData(AircraftSituation.GoAround, "GoAround")]
    public void ClearedApproach_IsIfrOnly_InTheHoldingAndGoAroundLists(AircraftSituation situation, string phase)
    {
        AircraftModel ifr = Aircraft(situation, phase, onGround: false, rules: "IFR");
        ifr.AssignedAltitude = 3000;
        AircraftModel vfr = Aircraft(situation, phase, onGround: false, rules: "VFR");
        vfr.AssignedAltitude = 3000;

        Assert.True(Shows(ifr, MenuIds.ApproachCleared, VfrCommandsForIfr.None));
        Assert.False(Shows(vfr, MenuIds.ApproachCleared, VfrCommandsForIfr.None));
    }

    /// <summary>
    /// Report field in sight shows in the three situations that offer Cleared approach — Approach, and the IFR side of
    /// Holding and GoAround — and hides once the pilot reports the field, returning when an approach reset clears the flag.
    /// </summary>
    [Theory]
    [InlineData(AircraftSituation.Approach, "InterceptCourse", "IFR", SituationFlags.None, true)]
    [InlineData(AircraftSituation.Approach, "InterceptCourse", "IFR", SituationFlags.HasReportedFieldInSight, false)]
    [InlineData(AircraftSituation.Holding, "HoldingPattern", "IFR", SituationFlags.None, true)]
    [InlineData(AircraftSituation.Holding, "HoldingPattern", "IFR", SituationFlags.HasReportedFieldInSight, false)]
    [InlineData(AircraftSituation.Holding, "HoldingPattern", "VFR", SituationFlags.None, false)]
    [InlineData(AircraftSituation.GoAround, "GoAround", "IFR", SituationFlags.None, true)]
    [InlineData(AircraftSituation.GoAround, "GoAround", "IFR", SituationFlags.HasReportedFieldInSight, false)]
    [InlineData(AircraftSituation.GoAround, "GoAround", "VFR", SituationFlags.None, false)]
    public void ReportFieldInSight_ShowsInTheIfrApproachHoldingAndGoAroundLists_UntilReported(
        AircraftSituation situation,
        string phase,
        string rules,
        SituationFlags flags,
        bool shown
    )
    {
        AircraftModel aircraft = Aircraft(situation, phase, onGround: false, rules);
        aircraft.SituationFlags = flags;
        Assert.Equal(shown, Shows(aircraft, MenuIds.ApproachReportFieldInSight, VfrCommandsForIfr.None));
    }

    /// <summary>
    /// Cleared visual shows in the IFR side of Holding and GoAround, after the field or the traffic report, the same
    /// reports the sim checks before it accepts the clearance.
    /// </summary>
    [Theory]
    [InlineData(AircraftSituation.Holding, "HoldingPattern", "IFR", SituationFlags.None, false)]
    [InlineData(AircraftSituation.Holding, "HoldingPattern", "IFR", SituationFlags.HasReportedFieldInSight, true)]
    [InlineData(AircraftSituation.Holding, "HoldingPattern", "IFR", SituationFlags.HasReportedTrafficInSight, true)]
    [InlineData(AircraftSituation.Holding, "HoldingPattern", "VFR", SituationFlags.HasReportedFieldInSight, false)]
    [InlineData(AircraftSituation.GoAround, "GoAround", "IFR", SituationFlags.None, false)]
    [InlineData(AircraftSituation.GoAround, "GoAround", "IFR", SituationFlags.HasReportedFieldInSight, true)]
    [InlineData(AircraftSituation.GoAround, "GoAround", "IFR", SituationFlags.HasReportedTrafficInSight, true)]
    [InlineData(AircraftSituation.GoAround, "GoAround", "VFR", SituationFlags.HasReportedFieldInSight, false)]
    public void ClearedVisual_ShowsInTheIfrHoldingAndGoAroundLists_OnceTheFieldOrTrafficIsReported(
        AircraftSituation situation,
        string phase,
        string rules,
        SituationFlags flags,
        bool shown
    )
    {
        AircraftModel aircraft = Aircraft(situation, phase, onGround: false, rules);
        aircraft.SituationFlags = flags;
        Assert.Equal(shown, Shows(aircraft, MenuIds.ApproachClearedVisual, VfrCommandsForIfr.None));
    }

    [Theory]
    [InlineData(VfrCommandsForIfr.All, true)]
    [InlineData(VfrCommandsForIfr.EnterFinalOnly, false)]
    [InlineData(VfrCommandsForIfr.None, false)]
    public void VfrOnlyEntry_ForIfr_FollowsTheVfrCommandsForIfrSetting(VfrCommandsForIfr mode, bool shown) =>
        Assert.Equal(
            shown,
            Shows(Aircraft(AircraftSituation.Holding, "HoldingPattern", onGround: false, rules: "IFR"), MenuIds.PatternEnterLeftDownwind, mode)
        );

    [Theory]
    [InlineData(VfrCommandsForIfr.All, true)]
    [InlineData(VfrCommandsForIfr.EnterFinalOnly, true)]
    [InlineData(VfrCommandsForIfr.None, false)]
    public void VfrOnlyEnterFinal_ForIfr_ShowsUnderEnterFinalOnly(VfrCommandsForIfr mode, bool shown) =>
        Assert.Equal(
            shown,
            Shows(Aircraft(AircraftSituation.Holding, "HoldingPattern", onGround: false, rules: "IFR"), MenuIds.PatternEnterFinal, mode)
        );

    // --- Transponder: Squawk normal in standby, Squawk assigned code for a wrong code ---

    /// <summary>Squawk normal shows in every ground situation while the transponder is in standby, and never airborne.</summary>
    [Theory]
    [InlineData(AircraftSituation.AtParking, "At Parking", true, "Standby", true)]
    [InlineData(AircraftSituation.AtParking, "At Parking", true, "C", false)]
    [InlineData(AircraftSituation.PushingBack, "Pushback", true, "Standby", true)]
    [InlineData(AircraftSituation.Taxiing, "Taxiing", true, "Standby", true)]
    [InlineData(AircraftSituation.HoldingShort, "Holding Short 28R", true, "Standby", true)]
    [InlineData(AircraftSituation.Taxiing, "AirTaxi", false, "Standby", false)]
    public void SquawkNormal_ShowsOnTheGroundOnlyInStandby(AircraftSituation situation, string phase, bool onGround, string mode, bool shown)
    {
        AircraftModel aircraft = Aircraft(situation, phase, onGround, "VFR");
        aircraft.TransponderMode = mode;
        Assert.Equal(shown, Shows(aircraft, MenuIds.SquawkNormal, VfrCommandsForIfr.None));
    }

    /// <summary>
    /// Squawk assigned code shows wherever the datablock flags a code mismatch: a wrong code squawked in mode C, but not an
    /// emergency code nor a transponder in standby.
    /// </summary>
    [Theory]
    [InlineData(AircraftSituation.AtParking, "At Parking", true, "C", 1234u, true)]
    [InlineData(AircraftSituation.AtParking, "At Parking", true, "C", 7700u, false)]
    [InlineData(AircraftSituation.AtParking, "At Parking", true, "Standby", 1234u, false)]
    [InlineData(AircraftSituation.AtParking, "At Parking", true, "C", 4521u, false)]
    [InlineData(AircraftSituation.IfrEnroute, "", false, "C", 1234u, true)]
    public void SquawkAssigned_ShowsOnlyForAWrongCode(AircraftSituation situation, string phase, bool onGround, string mode, uint code, bool shown)
    {
        AircraftModel aircraft = Aircraft(situation, phase, onGround, "IFR");
        aircraft.TransponderMode = mode;
        aircraft.BeaconCode = code;
        aircraft.AssignedBeaconCode = 4521;
        Assert.Equal(shown, Shows(aircraft, MenuIds.SquawkAssigned, VfrCommandsForIfr.None));
    }

    /// <summary>
    /// Ident shows in the quick list only while no STARS or ERAM position owns the aircraft's track: an owner, or an owner
    /// sector code alone, refers to one and hides it.
    /// </summary>
    [Theory]
    [InlineData(null, null, true)]
    [InlineData(null, "", true)]
    [InlineData("NCT_2C", "", false)]
    [InlineData("", "2C", false)]
    public void SquawkIdent_ShowsOnlyForAnUntrackedAircraft(string? owner, string? sectorCode, bool shown)
    {
        AircraftModel aircraft = Aircraft(AircraftSituation.IfrEnroute, "", onGround: false, "IFR");
        aircraft.Owner = owner;
        aircraft.OwnerSectorCode = sectorCode;
        Assert.Equal(shown, Shows(aircraft, MenuIds.SquawkIdent, VfrCommandsForIfr.None));
    }

    /// <summary>Ident hides for a missing aircraft, as every rule does: the resolver never sees one, the rule answers false.</summary>
    [Fact]
    public void SquawkIdent_HidesForAMissingAircraft() => Assert.False(AircraftCommandApplicability.ShowsIdentWhenUntracked(null));

    // --- Track and coordination: Accept, Cancel and Acknowledge by direction against the acting position ---

    private static readonly IReadOnlyList<QuickCommandEntry> TrackRowList =
    [
        new CatalogQuickCommandEntry(MenuIds.TrackAcceptHandoff, null),
        new CatalogQuickCommandEntry(MenuIds.TrackCancelHandoff, null),
        new CatalogQuickCommandEntry(MenuIds.TrackAcknowledgePointout, null),
    ];

    /// <summary>A context whose session acts as <paramref name="tcp"/> (null: unknown), with the position's callsign in NCT.</summary>
    private static MenuContext ActingContext(string? tcp, string? callsign)
    {
        MenuContext context = Context(VfrCommandsForIfr.None);
        return context with { Session = context.Session with { ActiveTcp = tcp, ActivePositionCallsign = callsign, ActiveTrackFacilityId = "NCT" } };
    }

    /// <summary>An enroute aircraft whose track is owned by <paramref name="owner"/>, an NCT position named by its sector code.</summary>
    private static AircraftModel Tracked(string owner)
    {
        AircraftModel aircraft = Aircraft(AircraftSituation.IfrEnroute, "", onGround: false, "IFR");
        aircraft.Owner = $"NCT_{owner}";
        aircraft.OwnerSectorCode = owner;
        aircraft.OwnerFacilityId = "NCT";
        return aircraft;
    }

    private static AircraftModel HandingOff(string from, string to)
    {
        AircraftModel aircraft = Tracked(from);
        aircraft.HandoffPeer = $"NCT_{to}";
        aircraft.HandoffPeerSectorCode = to;
        aircraft.HandoffPeerFacilityId = "NCT";
        return aircraft;
    }

    private static AircraftModel PointingOut(string from, string to)
    {
        AircraftModel aircraft = Tracked(from);
        aircraft.PointoutStatus = "Pending";
        aircraft.PointoutSenderCode = from;
        aircraft.PointoutRecipientCode = to;
        return aircraft;
    }

    /// <summary>The Track rows the quick list shows for <paramref name="aircraft"/> from a list holding all three.</summary>
    private static string[] TrackRows(AircraftModel aircraft, MenuContext context)
    {
        QuickCommandResolution resolution = QuickCommandResolver.Resolve(TrackRowList, aircraft, context, _ => true);
        return [.. resolution.Strip.Select(item => item.Entry.Id).Concat(resolution.Text.Select(entry => entry.Id))];
    }

    [Fact]
    public void AcceptHandoff_ShowsForAnyHandoffInProgress()
    {
        MenuContext acting2B = ActingContext("2B", "NCT_2B");
        AircraftModel redirected = HandingOff("2C", "2D");
        redirected.HandoffRedirectedByCallsign = "NCT_2B";
        redirected.HandoffRedirectedBySectorCode = "2B";
        redirected.HandoffRedirectedByFacilityId = "NCT";
        AircraftModel ownedRedirectedElsewhere = HandingOff("2B", "2D");
        ownedRedirectedElsewhere.HandoffRedirectedByCallsign = "NCT_2C";
        ownedRedirectedElsewhere.HandoffRedirectedBySectorCode = "2C";
        ownedRedirectedElsewhere.HandoffRedirectedByFacilityId = "NCT";

        Assert.Equal([MenuIds.TrackAcceptHandoff], TrackRows(HandingOff("2C", "2B"), acting2B));
        Assert.Equal([MenuIds.TrackAcceptHandoff, MenuIds.TrackCancelHandoff], TrackRows(HandingOff("2B", "2C"), acting2B));
        Assert.Equal([MenuIds.TrackAcceptHandoff], TrackRows(redirected, acting2B));
        Assert.Equal([MenuIds.TrackAcceptHandoff, MenuIds.TrackCancelHandoff], TrackRows(ownedRedirectedElsewhere, acting2B));
        Assert.Equal([MenuIds.TrackAcceptHandoff, MenuIds.TrackCancelHandoff], TrackRows(HandingOff("2C", "2D"), acting2B));
        Assert.DoesNotContain(MenuIds.TrackAcceptHandoff, TrackRows(Tracked("2B"), acting2B));
    }

    [Fact]
    public void CancelHandoff_ShowsForAnyPendingHandoffButOneToTheActingPosition()
    {
        MenuContext acting2B = ActingContext("2B", "NCT_2B");

        Assert.Equal([MenuIds.TrackAcceptHandoff, MenuIds.TrackCancelHandoff], TrackRows(HandingOff("2B", "2C"), acting2B));
        Assert.Equal([MenuIds.TrackAcceptHandoff, MenuIds.TrackCancelHandoff], TrackRows(HandingOff("2C", "2D"), acting2B));
        Assert.DoesNotContain(MenuIds.TrackCancelHandoff, TrackRows(HandingOff("2C", "2B"), acting2B));
        Assert.Empty(TrackRows(Tracked("2B"), acting2B));
    }

    [Fact]
    public void AcknowledgePointout_ShowsOnlyForAPendingPointoutToTheActingPosition()
    {
        MenuContext acting2B = ActingContext("2B", "NCT_2B");
        AircraftModel accepted = Tracked("2C");
        accepted.PointoutStatus = "Accepted";

        Assert.Equal([MenuIds.TrackAcknowledgePointout], TrackRows(PointingOut("2C", "2B"), acting2B));
        Assert.Empty(TrackRows(PointingOut("2B", "2C"), acting2B));
        Assert.Empty(TrackRows(accepted, acting2B));
    }

    [Fact]
    public void ThirdPartyHandoff_ShowsAcceptAndCancel_AndThirdPartyPointout_ShowsNoRow()
    {
        MenuContext acting2B = ActingContext("2B", "NCT_2B");

        Assert.Equal([MenuIds.TrackAcceptHandoff, MenuIds.TrackCancelHandoff], TrackRows(HandingOff("2C", "2D"), acting2B));
        Assert.Empty(TrackRows(PointingOut("2C", "2D"), acting2B));
    }

    [Fact]
    public void ActingAsAnotherPosition_FollowsTheSessionsActiveTcp()
    {
        AircraftModel aircraft = HandingOff("2C", "2D");

        Assert.Equal([MenuIds.TrackAcceptHandoff], TrackRows(aircraft, ActingContext("2D", "NCT_2D")));
        Assert.Equal([MenuIds.TrackAcceptHandoff, MenuIds.TrackCancelHandoff], TrackRows(aircraft, ActingContext("2C", "NCT_2C")));
        Assert.Equal([MenuIds.TrackAcceptHandoff], TrackRows(aircraft, ActingContext("2D", null)));
    }

    /// <summary>
    /// A tower cab acts under the facility its tracks carry (OAK_TWR as NCT 3O), so a handoff to it shows Accept and one from it
    /// shows Cancel beside Accept.
    /// </summary>
    [Fact]
    public void TowerCab_ActingUnderItsTrackFacility_ShowsAcceptAndCancel()
    {
        MenuContext context = Context(VfrCommandsForIfr.None);
        MenuContext oakTower = context with
        {
            Session = context.Session with { ActiveTcp = "3O", ActivePositionCallsign = "OAK_TWR", ActiveTrackFacilityId = "NCT" },
        };
        AircraftModel toTower = HandingOff("2C", "3O");
        toTower.HandoffPeer = "OAK_TWR";
        AircraftModel fromTower = HandingOff("3O", "2C");
        fromTower.Owner = "OAK_TWR";

        Assert.Equal([MenuIds.TrackAcceptHandoff], TrackRows(toTower, oakTower));
        Assert.Equal([MenuIds.TrackAcceptHandoff, MenuIds.TrackCancelHandoff], TrackRows(fromTower, oakTower));
    }

    [Fact]
    public void UnknownActingPosition_ShowsOnlyAcceptHandoff()
    {
        MenuContext unknown = ActingContext(null, "NCT_2B");

        Assert.Equal([MenuIds.TrackAcceptHandoff], TrackRows(HandingOff("2C", "2B"), unknown));
        Assert.Equal([MenuIds.TrackAcceptHandoff], TrackRows(HandingOff("2B", "2C"), unknown));
        Assert.Empty(TrackRows(PointingOut("2C", "2B"), unknown));
        Assert.Equal([MenuIds.TrackAcceptHandoff], TrackRows(HandingOff("2C", "2B"), Context(VfrCommandsForIfr.None)));
    }

    // --- Helicopters: Air taxi and Land, and no push rows ---

    private static AircraftModel Typed(string type, AircraftSituation situation, string phase, bool onGround)
    {
        TestVnasData.EnsureInitialized();
        AircraftModel aircraft = Aircraft(situation, phase, onGround, rules: "VFR");
        aircraft.AircraftType = type;
        return aircraft;
    }

    [Theory]
    [InlineData("EC35", false, true)]
    [InlineData("B738", true, false)]
    public void AtParking_PushRowsHiddenForAHelicopter_AirTaxiShownInstead(string type, bool pushShown, bool airTaxiShown)
    {
        AircraftModel parked = Typed(type, AircraftSituation.AtParking, "At Parking", onGround: true);

        Assert.Equal(pushShown, Shows(parked, MenuIds.GroundPushback, VfrCommandsForIfr.None));
        Assert.Equal(pushShown, Shows(parked, MenuIds.GroundPushbackTo, VfrCommandsForIfr.None));
        Assert.Equal(airTaxiShown, Shows(parked, MenuIds.GroundAirTaxi, VfrCommandsForIfr.None));
    }

    /// <summary>The push rows are a quick-list rule only: All Commands, which reads applicability alone, keeps them for a helicopter.</summary>
    [Fact]
    public void AtParking_Helicopter_AllCommandsKeepsThePushRows()
    {
        AircraftModel parked = Typed("EC35", AircraftSituation.AtParking, "At Parking", onGround: true);
        MenuContext context = Context(VfrCommandsForIfr.None);

        Assert.True(MenuCatalog.Get(MenuIds.GroundPushback).IsApplicable(parked, context));
        Assert.True(MenuCatalog.Get(MenuIds.GroundPushbackTo).IsApplicable(parked, context));
    }

    /// <summary>The field-in-sight hide is a quick-list rule only: All Commands, which reads applicability alone, keeps the row.</summary>
    [Fact]
    public void ReportFieldInSight_AfterTheReport_AllCommandsKeepsTheRow()
    {
        AircraftModel aircraft = Aircraft(AircraftSituation.Approach, "InterceptCourse", onGround: false, rules: "IFR");
        aircraft.SituationFlags = SituationFlags.HasReportedFieldInSight;
        Assert.True(MenuCatalog.Get(MenuIds.ApproachReportFieldInSight).IsApplicable(aircraft, Context(VfrCommandsForIfr.None)));
    }

    [Theory]
    [InlineData(AircraftSituation.HoldingOnGround, "Holding In Position")]
    [InlineData(AircraftSituation.HoldingShort, "Holding Short 28R")]
    [InlineData(AircraftSituation.RolloutExit, "Clearing Runway")]
    public void GroundSituations_ShowAirTaxi_ForAHelicopterOnly(AircraftSituation situation, string phase)
    {
        Assert.True(Shows(Typed("EC35", situation, phase, onGround: true), MenuIds.GroundAirTaxi, VfrCommandsForIfr.None));
        Assert.False(Shows(Typed("C172", situation, phase, onGround: true), MenuIds.GroundAirTaxi, VfrCommandsForIfr.None));
    }

    /// <summary>
    /// On the landing rollout a helicopter is offered Air taxi only once it decelerates, as Cross runway waits: a ground
    /// movement instruction is not issued on the landing roll right after touchdown (7110.65 §3-10-9.a NOTE).
    /// </summary>
    [Theory]
    [InlineData(SituationFlags.None, false)]
    [InlineData(SituationFlags.RolloutDecelerating, true)]
    public void LandingRollout_ShowsAirTaxi_OnlyOnceDecelerating(SituationFlags flags, bool shown)
    {
        AircraftModel heli = Typed("EC35", AircraftSituation.RolloutExit, "Landing", onGround: true);
        heli.SituationFlags = flags;

        Assert.Equal(shown, Shows(heli, MenuIds.GroundAirTaxi, VfrCommandsForIfr.None));
    }

    [Theory]
    [InlineData(AircraftSituation.VfrFlightFollowing, "")]
    [InlineData(AircraftSituation.Taxiing, "AirTaxi")]
    [InlineData(AircraftSituation.Holding, "VFR Hold")]
    [InlineData(AircraftSituation.Final, "HelicopterApproach")]
    public void AirborneSituations_ShowLand_ForAHelicopterOnly(AircraftSituation situation, string phase)
    {
        Assert.True(Shows(Typed("EC35", situation, phase, onGround: false), MenuIds.GroundLandHelicopter, VfrCommandsForIfr.None));
        Assert.False(Shows(Typed("EC35", situation, phase, onGround: false), MenuIds.GroundAirTaxi, VfrCommandsForIfr.None));
        Assert.False(Shows(Typed("C172", situation, phase, onGround: false), MenuIds.GroundLandHelicopter, VfrCommandsForIfr.None));
    }
}
