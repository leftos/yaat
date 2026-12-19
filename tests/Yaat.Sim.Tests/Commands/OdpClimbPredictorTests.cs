using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// The still-air climb an obstacle departure's crossing is judged by (<see cref="OdpClimbPredictor"/>), on the real LMO 29 path
/// for the route GLL V220 NIWOT: VI heading 063, then CF on the GLL R-221 to GLL, crossing GLL at or above 17,000.
/// </summary>
public class OdpClimbPredictorTests
{
    private readonly ITestOutputHelper _output;

    public OdpClimbPredictorTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    private static AircraftState Spawn(string airport, string spawn)
    {
        (SpawnRequest? request, string? parseError) = SpawnParser.Parse(spawn);
        Assert.Null(parseError);
        Assert.NotNull(request);
        (AircraftState? ac, string? error) = AircraftGenerator.Generate(
            request,
            primaryAirportId: airport,
            existingAircraft: [],
            groundLayout: null,
            rng: new Random(42),
            new BeaconCodePool()
        );
        Assert.True(ac is not null, error);
        ac.Phases!.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        return ac;
    }

    /// <summary>The LMO 29 procedure legs for GLL V220 NIWOT, as a B738's clearance builds them, and the climb's start at the DER.</summary>
    private static (List<ProcedureLeg> Legs, OdpPredictionStart Start) Lmo29ViaV220() => PathLegs("KLMO", "I L J 29 GLL.V220.NIWOT B738", "29");

    /// <summary>The procedure legs of the runway's obstacle departure as the spawned aircraft's clearance builds them, and the start.</summary>
    private static (List<ProcedureLeg> Legs, OdpPredictionStart Start) PathLegs(string airport, string spawn, string runway)
    {
        var request = OdpRequest.From(Spawn(airport, spawn));
        var odp = new OdpDeparture(runway, null);
        OdpJudgement judged = OdpRouteResolver.Judge(request, odp);
        Assert.True(judged.Accepted is not null, judged.Refusal);
        var start = OdpPredictionStart.At(request.Airport, odp.Runway, request.DeclinationDeg);
        Assert.NotNull(start);
        return (OdpClimbPerformance.PredictedLegs(judged.Clause!, judged.Path!, odp, start, request.Airport), start);
    }

    private static double? Predict(List<ProcedureLeg> legs, OdpPredictionStart start, string type) =>
        OdpClimbPredictor.AltitudeAtCrossing(legs, start, type, AircraftCategorization.Categorize(type));

    [Fact]
    public void C172_PredictedBelowB738_OnTheSamePath()
    {
        (List<ProcedureLeg> legs, OdpPredictionStart start) = Lmo29ViaV220();

        double? c172 = Predict(legs, start, "C172");
        double? b738 = Predict(legs, start, "B738");

        _output.WriteLine($"C172 {c172:F0} ft, B738 {b738:F0} ft at GLL");
        Assert.NotNull(c172);
        Assert.NotNull(b738);
        Assert.True(c172 < 17000, $"C172 at {c172:F0}");
        Assert.True(b738 >= 17000, $"B738 at {b738:F0}");
    }

    /// <summary>
    /// No committed obstacle departure flies a VM or FM leg before a crossing (the crossings follow VI, CA, CI, DF and CF legs), so
    /// the real LMO 29 path's first leg, the VI heading 063, is flown here as a VM on the same heading: the climb to GLL is then
    /// not predictable, where the real path's is.
    /// </summary>
    [Fact]
    public void VmBeforeTheFix_IsNotPredicted()
    {
        (List<ProcedureLeg> legs, OdpPredictionStart start) = Lmo29ViaV220();
        Assert.Equal(ProcedureLegType.HeadingToIntercept, legs[0].Type);
        List<ProcedureLeg> vm =
        [
            new ProcedureLeg(legs[0]) { Type = ProcedureLegType.HeadingToManual, TerminatesOnNextLegIntercept = false },
            .. legs.Skip(1),
        ];

        Assert.NotNull(Predict(legs, start, "C172"));
        Assert.Null(Predict(vm, start, "C172"));
    }

    /// <summary>
    /// LMO 29 via V4 (KLMO, field 5,055 ft): up to the turn height the C172 flies the takeoff's commanded rate, its initial climb
    /// rate capped at 1.15 times its rate at its altitude (about 550 fpm against its 479 fpm profile rate there), as the flown
    /// takeoff does. It reaches the turn height sooner, so it turns sooner onto a shorter track: the profile rate alone predicted
    /// 12,039.6 ft at the crossing, the commanded takeoff segment predicts 12,035.1.
    /// </summary>
    [Fact]
    public void C172_Lmo29ViaV4_TakeoffSegmentAtCommandedRate()
    {
        (List<ProcedureLeg> legs, OdpPredictionStart start) = PathLegs("KLMO", "I S P 29 GLL.V4.HOYTT C172", "29");

        double? c172 = Predict(legs, start, "C172");

        _output.WriteLine($"C172 at GLL: {c172:F1} ft");
        Assert.NotNull(c172);
        Assert.Equal(12035.1, c172.Value, 0.5);
    }

    /// <summary>
    /// SMX 12 publishes a climbing left turn direct GLJ before the crossing at MQO: from the runway heading (about 130 true) to GLJ,
    /// northwest of the field, the left turn is the long way, within 270 degrees, so the sim flies it left (SMX 2's left turn to
    /// GLJ is the shorter way, so it cannot tell the two apart). The prediction flies it left too,
    /// and the longer track puts a B738 higher at MQO than the shorter right turn would (a C172 is at its ceiling there either way).
    /// </summary>
    [Fact]
    public void Smx12_PublishedLeftTurnToGlj_IsFlownTheLongWay()
    {
        (List<ProcedureLeg> legs, OdpPredictionStart start) = PathLegs("KSMX", "I L J 12 MQO.V27.AVILA B738", "12");
        Assert.Equal(ProcedureLegType.DirectToFix, legs[0].Type);
        Assert.Equal("GLJ", legs[0].FixName);
        Assert.Equal(TurnDirection.Left, legs[0].Turn);
        List<ProcedureLeg> shorterWay = [new ProcedureLeg(legs[0]) { Turn = null }, .. legs.Skip(1)];

        double? published = Predict(legs, start, "B738");
        double? shorter = Predict(shorterWay, start, "B738");

        _output.WriteLine($"B738 at MQO: {published:F0} ft turning left, {shorter:F0} ft the shorter way");
        Assert.NotNull(published);
        Assert.NotNull(shorter);
        Assert.True(published > shorter, $"left {published:F0}, shorter {shorter:F0}");
    }
}
