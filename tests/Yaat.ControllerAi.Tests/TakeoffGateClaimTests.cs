using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;

namespace Yaat.ControllerAi.Tests;

/// <summary>How crossings that claim the runway before anyone is on it close the takeoff gate, by hand-written rows.</summary>
public class TakeoffGateClaimTests
{
    private const double Now = 1000;
    private const string Other = "OTHER";

    private static readonly GateBlock Claimed = new(GateBlockKind.CrossingInProgress, Other, "3-1-3", null);

    [Fact]
    public void Claimant_ClosesWithNoOpeningTime()
    {
        GateResult result = TakeoffGate.Judge(Question([Other], []));

        Assert.Equal([Claimed], result.Blocks);
        Assert.Null(result.OpensAtSeconds);
        Assert.Null(result.ClosesAtSeconds);
    }

    [Fact]
    public void EveryClaimant_IsNamed()
    {
        GateResult result = TakeoffGate.Judge(Question(["A", "B"], []));

        Assert.Equal([Claimed with { AircraftId = "A" }, Claimed with { AircraftId = "B" }], result.Blocks);
    }

    [Fact]
    public void ClaimantAlsoCrossing_ListedOnce()
    {
        GateResult result = TakeoffGate.Judge(Question([Other], [Use(SurfaceUseKind.Crossing)]));

        Assert.Equal([Claimed], result.Blocks);
    }

    [Fact]
    public void ClaimantThatBlocksByAnotherUse_IsListedForThatUseOnly()
    {
        GateResult onSurface = TakeoffGate.Judge(Question([Other], [Use(SurfaceUseKind.OnSurface)]));
        Assert.Equal([new GateBlock(GateBlockKind.RunwayOccupied, Other, "3-9-6.b", null)], onSurface.Blocks);

        LeaderRow leader = Leaders.Row(Leaders.Wake(Other, WakeCategory.F)) with { UsesFromOtherEnd = OtherEndUse.SameRunway };
        GateResult opposite = TakeoffGate.Judge(Question([Other], []) with { Leaders = [leader] });
        Assert.Equal([new GateBlock(GateBlockKind.OppositeDirection, Other, "3-9-6.j", null)], opposite.Blocks);
    }

    /// <summary>The claim ends later than the lander's rollout, since nothing says when it ends.</summary>
    [Fact]
    public void LanderClearAtATimeThatAlsoClaims_IsListedForTheClaim()
    {
        SurfaceUse lander = new(Other, SurfaceUseKind.LanderOnPavement, TurningOff: false, ClearSeconds: 20);
        Assert.Equal(Now + 20, TakeoffGate.Judge(Question([], [lander])).OpensAtSeconds);

        GateResult result = TakeoffGate.Judge(Question([Other], [lander]));

        Assert.Equal([Claimed], result.Blocks);
        Assert.Null(result.OpensAtSeconds);
    }

    [Fact]
    public void DeparturesOwnClaim_IsIgnored() => Assert.True(TakeoffGate.Judge(Question(["DEPARTURE"], [])).IsOpen);

    [Theory]
    [InlineData("B", "A")]
    [InlineData("A", "A")]
    public void ClaimantsUnsortedOrRepeated_AreRefused(string first, string second) =>
        Assert.Throws<ArgumentException>(() => TakeoffGate.Judge(Question([first, second], [])));

    private static SurfaceUse Use(SurfaceUseKind kind) => new(Other, kind, TurningOff: false, ClearSeconds: null);

    private static TakeoffQuestion Question(IReadOnlyList<string> claimants, IReadOnlyList<SurfaceUse> surface) =>
        new()
        {
            NowSeconds = Now,
            LagSeconds = 5,
            Departure = new DepartureRow
            {
                AircraftId = "DEPARTURE",
                HeldForRelease = false,
                SuperOrHeavyInMotion = false,
                CrossingLeft = false,
                InPosition = true,
                LiningUp = false,
                SecondsToBar = 0,
                SeparationAfterRoll = new SeparationAfterRoll(30, 35, 40),
            },
            Runway = new TakeoffRunway
            {
                End = "28R",
                ArrivalCutoffNm = null,
                Arrivals = [],
                Surface = surface,
                CrossingClaimants = claimants,
            },
            Leaders = [],
        };
}
