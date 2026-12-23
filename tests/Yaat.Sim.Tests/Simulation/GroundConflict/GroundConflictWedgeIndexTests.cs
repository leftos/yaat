using System.Reflection;
using Xunit;
using Yaat.Sim.Tests.Simulation.GroundTaxi;
using Yaat3914 = Yaat.Sim.Tests.Simulation.GroundTaxi.Yaat3914PushFinishShortTests;

namespace Yaat.Sim.Tests.Simulation.GroundConflict;

/// <summary>
/// The ground standoffs the conflict detector leaves today, each with the tests that pin it. A standoff in which each aircraft at
/// rest is stopped for the other is a wait cycle, and the RPO gets one "are blocking each other" line for it
/// (<see cref="WaitCycleLineTests"/>). Every row names its pinning test by <c>nameof</c>, so renaming or deleting a pin breaks the build, and the test checks the pin is still a test.
/// <list type="bullet">
/// <item>W1: a taxier given way to a push, head-on inside the push's stop distance. Both stop; no line in the one pass pinned. A
/// wait-cycle line once both stand is not covered by a test.</item>
/// <item>W2: SFO F6 held in its push beside F7 holding after its own, F7 then sent TAXI A. Both wait; one wait-cycle line on F6.</item>
/// <item>W3: a taxier held inside a pull's floor. Both held; the wait-cycle line, then the taxier's 60 s notice.</item>
/// <item>W4: an aircraft parked late in an accepted push's path. Both stay on their stands; one late-parked warning, and once
/// the late aircraft is cleared to taxi and waits on its stand for the push, one wait-cycle line too.</item>
/// <item>W5: simultaneous alley pushes and a taxi merge, standoffs once seen and now resolved by the pair tie-breaks.</item>
/// <item>W6: two taxiers nose to nose on one line, which the pathfinder can route: with no layout both stop; on SFO's arrival
/// line one pass slows one of them.</item>
/// <item>W7: a push held more than 20 ft from its end by a finished push. It keeps holding, with one line per hold.</item>
/// </list>
/// </summary>
public class GroundConflictWedgeIndexTests
{
    public static TheoryData<string, Type, string> Pins() =>
        new()
        {
            {
                "W1",
                typeof(GroundConflictDetectorTests),
                nameof(GroundConflictDetectorTests.GiveWayHolder_HeadOnInsideStopDistance_BothStop_TheDocumentedWedge)
            },
            { "W1", typeof(GroundConflictDetectorTests), nameof(GroundConflictDetectorTests.GiveWayHolder_PushPathTowardMover_PusherStops) },
            {
                "W2",
                typeof(Yaat3906SimultaneousPushTests),
                nameof(Yaat3906SimultaneousPushTests.SimultaneousBarePushes_F6F7_OtherSentTaxi_BothWaitUntilTheHeldPushIsTaxied)
            },
            {
                "W2",
                typeof(GroundConflictGoldenTraceTests),
                nameof(GroundConflictGoldenTraceTests.SfoF6F7_SimultaneousPushesThenTaxis_MatchesGolden)
            },
            { "W2", typeof(WaitCycleLineTests), nameof(WaitCycleLineTests.F6HeldInItsPush_F7SentToTaxiThroughIt_OneCycleLineOnTheLowestCallsign) },
            {
                "W3",
                typeof(Yaat3883TaxierPastStoppedTowTests),
                nameof(Yaat3883TaxierPastStoppedTowTests.TaxierInsideThePullsFloor_StaysHeld_AndTheTowKeepsItsStop)
            },
            {
                "W3",
                typeof(Yaat3906SimultaneousPushTests),
                nameof(Yaat3906SimultaneousPushTests.SimultaneousBarePushes_F6F7_WithATaxierHeldInsideTheFloor_TheHeldPushKeepsHolding)
            },
            {
                "W4",
                typeof(PushWaitsOnStandTests),
                nameof(PushWaitsOnStandTests.AircraftParkedLateInThePushPath_ThePushStaysOnTheStandAndTheRpoIsWarnedOnce)
            },
            {
                "W4",
                typeof(PushWaitsOnStandTests),
                nameof(PushWaitsOnStandTests.LateParkedAtC9ClearedToTaxi_PushOffC7Unmoved_BothStayUntilANewPushGoesRoundIt)
            },
            {
                "W4",
                typeof(WaitCycleLineTests),
                nameof(WaitCycleLineTests.LateParkedAtC9GivenTaxi_PushOffC7Unmoved_OneCycleLine_AndTheLateParkWarningStays)
            },
            {
                "W5",
                typeof(SfoSimultaneousAlleyPushTests),
                nameof(SfoSimultaneousAlleyPushTests.FiveAlley_TailToTail_BothPushesComplete_NeitherHeldLong)
            },
            {
                "W5",
                typeof(SfoSixAlleyArrivalAheadOfPushTests),
                nameof(SfoSixAlleyArrivalAheadOfPushTests.ArrivalCrossesAlleyAheadOfPush_PushCompletes)
            },
            { "W5", typeof(IssueS1OakDeadlockTests), nameof(IssueS1OakDeadlockTests.ConvergenceWinner_DoesNotStallAcrossMerge) },
            { "W6", typeof(GroundConflictPairMatrixTests), nameof(GroundConflictPairMatrixTests.TaxiTaxi_HeadOnOnOneLine_OneSlowsAndYields) },
            { "W6", typeof(GroundConflictDetectorTests), nameof(GroundConflictDetectorTests.TwoMoving_HeadOn_NoLayout_BothStop) },
            {
                "W7",
                typeof(Yaat3906SimultaneousPushTests),
                nameof(Yaat3906SimultaneousPushTests.SimultaneousBarePushes_F6F7_TheHeldPushHoldsWithOneLine_ThenCompletesOnceTheOtherLeaves)
            },
            {
                "W7",
                typeof(Yaat3914),
                nameof(Yaat3914.Push_HeldWithinTwentyFeet_WithItsTaxiOutBlocked_HoldsWithOneLinePerHold_AndCompletesOnceTheBlockerLeaves)
            },
        };

    [Theory]
    [MemberData(nameof(Pins))]
    public void EveryWedge_IsPinnedByATest(string wedge, Type owner, string method)
    {
        MethodInfo? pin = owner.GetMethod(method, BindingFlags.Public | BindingFlags.Instance);
        Assert.True(pin is not null, $"{wedge}: {owner.Name}.{method} is not a public test method");
        Assert.True(pin.GetCustomAttributes<FactAttribute>(inherit: true).Any(), $"{wedge}: {owner.Name}.{method} is not a [Fact] or [Theory]");
    }
}
