using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airspace;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Speech;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// AIM 5-2-9.h.5: a SID "with a Radar Vector segment or a Radar Vector SID, will be issued using the phraseology
/// 'Maintain (altitude)'", so its IFR check-in reports "leaving (altitude), climbing to (altitude)" (AIM 5-3-1.b.2.a),
/// never "climbing via the (SID) departure" (7110.65 4-3-2.e.5). KOAK NIMI5 (legs CA then VM) is the worked example;
/// the leg classifier is pinned row by row over real path terminators.
/// </summary>
public class RadarVectorSidCheckInTests
{
    /// <summary>The climb-via target the fixture's TDLS-default clearance sets.</summary>
    private const int ViaTargetFt = 14000;

    /// <summary>An airport lookup that places nothing: this check-in never asks about a Class B destination.</summary>
    private static LatLon? NoAirports(string _) => null;

    /// <summary>KOAK-ish reference; the check-in only needs a position.</summary>
    private static readonly LatLon AirportPos = new(37.7212, -122.2208);

    public RadarVectorSidCheckInTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void Nimi5_UnderTdlsDefaultClimbVia_ChecksInClimbingToNotVia()
    {
        AircraftState ac = MakeOakNimi5Departure();

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, MakeScenario(), AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.NotNull(line);
        Assert.Contains($"climbing to {PhraseologyVerbalizer.CompactAltitude(ViaTargetFt)}", line.Terminal);
        Assert.Contains($"climbing to {AtcNumberParser.AltitudeToWords(ViaTargetFt)}", line.Tts);
        Assert.DoesNotContain("climbing via", line.Terminal);
        Assert.DoesNotContain("climbing via", line.Tts);
    }

    [Fact]
    public void Nimi5_UnderExplicitClimbVia_StillChecksInClimbingVia()
    {
        AircraftState ac = MakeOakNimi5Departure();
        ac.Procedure.ClimbViaTopFromTdls = false;

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, MakeScenario(), AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.NotNull(line);
        Assert.Contains("climbing via", line.Terminal);
        Assert.Contains("climbing via", line.Tts);
    }

    /// <summary>
    /// The radar-vector segment of each flown leg list: a VM or FM anywhere, or a VA, VI, CA, FA, VD, CD, VR, CR, FD or
    /// FC leg last, which by being last has no fix after it (AIM 5-2-9.h.5; 7110.65 4-3-2.e.5). Empty legs carry none.
    /// </summary>
    public static TheoryData<CifpPathTerminator[], bool> RadarVectorLegRows =>
        new()
        {
            { [CifpPathTerminator.CA, CifpPathTerminator.VM], true },
            { [CifpPathTerminator.CA, CifpPathTerminator.VA], true },
            { [CifpPathTerminator.VI], true },
            { [CifpPathTerminator.CA], true },
            { [CifpPathTerminator.IF, CifpPathTerminator.TF, CifpPathTerminator.FA], true },
            { [CifpPathTerminator.TF, CifpPathTerminator.VD], true },
            { [CifpPathTerminator.TF, CifpPathTerminator.CD], true },
            { [CifpPathTerminator.TF, CifpPathTerminator.VR], true },
            { [CifpPathTerminator.TF, CifpPathTerminator.CR], true },
            { [CifpPathTerminator.TF, CifpPathTerminator.FD], true },
            { [CifpPathTerminator.TF, CifpPathTerminator.FC], true },
            { [CifpPathTerminator.CA, CifpPathTerminator.DF, CifpPathTerminator.TF], false },
            { [CifpPathTerminator.TF, CifpPathTerminator.TF, CifpPathTerminator.FM], true },
            { [CifpPathTerminator.VM, CifpPathTerminator.CF, CifpPathTerminator.TF], true },
            { [CifpPathTerminator.IF, CifpPathTerminator.TF, CifpPathTerminator.TF], false },
            { [], false },
        };

    [Theory]
    [MemberData(nameof(RadarVectorLegRows))]
    public void HasRadarVectorSegment_ClassifiesTheFlownLegs(CifpPathTerminator[] terminators, bool expected)
    {
        List<CifpLeg> legs = [.. terminators.Select((terminator, index) => Leg(terminator, index))];

        Assert.Equal(expected, NavigationCommandHandler.HasRadarVectorSegment(legs));
    }

    /// <summary>
    /// With no runway transition identified, each runway transition is its own candidate sequence, so a vector segment
    /// ending the first one counts even though the last transition ends at a fix. No SID in the pinned data has this
    /// shape (their radar-vector SIDs carry VM/FM, caught anywhere), so the per-sequence evaluation is pinned with leg
    /// lists.
    /// </summary>
    [Fact]
    public void AnyRunwaySequenceHasRadarVectorSegment_ChecksEachTransitionNotJustTheLast()
    {
        CifpTransition vectorFirst = new("RW28B", [Leg(CifpPathTerminator.IF, 0), Leg(CifpPathTerminator.VA, 1)]);
        CifpTransition fixLast = new("RW30", [Leg(CifpPathTerminator.IF, 0), Leg(CifpPathTerminator.TF, 1)]);

        Assert.True(NavigationCommandHandler.AnyRunwaySequenceHasRadarVectorSegment([vectorFirst, fixLast], []));
        Assert.False(NavigationCommandHandler.AnyRunwaySequenceHasRadarVectorSegment([fixLast], []));
    }

    private static CifpLeg Leg(CifpPathTerminator terminator, int index) =>
        new(
            FixIdentifier: $"FIX{index}",
            PathTerminator: terminator,
            TurnDirection: null,
            Altitude: null,
            Speed: null,
            FixRole: CifpFixRole.None,
            Sequence: index + 1,
            OutboundCourse: null,
            LegDistanceNm: null,
            VerticalAngle: null
        );

    /// <summary>
    /// A KOAK NIMI5 departure as the ARTCC-supplied fragment stages it (CA then VM on each runway transition), airborne in
    /// its climb under a TDLS-default climb via with 14,000 as its target.
    /// </summary>
    private static AircraftState MakeOakNimi5Departure() =>
        new()
        {
            Callsign = "TEST1",
            AircraftType = "B738",
            Position = new LatLon(37.728, -122.218),
            TrueHeading = new TrueHeading(280.0),
            Altitude = 2000,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KOAK",
                Destination = "KSAC",
                Route = "NIMI5 OAK V6 SAC",
                Altitude = PlannedAltitude.Ifr(11000),
                FlightRules = "IFR",
            },
            Procedure = new AircraftProcedure
            {
                ActiveSidId = "NIMI5",
                DepartureRunway = "28R",
                SidViaMode = true,
                ClimbViaTargetFt = ViaTargetFt,
                ClimbViaTopFromTdls = true,
            },
        };

    private static SimScenarioState MakeScenario() =>
        new()
        {
            ScenarioId = "test",
            ScenarioName = "test",
            RngSeed = 0,
            OriginalScenarioJson = "{}",
            PrimaryAirportId = "KOAK",
            SoloTrainingMode = true,
            StudentPositionType = "APP",
        };
}
