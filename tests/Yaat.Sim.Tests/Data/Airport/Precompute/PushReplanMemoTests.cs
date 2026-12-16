using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using static Yaat.Sim.Tests.Data.Airport.Precompute.PushTargetLiveCheckFixtures;

namespace Yaat.Sim.Tests.Data.Airport.Precompute;

/// <summary>
/// The live check plans a target again past an aircraft at its stand once for the same inputs
/// (<see cref="PushReplanMemo"/>): a B738 on OAK gate 26 pushed onto TE, whose stored path the B738 on gate 27 blocks.
/// </summary>
public class PushReplanMemoTests
{
    /// <summary>How far the moved neighbour is shifted along its nose, feet: enough to differ, too little to clear the path.</summary>
    private const double ShiftFt = 1.0;

    private readonly AirportGroundLayout _layout;
    private readonly PrecomputedPushTarget _target;
    private readonly PushReplanMemo _memo = new();

    public PushReplanMemoTests()
    {
        TestVnasData.EnsureInitialized();
        _layout = PushTargetPlannerTests.Oak();
        _target = Target(PushTargetPlannerFixtures.OakEntries.Value, "26", GroupOf(Narrowbody), "TE");
    }

    [Fact]
    public void SameInputs_AreNotPlannedAgain()
    {
        PushTargetLiveVerdict first = Check(OnStand("25", Gate25Neighbour), OnStand("27", Gate27Neighbour));
        Assert.Equal(1, _memo.ReplansMade);

        PushTargetLiveVerdict second = Check(OnStand("25", Gate25Neighbour), OnStand("27", Gate27Neighbour));

        Assert.Equal(1, _memo.ReplansMade);
        Assert.Equal(first, second);
    }

    [Fact]
    public void AMovedBlocker_IsPlannedAgain()
    {
        NeighbourCandidate blocker = OnStand("27", Gate27Neighbour);
        Check(blocker);
        Assert.Equal(1, _memo.ReplansMade);

        Check(blocker with { Position = Offset(new PushbackPose(blocker.Position, blocker.TrueHeadingDeg), 0.0, ShiftFt) });

        Assert.Equal(2, _memo.ReplansMade);
    }

    [Fact]
    public void AThirdAircraftLeaving_IsPlannedAgain()
    {
        Check(OnStand("25", Gate25Neighbour), OnStand("27", Gate27Neighbour));
        Assert.Equal(1, _memo.ReplansMade);

        Check(OnStand("27", Gate27Neighbour));

        Assert.Equal(2, _memo.ReplansMade);
    }

    [Fact]
    public void AnAircraftAppearingBeyondTheKeyRange_IsNotPlannedAgain()
    {
        Check(OnStand("27", Gate27Neighbour));
        Assert.Equal(1, _memo.ReplansMade);

        Check(OnStand("27", Gate27Neighbour), AheadOfTheStand(4000.0));

        Assert.Equal(1, _memo.ReplansMade);
    }

    [Fact]
    public void AnAircraftLeavingInsideTheKeyRange_IsPlannedAgain()
    {
        Check(OnStand("27", Gate27Neighbour), AheadOfTheStand(2000.0));
        Assert.Equal(1, _memo.ReplansMade);

        Check(OnStand("27", Gate27Neighbour));

        Assert.Equal(2, _memo.ReplansMade);
    }

    /// <summary>A B738 stopped <paramref name="feet"/> ahead of the aircraft's nose, on no stand.</summary>
    private NeighbourCandidate AheadOfTheStand(double feet)
    {
        PushbackPose start = StartOf(Stand(_layout, "26"));
        return Parked("SWA2600", Narrowbody, new PushbackPose(Offset(start, 0.0, feet), start.NoseTrueDeg), null);
    }

    private NeighbourCandidate OnStand(string stand, string callsign) => Parked(callsign, Narrowbody, StartOf(Stand(_layout, stand)), stand);

    private PushTargetLiveVerdict Check(params NeighbourCandidate[] others) =>
        PushTargetLiveCheck.Check(
            _target,
            Request(_layout, OnStand("26", Subject), AircraftFootprint.FromType(Narrowbody), others) with
            {
                Replans = _memo,
            }
        );
}
