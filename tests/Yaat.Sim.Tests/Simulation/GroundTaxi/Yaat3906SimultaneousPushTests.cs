using System.Globalization;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// YAAT-3906: the conflict detector now sweeps a tug move against a neighbour whatever the neighbour's bearing, so a
/// neighbour behind or abeam whose outline is already under the floor at the live pose could hold a tow at 0 for good.
/// Two aircraft at adjacent SFO stands, each its stand's usual type, are given a bare PUSH in the same second: both must
/// finish their pushes, or the held one hold outside the pair's floor until the other moves, and their outlines must never
/// come inside the pair's floor.
/// </summary>
public class Yaat3906SimultaneousPushTests(ITestOutputHelper output)
{
    private const string First = "UAL301";
    private const string Second = "UAL302";

    /// <summary>Both pushes finish well inside this; a frozen tow never does.</summary>
    private const int PushBudgetSeconds = 300;

    [Theory]
    [InlineData("D3", "D4")]
    public void SimultaneousBarePushes_AtAdjacentStands_BothComplete_OutsideTheFloor(string firstStand, string secondStand)
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState first = Spawn(ground, First, firstStand);
        AircraftState second = Spawn(ground, Second, secondStand);
        var frame = new GroundOutlineFrame(first.Position);
        var firstSize = GroundOutlineSize.Of(AircraftFootprint.FromType(first.AircraftType), towedNoseFirst: false);
        var secondSize = GroundOutlineSize.Of(AircraftFootprint.FromType(second.AircraftType), towedNoseFirst: false);
        double ClearanceFt() =>
            GroundOutline.Clearance(
                GroundOutline.At(frame.ToLocal(first.Position), first.TrueHeading.Degrees, firstSize),
                GroundOutline.At(frame.ToLocal(second.Position), second.TrueHeading.Degrees, secondSize)
            );
        double startFt = ClearanceFt();
        double floorFt = GroundOutlineSweep.FloorFt(startFt, GroundOutlineSweep.PairWingtipBufferFt(firstSize.DesignGroup, secondSize.DesignGroup));

        CommandResult firstPush = ground.Engine.SendCommand(First, "PUSH");
        CommandResult secondPush = ground.Engine.SendCommand(Second, "PUSH");
        output.WriteLine($"{First} {first.AircraftType} at {firstStand}: PUSH {firstPush.Success} \"{firstPush.Message}\"");
        output.WriteLine($"{Second} {second.AircraftType} at {secondStand}: PUSH {secondPush.Success} \"{secondPush.Message}\"");
        Assert.True(firstPush.Success, firstPush.Message);
        Assert.True(secondPush.Success, secondPush.Message);

        double leastFt = startFt;
        int doneSecond = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => (first.Phases?.CurrentPhase is HoldingAfterPushbackPhase) && (second.Phases?.CurrentPhase is HoldingAfterPushbackPhase),
            PushBudgetSeconds,
            _ => leastFt = Math.Min(leastFt, ClearanceFt())
        );
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"start {startFt:F2} ft, floor {floorFt:F2} ft, least {leastFt:F2} ft, done at {doneSecond}; "
                    + $"{First} {first.Phases?.CurrentPhase?.Name} at {first.GroundSpeed:F1} kt "
                    + $"yielding to {first.Ground.AutoYieldTarget ?? "nobody"}, "
                    + $"{Second} {second.Phases?.CurrentPhase?.Name} at {second.GroundSpeed:F1} kt "
                    + $"yielding to {second.Ground.AutoYieldTarget ?? "nobody"}"
            )
        );

        Assert.True(doneSecond > 0, $"both pushes had not finished after {PushBudgetSeconds} s");
        Assert.True(
            leastFt >= floorFt,
            string.Create(CultureInfo.InvariantCulture, $"the outlines came {leastFt:F2} ft apart, inside the {floorFt:F2} ft floor")
        );
    }

    /// <summary>
    /// F6 and F7 pushed in the same second: F7 finishes first and holds after its own push, and F6's remaining path would come
    /// inside the pair's floor of it. F6 comes to rest about 25.5 ft short of its planned end, over the 20 ft within which a push
    /// may finish short, so it keeps holding, outside the floor, and the RPO gets one line for the hold. Once F7 is gone, F6
    /// resumes by itself and completes its push at its planned end, with no finish-short notice.
    /// </summary>
    [Fact]
    public void SimultaneousBarePushes_F6F7_TheHeldPushHoldsWithOneLine_ThenCompletesOnceTheOtherLeaves()
    {
        if (HoldF6ForF7() is not { } run)
        {
            return;
        }

        (SfoGround ground, AircraftState first, _, LatLon firstEnd, List<string> warnings, Func<double> clearanceFt, double floorFt) = run;
        double leastFt = clearanceFt();
        int left = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => first.Phases?.CurrentPhase is not PushbackPhase,
            HeldSeconds,
            _ => leastFt = Math.Min(leastFt, clearanceFt())
        );
        double shortFt = FeetBetween(first.Position, firstEnd);
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"held: {First} {first.Phases?.CurrentPhase?.Name} {shortFt:F2} ft short of its planned end, "
                    + $"yielding to {first.Ground.AutoYieldTarget ?? "nobody"}; least {leastFt:F2} ft, floor {floorFt:F2} ft; "
                    + $"warnings [{string.Join("; ", warnings)}]"
            )
        );

        Assert.True(left == -1, $"{First} left its push at t={left}s while {Second} still holds after its own");
        Assert.True(first.Phases?.CurrentPhase is PushbackPhase);
        Assert.Equal(ExpectedShortfallFt, shortFt, ShortfallToleranceFt);
        Assert.True(shortFt > GroundConflictDetector.FinishShortWithinFt);
        Assert.Equal(Second, first.Ground.AutoYieldTarget);
        Assert.Equal(1, warnings.Count(w => string.Equals(w, HoldingLine, StringComparison.Ordinal)));
        Assert.DoesNotContain(warnings, w => w.Contains("finished its push short", StringComparison.Ordinal));
        Assert.True(leastFt >= floorFt, string.Create(CultureInfo.InvariantCulture, $"came {leastFt:F2} ft apart, inside the {floorFt:F2} ft floor"));

        ground.Engine.DeleteAircraft(Second, "DEL");
        int done = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => first.Phases?.CurrentPhase is HoldingAfterPushbackPhase,
            PushBudgetSeconds,
            eachSecond: null
        );
        double offEndFt = FeetBetween(first.Position, firstEnd);
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{Second} deleted; {First} done at {done}, {offEndFt:F2} ft off its planned end; warnings [{string.Join("; ", warnings)}]"
            )
        );

        Assert.True(done > 0, $"{First} did not complete its push within {PushBudgetSeconds} s of {Second} leaving");
        Assert.True(
            offEndFt <= PlannedEndToleranceFt,
            string.Create(CultureInfo.InvariantCulture, $"{First} ended {offEndFt:F2} ft off its planned end")
        );
        Assert.Equal(1, warnings.Count(w => string.Equals(w, HoldingLine, StringComparison.Ordinal)));
        Assert.DoesNotContain(warnings, w => w.Contains("finished its push short", StringComparison.Ordinal));
    }

    /// <summary>
    /// F6 held short beside F7 as above, and F7 sent to taxi: F7's taxi path runs through F6 and F6's remaining push comes inside
    /// the pair's floor of F7, so both wait, F7 giving way to F6, and F6 carries the one wait-cycle line (<see cref="CycleLine"/>)
    /// that explains it. Once F6 is sent to taxi too, both get going.
    /// </summary>
    [Fact]
    public void SimultaneousBarePushes_F6F7_OtherSentTaxi_BothWaitUntilTheHeldPushIsTaxied()
    {
        if (HoldF6ForF7() is not { } run)
        {
            return;
        }

        (SfoGround ground, AircraftState first, AircraftState second, _, _, _, _) = run;
        CommandResult secondTaxi = ground.Engine.SendCommand(Second, TaxierCommand);
        Assert.True(secondTaxi.Success, secondTaxi.Message);
        int moved = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => (first.GroundSpeed >= StillKts) || (second.GroundSpeed >= StillKts),
            HeldSeconds,
            eachSecond: null
        );
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{Second} sent {TaxierCommand}: moved at {moved}; {First} {first.GroundSpeed:F2} kt, {Second} {second.GroundSpeed:F2} kt "
                    + $"yielding to {second.Ground.AutoYieldTarget ?? "nobody"}"
            )
        );
        Assert.True(moved == -1, $"one of the pair moved at t={moved}s before {First} was taxied");
        Assert.Equal(First, second.Ground.AutoYieldTarget);
        Assert.Equal(1, run.Warnings.Count(w => string.Equals(w, CycleLine, StringComparison.Ordinal)));

        CommandResult firstTaxi = ground.Engine.SendCommand(First, TaxierCommand);
        Assert.True(firstTaxi.Success, firstTaxi.Message);
        LatLon firstFrom = first.Position;
        LatLon secondFrom = second.Position;
        int both = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => (FeetBetween(firstFrom, first.Position) >= TaxiedAwayFt) && (FeetBetween(secondFrom, second.Position) >= TaxiedAwayFt),
            HeldSeconds,
            eachSecond: null
        );
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{First} sent {TaxierCommand}: both {TaxiedAwayFt} ft on at {both}; {First} {FeetBetween(firstFrom, first.Position):F1} ft, "
                    + $"{Second} {FeetBetween(secondFrom, second.Position):F1} ft"
            )
        );
        Assert.True(both > 0, $"the pair had not both moved {TaxiedAwayFt} ft within {HeldSeconds} s of {First} being taxied");
    }

    /// <summary>The F6/F7 pair once F6 is held at rest in its push for F7: its pieces, the pusher's warnings and the clearance.</summary>
    private sealed record F6F7Hold(
        SfoGround Ground,
        AircraftState First,
        AircraftState Second,
        LatLon FirstEnd,
        List<string> Warnings,
        Func<double> ClearanceFt,
        double FloorFt
    );

    /// <summary>
    /// F6 and F7 pushed in the same second, ticked until F7 holds after its own push and F6 is at rest in its push, held at 0;
    /// null when SFO's layout is missing.
    /// </summary>
    private F6F7Hold? HoldF6ForF7()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return null;
        }

        AircraftState first = Spawn(ground, First, "F6");
        AircraftState second = Spawn(ground, Second, "F7");
        var firstSize = GroundOutlineSize.Of(AircraftFootprint.FromType(first.AircraftType), towedNoseFirst: false);
        var secondSize = GroundOutlineSize.Of(AircraftFootprint.FromType(second.AircraftType), towedNoseFirst: false);
        var frame = new GroundOutlineFrame(first.Position);
        double ClearanceFt() =>
            GroundOutline.Clearance(
                GroundOutline.At(frame.ToLocal(first.Position), first.TrueHeading.Degrees, firstSize),
                GroundOutline.At(frame.ToLocal(second.Position), second.TrueHeading.Degrees, secondSize)
            );
        double leastFt = ClearanceFt();
        double floorFt = GroundOutlineSweep.FloorFt(leastFt, GroundOutlineSweep.PairWingtipBufferFt(firstSize.DesignGroup, secondSize.DesignGroup));
        List<string> warnings = [];
        ground.Engine.WarningEmitted += (from, text) =>
        {
            if (string.Equals(from, First, StringComparison.Ordinal))
            {
                warnings.Add(text);
            }
        };

        Assert.True(ground.Engine.SendCommand(First, "PUSH").Success);
        LatLon firstEnd = LastPlannedEnd(first);
        Assert.True(ground.Engine.SendCommand(Second, "PUSH").Success);

        int held = SfoGroundHarness.TickUntil(
            ground.Engine,
            () =>
                (second.Phases?.CurrentPhase is HoldingAfterPushbackPhase)
                && (first.Phases?.CurrentPhase is PushbackPhase)
                && (first.GroundSpeed <= TugReleasePhase.AtRestKts)
                && (first.Ground.SpeedLimit is <= 0.0),
            PushBudgetSeconds,
            _ => leastFt = Math.Min(leastFt, ClearanceFt())
        );
        Assert.True(held > 0, $"{First} never came to rest held in its push while {Second} holds after its own");
        Assert.True(leastFt >= floorFt, string.Create(CultureInfo.InvariantCulture, $"came {leastFt:F2} ft apart, inside the {floorFt:F2} ft floor"));
        return new F6F7Hold(ground, first, second, firstEnd, warnings, ClearanceFt, floorFt);
    }

    /// <summary>The line the RPO gets once for F6's hold beside F7.</summary>
    private const string HoldingLine = $"{First} holding its push for {Second}";

    /// <summary>The wait-cycle line the RPO gets once, on F6, for F6 held in its push and F7 taxied through it.</summary>
    private const string CycleLine = $"{First} and {Second} are blocking each other ({First} pushing, {Second} taxiing): give {First} a TAXI";

    /// <summary>Slower than this, an aircraft counts as standing still, knots.</summary>
    private const double StillKts = 0.1;

    /// <summary>How far each of the pair must get once both are taxied, feet.</summary>
    private const double TaxiedAwayFt = 100.0;

    /// <summary>
    /// F6 and F7 pushed in the same second, and a taxier cleared down the alley stopped inside F6's floor facing it, as F7
    /// finishes: F6 is held at 0 both by F7, holding after its own push, and by the taxier held inside its floor. A held taxier
    /// is not an aircraft that finished its own push, so F6 keeps holding while both stand: it stays in its push and the RPO
    /// gets no finish-short notice.
    /// </summary>
    [Fact]
    public void SimultaneousBarePushes_F6F7_WithATaxierHeldInsideTheFloor_TheHeldPushKeepsHolding()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState first = Spawn(ground, First, "F6");
        AircraftState second = Spawn(ground, Second, "F7");
        List<string> warnings = [];
        ground.Engine.WarningEmitted += (_, text) => warnings.Add(text);
        LatLon firstStart = first.Position;
        Assert.True(ground.Engine.SendCommand(First, "PUSH").Success);
        LatLon firstEnd = LastPlannedEnd(first);
        Assert.True(ground.Engine.SendCommand(Second, "PUSH").Success);

        bool AtRestForSecond() =>
            (second.Phases?.CurrentPhase is HoldingAfterPushbackPhase)
            && (first.Phases?.CurrentPhase is PushbackPhase firstMove)
            && firstMove.HasRampPriority(first)
            && (FeetBetween(firstStart, first.Position) >= TaxierClearedAtFt)
            && (first.GroundSpeed <= TugReleasePhase.AtRestKts);
        AircraftState? taxier = null;
        void ClearTaxier()
        {
            GroundNode node = ground.Layout.Nodes.Values.MinBy(n => GeoMath.DistanceNm(n.Position, firstEnd))!;
            var heading = new TrueHeading(GeoMath.BearingTo(node.Position, first.Position));
            taxier = SfoGroundHarness.SpawnAt(ground, Taxier, "B738", (node, heading), new HoldingInPositionPhase());
            output.WriteLine($"{First} at {FeetBetween(firstStart, first.Position):F1} ft, {first.GroundSpeed:F2} kt as {Taxier} is cleared");
            CommandResult taxi = ground.Engine.SendCommand(Taxier, TaxierCommand);
            output.WriteLine(
                $"{Taxier} at node {node.Id}, {FeetBetween(node.Position, firstEnd):F1} ft from {First}'s end, "
                    + $"facing {heading.Degrees:F0}: {taxi.Success} \"{taxi.Message}\""
            );
            Assert.True(taxi.Success, taxi.Message);
            taxier!.Ground.SetTaxierHeldFor([First]);
        }

        Assert.True(
            TickToSubTick(ground.Engine, AtRestForSecond, ClearTaxier, PushBudgetSeconds),
            $"{First} never came to rest for {Second} in its push"
        );
        Assert.NotNull(taxier);

        int firstDone = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => first.Phases?.CurrentPhase is not PushbackPhase,
            HeldSeconds,
            s =>
                output.WriteLine(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"t={s}: {First} {first.Phases?.CurrentPhase?.Name} {first.GroundSpeed:F2} kt limit {first.Ground.SpeedLimit} "
                            + $"yielding to {first.Ground.AutoYieldTarget ?? "nobody"}; "
                            + $"{Taxier} {taxier.Phases?.CurrentPhase?.Name} {taxier.GroundSpeed:F2} kt"
                    )
                )
        );
        output.WriteLine($"warnings [{string.Join("; ", warnings)}]");
        Assert.True(firstDone == -1, $"{First} left its push at t={firstDone}s while both blockers stand");
        Assert.True(taxier.GroundSpeed < 0.1, $"test setup: {Taxier} moving at {taxier.GroundSpeed:F2} kt");
        Assert.DoesNotContain(warnings, w => w.Contains("finished its push short", StringComparison.Ordinal));
        Assert.DoesNotContain(warnings, w => w.Contains("holding its push for", StringComparison.Ordinal));
    }

    /// <summary>
    /// Runs the engine a physics sub-tick at a time until <paramref name="done"/> holds, runs <paramref name="onDone"/> there,
    /// mid-second, so the rest of the second's passes see what it did before the next phase tick reads them, and finishes the
    /// second: false when it never holds within <paramref name="maxSeconds"/>.
    /// </summary>
    private static bool TickToSubTick(SimulationEngine engine, Func<bool> done, Action onDone, int maxSeconds)
    {
        double subDelta = 1.0 / SimulationEngine.PhysicsSubTickRate;
        for (int second = 1; second <= maxSeconds; second++)
        {
            engine.BeginSecond();
            engine.OpenSecond(engine.BareHost);
            engine.RunPrePhysics(engine.BareHost);
            bool met = false;
            for (int sub = 0; sub < SimulationEngine.PhysicsSubTickRate; sub++)
            {
                engine.RunPhysicsSubTick(subDelta, sub);
                if (!met && done())
                {
                    met = true;
                    onDone();
                }
            }

            engine.RunPostPhysics(engine.BareHost);
            engine.RunEndOfSecond(engine.BareHost);
            if (met)
            {
                return true;
            }
        }

        return false;
    }

    private const string Taxier = "UAL300";

    private const string TaxierCommand = "TAXI A";

    /// <summary>How far F6 has pushed, at least, when it comes to rest for F7 and the taxier is cleared, feet.</summary>
    private const double TaxierClearedAtFt = 60.0;

    /// <summary>How long the held push is watched once both blockers stand, seconds.</summary>
    private const int HeldSeconds = 120;

    /// <summary>How far off its planned end a push may finish and still count as finished at it, feet.</summary>
    private const double PlannedEndToleranceFt = 1.0;

    /// <summary>How far short of its planned end F6 holds, feet, as measured: about 26.9 ft.</summary>
    private const double ExpectedShortfallFt = 26.9;

    /// <summary>How far the measured shortfall may drift, feet.</summary>
    private const double ShortfallToleranceFt = 1.0;

    /// <summary>The planned end of the last tug move installed on the aircraft.</summary>
    private static LatLon LastPlannedEnd(AircraftState aircraft) => ((PushbackPhase)aircraft.Phases!.Phases.Last(p => p is PushbackPhase)).PlannedEnd;

    private static double FeetBetween(LatLon a, LatLon b) => GeoMath.DistanceNm(a, b) * GeoMath.FeetPerNm;

    /// <summary>An aircraft of the stand's usual type parked at it.</summary>
    private static AircraftState Spawn(SfoGround ground, string callsign, string stand)
    {
        string type = RealStandTypes.MostCommon("KSFO", stand) ?? throw new InvalidOperationException($"no stand type for {stand}");
        AircraftState aircraft = SfoGroundHarness.SpawnParked(ground, callsign, type, stand);
        aircraft.Ground.ParkingSpot = stand;
        return aircraft;
    }
}
