using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// Issue #452: <c>PUSH Y TAIL S</c> off SFO gate C8 read back "face heading 208" — nose south, the opposite of tail
/// south. Y's exit node there is the taxiway's north end, whose only straight Y edge runs south; the facing must be
/// the direction along Y's line nearest the hint, the line extended past the end included.
/// </summary>
public class PushTaxiwayTailFacingTests
{
    public PushTaxiwayTailFacingTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData("PUSH Y TAIL S", 0.0)]
    [InlineData("PUSH Y FACE N", 0.0)]
    public void PushOntoY_FromC8_FacesTheWayTheHintSays(string command, double hintMagneticDeg)
    {
        AirportGroundLayout? layout = new TestAirportGroundData().GetLayout("SFO");
        if (layout is null)
        {
            return;
        }

        (CommandResult result, AircraftState ac) = PushFromC8(layout, command);

        Assert.True(result.Success, $"{command} failed: {result.Message}");
        List<TugMove> moves = [.. ac.Phases!.Phases.OfType<PushbackPhase>().Select(p => p.Move)];
        double facingTrue = TugKinematics
            .Simulate(new PushbackPose(ac.Position, ac.TrueHeading.Degrees), moves, AircraftFootprint.FromType(ac.AircraftType), 1.0)
            .End.NoseTrueDeg;
        double hintTrue = MagneticDeclination.MagneticToTrue(hintMagneticDeg, layout.FindParkingByName("C8")!.Position);
        double offDeg = GeoMath.AbsBearingDifference(facingTrue, hintTrue);
        Assert.True(offDeg < 90.0, $"{command} faces {facingTrue:000}, {offDeg:F0}° from the hint ({hintTrue:F0} true)");
    }

    /// <summary>
    /// <c>PUSH Y FACE S</c> off C8 has to turn the nose from 339° to south onto Y's line past its north end. LayoutInspector
    /// probe (<c>--airport SFO --distance 962 481</c>): "Distance #962 → #481: 249.3 ft (0.0410 nm) straight-line, bearing
    /// 192.2°" — gate C8 (#962, hdg 339) to Y's north end at Y/BC (#481). The best line capture swings the B739's centre
    /// past Y's centreline by more than half its 117 ft span, past Y's north end, so the planner stops it on that dead end
    /// with a faced push-pull instead (YAAT-3786, accepted by the owner): Push Straight 70 ft, Push TurnTo 137 ft, Pull
    /// ViaLine 126 ft, ending nose 209.0°.
    /// </summary>
    [Fact]
    public void PushOntoY_FromC8_FaceSouth_PlansAPushPullOntoY()
    {
        AirportGroundLayout? layout = new TestAirportGroundData().GetLayout("SFO");
        if (layout is null)
        {
            return;
        }

        (CommandResult result, AircraftState ac) = PushFromC8(layout, "PUSH Y FACE S");

        Assert.True(result.Success, $"PUSH Y FACE S off C8 was refused: {result.Message}");
        Assert.Equal("Push onto Y, face south", result.Message);
        List<TugMove> moves = [.. Assert.IsType<PhaseList>(ac.Phases).Phases.OfType<PushbackPhase>().Select(p => p.Move)];
        TugSimulation flown = TugKinematics.Simulate(
            new PushbackPose(ac.Position, ac.TrueHeading.Degrees),
            moves,
            AircraftFootprint.FromType(ac.AircraftType),
            TugMovePlanner.StepFt
        );
        (PushbackLegKind Kind, TugMoveShape Shape, double Ft)[] expected =
        [
            (PushbackLegKind.Push, TugMoveShape.Straight, 70.0),
            (PushbackLegKind.Push, TugMoveShape.TurnTo, 137.0),
            (PushbackLegKind.Pull, TugMoveShape.ViaLine, 126.0),
        ];
        Assert.Equal(expected.Select(e => (e.Kind, e.Shape)), moves.Select(m => (m.Kind, m.Shape)));
        Assert.All(expected.Zip(flown.Moves), p => Assert.InRange(p.Second.PathLengthFt, p.First.Ft - 2.0, p.First.Ft + 2.0));
        Assert.Equal(1, moves.Zip(moves.Skip(1)).Count(p => p.First.Kind != p.Second.Kind));
        Assert.InRange(TugMovePlanner.AbsDiffDeg(flown.End.NoseTrueDeg, 209.0), 0.0, 1.0);
        double fromDeadEndFt = GeoMath.DistanceNm(layout.Nodes[481].Position, flown.End.Position) * GeoMath.FeetPerNm;
        Assert.True(fromDeadEndFt <= 3.0, $"the push-pull ended {fromDeadEndFt:F1} ft from Y's dead end #481");
    }

    private static (CommandResult Result, AircraftState Aircraft) PushFromC8(AirportGroundLayout layout, string command)
    {
        GroundNode c8 = layout.FindParkingByName("C8") ?? throw new InvalidOperationException("SFO gate C8 missing");
        var ac = new AircraftState
        {
            Callsign = "DAL2414",
            AircraftType = "B739",
            Position = c8.Position,
            TrueHeading = c8.TrueHeading ?? new TrueHeading(339),
            TrueTrack = c8.TrueHeading ?? new TrueHeading(339),
            Altitude = 13,
            IndicatedAirspeed = 0,
            IsOnGround = true,
        };
        ac.Ground.Layout = layout;
        ac.Ground.ParkingSpot = "C8";
        ac.Phases = new PhaseList();
        ac.Phases.Add(new AtParkingPhase());
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        ParseResult<ParsedCommand> parsed = CommandParser.Parse(command);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        var compound = new CompoundCommand([new ParsedBlock(null, [parsed.Value!])]);
        DispatchContext ctx = TestDispatch.Context(new Random(42), validateDctFixes: false, groundLayout: layout);
        return (CommandDispatcher.DispatchCompound(compound, ac, ctx), ac);
    }
}
