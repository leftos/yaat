using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airspace;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Situation;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// M10.1.2: airborne-spawn check-ins. Covers <see cref="PilotResponder.BuildAirborneCheckIn"/>
/// template branches (IFR Approach/Center/Tower; VFR inbound/transit/no-dest at
/// Tower/Approach/Center), gates on <see cref="SimScenarioState.StudentPositionType"/>
/// and <see cref="AircraftState.HasMadeInitialContact"/>, and the
/// <see cref="PilotProactive.TickAirborneCheckIn"/> driver's idempotency.
/// </summary>
public class M102AirborneCheckInTests
{
    /// <summary>An airport lookup that places nothing: these check-ins never ask about a Class B destination.</summary>
    private static LatLon? NoAirports(string _) => null;

    /// <summary>N123AB as the pilot speaks it.</summary>
    private const string N123AB = "november one two three alpha bravo";

    public M102AirborneCheckInTests()
    {
        TestVnasData.EnsureInitialized();
    }

    // KOAK-ish reference; tests use ProjectPoint to place aircraft at exact bearings/distances.
    private static readonly LatLon AirportPos = new(37.7212, -122.2208);

    /// <summary>The destination as the VFR check-in names it ("request flight following to ...").</summary>
    private static string Spoken(string airport) => PhraseologyVerbalizer.SpellAirportName(airport);

    private static AircraftState MakeAircraft(
        string callsign = "AAL123",
        bool isVfr = false,
        string destination = "",
        double altitude = 6000,
        double bearingFromAirport = 180,
        double distanceNm = 5,
        double headingDeg = 0,
        string? destinationRunway = null
    )
    {
        LatLon pos = GeoMath.ProjectPoint(AirportPos, new TrueHeading(bearingFromAirport), distanceNm);
        var aircraft = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
            Position = pos,
            TrueHeading = new TrueHeading(headingDeg),
            Altitude = altitude,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan { FlightRules = isVfr ? "VFR" : "IFR", Destination = destination },
            Procedure = new AircraftProcedure(),
        };
        aircraft.Procedure.SetDestinationRunway(destinationRunway, fromStar: false);
        return aircraft;
    }

    private static SimScenarioState MakeScenario(string? positionType, bool soloMode = true, string? primaryAirport = "KOAK") =>
        new()
        {
            ScenarioId = "test",
            ScenarioName = "test",
            RngSeed = 0,
            OriginalScenarioJson = "{}",
            PrimaryAirportId = primaryAirport,
            SoloTrainingMode = soloMode,
            StudentPositionType = positionType,
        };

    private static string PilotLineAt(AircraftState ac, int index) => ac.PendingPilotTransmissions[index].Text;

    private static SimScenarioState MakeScenarioWithStudentRadioName(string positionType, string callsign, string radioName)
    {
        SimScenarioState scenario = MakeScenario(positionType);
        scenario.StudentPosition = TrackOwner.CreateStars(callsign, "OAK", 3, "O");
        scenario.ArtccConfig = new ArtccConfigRoot
        {
            Id = "ZOA",
            Facility = new FacilityConfig
            {
                Id = "ZOA",
                Type = "Artcc",
                Name = "Oakland",
                ChildFacilities =
                [
                    new FacilityConfig
                    {
                        Id = "OAK",
                        Type = "Atct",
                        Name = "Oakland",
                        Positions =
                        [
                            new PositionConfig
                            {
                                Id = "oak-twr",
                                Callsign = callsign,
                                RadioName = radioName,
                            },
                            // A real towered field publishes an ATIS — include it so the
                            // "with information" clause is not suppressed.
                            new PositionConfig
                            {
                                Id = "oak-atis",
                                Name = "ATIS",
                                RadioName = "ATIS",
                            },
                        ],
                    },
                ],
            },
        };
        return scenario;
    }

    // ─────────────────────────────────────────────────────────────────────
    // PilotResponder.BuildAirborneCheckIn — IFR
    // ─────────────────────────────────────────────────────────────────────

    [Fact]
    public void Ifr_Approach_SubFL180_LevelAltitudeForm()
    {
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 6000);
        SimScenarioState sc = MakeScenario("APP");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Equal("approach, american one twenty three, level six thousand, with information Alpha.", line!.Tts);
    }

    [Fact]
    public void Ifr_Approach_HeavyAircraft_AppendsHeavyToTerminalAndTts()
    {
        // AIM 4-2-4.a.5: a heavy aircraft identifies itself with "heavy" after the call sign,
        // in both the spoken (TTS) and the terminal SAY echo (the airborne check-in is the one
        // path that carries the callsign inline in the terminal text).
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 6000);
        ac.AircraftType = "B763"; // CWT C -> Heavy
        SimScenarioState sc = MakeScenario("APP");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.NotNull(line);
        Assert.Equal("approach, american one twenty three heavy, level six thousand, with information Alpha.", line!.Tts);
        Assert.Contains("AAL123 heavy", line.Terminal);
    }

    [Fact]
    public void Ifr_Approach_FL180Plus_FlightLevelForm()
    {
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 23000);
        SimScenarioState sc = MakeScenario("APP");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Equal("approach, american one twenty three, flight level two three zero, with information Alpha.", line!.Tts);
    }

    [Fact]
    public void Ifr_Center_FL180Plus_FlightLevelOnly_NoAtisSuffix()
    {
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 24000);
        SimScenarioState sc = MakeScenario("CTR");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Equal("center, american one twenty three, flight level two four zero.", line!.Tts);
    }

    [Fact]
    public void Ifr_Center_SubFL180_LevelAltitudeForm_WithAtis()
    {
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 12000);
        SimScenarioState sc = MakeScenario("CTR");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Equal("center, american one twenty three, level one two thousand, with information Alpha.", line!.Tts);
    }

    [Fact]
    public void Ifr_Tower_DirectToTower_WithDestinationRunway()
    {
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 2500, destinationRunway: "28R");
        SimScenarioState sc = MakeScenario("TWR");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Equal("tower, american one twenty three, runway two eight right, with information Alpha.", line!.Tts);
    }

    [Fact]
    public void Ifr_Tower_NoDestinationRunway_DropsRunwayClause()
    {
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 2500);
        SimScenarioState sc = MakeScenario("TWR");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Equal("tower, american one twenty three, with information Alpha.", line!.Tts);
    }

    [Fact]
    public void Ifr_Tower_UsesStudentPositionRadioName()
    {
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 2500, destinationRunway: "28R");
        SimScenarioState sc = MakeScenarioWithStudentRadioName("TWR", "OAK_TWR", "Oakland Tower");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Equal("Oakland Tower, american one twenty three, runway two eight right, with information Alpha.", line!.Tts);
    }

    // ─────────────────────────────────────────────────────────────────────
    // IFR vertical-state verb: descend-via / climb-via / climbing / descending.
    // AIM 5-3-1.b.2.a (level / leaving X climbing|descending Y), 5-4-1.a.2(b) (STAR),
    // 5-2-9.h.7 (SID). Altitude rounds to the nearest 100 ft; FL form ≥ FL180.
    // ─────────────────────────────────────────────────────────────────────

    [Fact]
    public void Ifr_Approach_DescendingViaStar_RoundsToFlightLevel_NamesArrival()
    {
        // Repro of the bundle bug: 25,264 ft descending via RAZRR5 was reported "level 25331".
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 25264);
        ac.Procedure.StarViaMode = true;
        ac.Procedure.ActiveStarId = "RAZRR5";
        ac.Targets.TargetAltitude = 20000;
        SimScenarioState sc = MakeScenario("APP");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        (string? procTerm, string? procTts) = PhraseologyVerbalizer.ProcedureName("RAZRR5");
        Assert.Equal(
            $"approach, american one twenty three, leaving flight level two five three, descending via the {procTts} arrival, with information Alpha.",
            line!.Tts
        );
        Assert.Equal($"approach, AAL123, leaving FL253, descending via the {procTerm} arrival, with information Alpha.", line.Terminal);
    }

    [Fact]
    public void Ifr_Approach_ClimbingViaSid_IsDeparture_DropsAtis()
    {
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 2000);
        ac.Procedure.SidViaMode = true;
        ac.Procedure.ActiveSidId = "LAURA2";
        // The via form speaks only while a climb via is in force (AIM 5-2-9.h.7): LAURA2's charted top.
        ac.Procedure.ClimbViaTargetFt = 14000;
        ac.Targets.TargetAltitude = 14000;
        SimScenarioState sc = MakeScenario("APP");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        (string _, string? procTts) = PhraseologyVerbalizer.ProcedureName("LAURA2");
        Assert.Equal($"approach, american one twenty three, leaving two thousand, climbing via the {procTts} departure.", line!.Tts);
    }

    [Fact]
    public void Ifr_Approach_PlainClimbing_WithAssigned_LeavingClimbing_DropsAtis()
    {
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 8000);
        ac.Targets.AssignedAltitude = 14000;
        SimScenarioState sc = MakeScenario("APP");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Equal("approach, american one twenty three, leaving eight thousand, climbing to one four thousand.", line!.Tts);
    }

    [Fact]
    public void Ifr_Approach_PlainDescending_WithAssigned_LeavingDescending_KeepsAtis()
    {
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 15000);
        ac.Targets.AssignedAltitude = 9000;
        SimScenarioState sc = MakeScenario("APP");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Equal(
            "approach, american one twenty three, leaving one five thousand, descending to nine thousand, with information Alpha.",
            line!.Tts
        );
    }

    [Fact]
    public void Ifr_Approach_Descending_AssignedUnknown_OmitsTargetAltitude()
    {
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 15000);
        ac.Targets.TargetAltitude = 9000; // direction only; no discrete assigned altitude
        SimScenarioState sc = MakeScenario("APP");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Equal("approach, american one twenty three, leaving one five thousand, descending, with information Alpha.", line!.Tts);
    }

    [Fact]
    public void Ifr_Approach_Level_TerminalIncludesCallsign()
    {
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 6000);
        SimScenarioState sc = MakeScenario("APP");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Equal("approach, AAL123, level 6000, with information Alpha.", line!.Terminal);
    }

    [Theory]
    [InlineData("ZZZZZ5", "ZZZZZ5", "zzzzz five")]
    [InlineData("ZZZZZ12", "ZZZZZ12", "zzzzz twelve")]
    public void ProcedureName_SplitsTrailingVersionDigits(string id, string expectedTerm, string expectedTts)
    {
        (string? term, string? tts) = PhraseologyVerbalizer.ProcedureName(id);
        Assert.Equal(expectedTerm, term);
        Assert.Equal(expectedTts, tts);
    }

    // ─────────────────────────────────────────────────────────────────────
    // PilotResponder.BuildAirborneCheckIn — VFR
    // ─────────────────────────────────────────────────────────────────────

    [Fact]
    public void Vfr_Tower_DestinationMatchesPrimary_InboundForLanding()
    {
        AircraftState ac = MakeAircraft("N123AB", isVfr: true, altitude: 2000, destination: "KOAK", bearingFromAirport: 180, distanceNm: 5);
        SimScenarioState sc = MakeScenario("TWR", primaryAirport: "KOAK");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Equal(
            "tower, november one two three alpha bravo, boeing, five miles south at two thousand, inbound for landing, with information Alpha.",
            line!.Tts
        );
        Assert.Equal("tower, N123AB, B738, 5 miles south at 2000, inbound for landing, with information Alpha.", line.Terminal);
    }

    [Fact]
    public void Vfr_Tower_DestinationIsKPrefixedPrimary_InboundForLanding()
    {
        // Issue #154 #4: scenario JSON often files destination as the full ICAO (KOAK)
        // while PrimaryAirportId is the bare FAA id (OAK). A naïve case-insensitive
        // Equals would mismatch and route through the transit phrasing.
        TestVnasData.EnsureInitialized();
        using IDisposable _ = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);

        AircraftState ac = MakeAircraft("N123AB", isVfr: true, altitude: 2000, destination: "KOAK", bearingFromAirport: 180, distanceNm: 5);
        SimScenarioState sc = MakeScenario("TWR", primaryAirport: "OAK");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Equal(
            "tower, november one two three alpha bravo, boeing, five miles south at two thousand, inbound for landing, with information Alpha.",
            line!.Tts
        );
    }

    [Fact]
    public void Vfr_Tower_DestinationDifferent_RequestTransitionToDestination()
    {
        AircraftState ac = MakeAircraft("N123AB", isVfr: true, altitude: 2500, destination: "KSQL", bearingFromAirport: 90, distanceNm: 8);
        SimScenarioState sc = MakeScenario("TWR", primaryAirport: "KOAK");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Equal(
            $"tower, {N123AB}, boeing, eight miles east at two thousand five hundred, request transition northbound to {Spoken("KSQL")}.",
            line!.Tts
        );
        Assert.Equal($"tower, N123AB, B738, 8 miles east at 2500, request transition northbound to {Spoken("KSQL")}.", line.Terminal);
    }

    [Fact]
    public void Vfr_Tower_NoDestination_HeadingSouthbound_RequestTransition()
    {
        AircraftState ac = MakeAircraft(
            "N123AB",
            isVfr: true,
            altitude: 1500,
            destination: "",
            bearingFromAirport: 0,
            distanceNm: 4,
            headingDeg: 180
        );
        SimScenarioState sc = MakeScenario("TWR", primaryAirport: "KOAK");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Equal($"tower, {N123AB}, boeing, four miles north at one thousand five hundred, request transition southbound.", line!.Tts);
    }

    [Fact]
    public void Vfr_Approach_DestinationMatchesPrimary_RequestLanding()
    {
        AircraftState ac = MakeAircraft("N123AB", isVfr: true, altitude: 3000, destination: "KOAK", bearingFromAirport: 270, distanceNm: 10);
        SimScenarioState sc = MakeScenario("APP", primaryAirport: "KOAK");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Equal(
            "approach, november one two three alpha bravo, boeing, one zero miles west at three thousand, request landing, with information Alpha.",
            line!.Tts
        );
    }

    [Fact]
    public void Vfr_Approach_DestinationDifferent_NoBravoAhead_RequestFlightFollowingToDestination()
    {
        AircraftState ac = MakeAircraft("N123AB", isVfr: true, altitude: 3500, destination: "KSFO", bearingFromAirport: 45, distanceNm: 7);
        SimScenarioState sc = MakeScenario("APP", primaryAirport: "KOAK");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Equal(
            $"approach, {N123AB}, boeing, seven miles northeast of {Spoken("KOAK")} at three thousand five hundred, "
                + $"request flight following to {Spoken("KSFO")}.",
            line!.Tts
        );
    }

    [Fact]
    public void Vfr_Approach_NoDestination_HeadingNorthbound_RequestFlightFollowing()
    {
        if (TestVnasData.NavigationDb is null)
        {
            return;
        }
        using IDisposable _ = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb);
        AircraftState ac = MakeAircraft(
            "N123AB",
            isVfr: true,
            altitude: 4500,
            destination: "",
            bearingFromAirport: 135,
            distanceNm: 6,
            headingDeg: 0
        );
        SimScenarioState sc = MakeScenario("APP", primaryAirport: "KOAK");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Equal(
            $"approach, {N123AB}, boeing, six miles southeast of Oakland Airport at four thousand five hundred, "
                + "request flight following, VFR northbound.",
            line!.Tts
        );
    }

    [Fact]
    public void Vfr_Center_DestinationDifferent_RequestFlightFollowing_AirportSpelled()
    {
        if (TestVnasData.NavigationDb is null)
        {
            return;
        }
        using IDisposable _ = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb);
        AircraftState ac = MakeAircraft("N123AB", isVfr: true, altitude: 8500, destination: "KLAX", bearingFromAirport: 0, distanceNm: 15);
        SimScenarioState sc = MakeScenario("CTR", primaryAirport: "KOAK");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Equal(
            $"center, {N123AB}, boeing at eight thousand five hundred, one five miles north of Oakland Airport, "
                + $"request flight following to {Spoken("KLAX")}.",
            line!.Tts
        );
        Assert.Equal(
            $"center, N123AB, B738 at 8500, 15 miles north of Oakland Airport, request flight following to {Spoken("KLAX")}.",
            line.Terminal
        );
    }

    [Fact]
    public void Vfr_Center_NoDestination_HeadingEastbound_RequestFlightFollowing()
    {
        if (TestVnasData.NavigationDb is null)
        {
            return;
        }
        using IDisposable _ = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb);
        AircraftState ac = MakeAircraft(
            "N123AB",
            isVfr: true,
            altitude: 7500,
            destination: "",
            bearingFromAirport: 225,
            distanceNm: 12,
            headingDeg: 90
        );
        SimScenarioState sc = MakeScenario("CTR", primaryAirport: "KOAK");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Equal(
            $"center, {N123AB}, boeing at seven thousand five hundred, one two miles southwest of Oakland Airport, "
                + "request flight following, VFR eastbound.",
            line!.Tts
        );
    }

    // ─────────────────────────────────────────────────────────────────────
    // Sub-100 ft altitude — AtcNumberParser.AltitudeToWords returns "".
    // Format strings must drop the "at {altitudeWords}" / "level {altitudeWords}"
    // clause rather than emit a dangling "at , " or "level , ".
    // ─────────────────────────────────────────────────────────────────────

    [Fact]
    public void Vfr_Tower_DestinationDifferent_LowAltitude_OmitsAtAltitudeClause()
    {
        AircraftState ac = MakeAircraft("N123AB", isVfr: true, altitude: 50, destination: "KSQL", bearingFromAirport: 90, distanceNm: 1);
        SimScenarioState sc = MakeScenario("TWR", primaryAirport: "KOAK");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Equal($"tower, {N123AB}, boeing, one mile east, request transition northbound to {Spoken("KSQL")}.", line!.Tts);
    }

    // ─────────────────────────────────────────────────────────────────────
    // Assigned heading and speed on initial contact: AIM 4-4-12.l has the
    // pilot state an ATC-assigned speed ("level one two thousand, assigned
    // two five zero knots"); a vector gets the same courtesy ("heading two
    // seven zero"). The clause follows the altitude (or runway) clause and
    // precedes the ATIS suffix, heading first when both stand.
    // ─────────────────────────────────────────────────────────────────────

    [Fact]
    public void Ifr_Approach_AssignedSpeed_StatesIt()
    {
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 12000);
        ac.Targets.AssignedSpeed = 250;
        ac.Targets.HasExplicitSpeedCommand = true;
        SimScenarioState sc = MakeScenario("APP");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Contains("level one two thousand, assigned two five zero knots", line!.Tts);
        Assert.Contains("level 12000, assigned 250 knots", line.Terminal);
    }

    [Fact]
    public void Ifr_Approach_AssignedHeading_StatesIt()
    {
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 12000);
        ac.Targets.AssignedMagneticHeading = new MagneticHeading(270);
        SimScenarioState sc = MakeScenario("APP");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Contains("heading two seven zero", line!.Tts);
        Assert.Contains("heading 270", line.Terminal);
        Assert.True(
            line.Tts.IndexOf("level one two thousand", StringComparison.Ordinal)
                < line.Tts.IndexOf("heading two seven zero", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void Ifr_Approach_HeadingAndSpeed_HeadingFirst()
    {
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 12000);
        ac.Targets.AssignedMagneticHeading = new MagneticHeading(270);
        ac.Targets.AssignedSpeed = 250;
        ac.Targets.HasExplicitSpeedCommand = true;
        SimScenarioState sc = MakeScenario("APP");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Contains("heading two seven zero, assigned two five zero knots", line!.Tts);
        Assert.Contains("heading 270, assigned 250 knots", line.Terminal);
    }

    [Fact]
    public void Ifr_Approach_SpeedFloor_SaysOrGreater()
    {
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 12000);
        ac.Targets.AssignedSpeed = 210;
        ac.Targets.SpeedFloor = 210;
        ac.Targets.HasExplicitSpeedCommand = true;
        SimScenarioState sc = MakeScenario("APP");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Contains("assigned two one zero knots or greater", line!.Tts);
        Assert.Contains("assigned 210 knots or greater", line.Terminal);
    }

    [Fact]
    public void Ifr_Approach_SpeedCeiling_SaysOrLess()
    {
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 12000);
        ac.Targets.AssignedSpeed = 250;
        ac.Targets.SpeedCeiling = 250;
        ac.Targets.HasExplicitSpeedCommand = true;
        SimScenarioState sc = MakeScenario("APP");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Contains("assigned two five zero knots or less", line!.Tts);
        Assert.Contains("assigned 250 knots or less", line.Terminal);
    }

    [Fact]
    public void Ifr_Center_AssignedMach_StatesMach()
    {
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 35000);
        ac.Targets.TargetMach = 0.78;
        ac.Targets.HasExplicitSpeedCommand = true;
        SimScenarioState sc = MakeScenario("CTR");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Equal("center, american one twenty three, flight level three five zero, assigned Mach point seven eight.", line!.Tts);
        Assert.Equal("center, AAL123, FL350, assigned Mach .78.", line.Terminal);
    }

    [Fact]
    public void Ifr_Center_SpeedMaxHeld_StatesMaximumForwardSpeed()
    {
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 35000);
        ac.Targets.SpeedMaxHeld = true;
        ac.Targets.HasExplicitSpeedCommand = true;
        SimScenarioState sc = MakeScenario("CTR");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Contains("assigned maximum forward speed", line!.Tts);
        Assert.Contains("assigned maximum forward speed", line.Terminal);
    }

    [Fact]
    public void Ifr_Approach_PresetSpeed_NotControllerIssued_StillStated()
    {
        // A scenario-preset speed and a previous controller's both count: the assignment
        // stands in Targets whatever put it there.
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 12000);
        ac.Targets.AssignedSpeed = 250;
        ac.Targets.HasExplicitSpeedCommand = true;
        ac.Targets.SpeedCommandIsControllerIssued = false;
        SimScenarioState sc = MakeScenario("APP");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Contains("assigned two five zero knots", line!.Tts);
    }

    [Fact]
    public void Ifr_Approach_NoExplicitSpeed_NoSpeedClause()
    {
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 12000);
        ac.Targets.AssignedSpeed = 250;
        SimScenarioState sc = MakeScenario("APP");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.DoesNotContain("assigned", line!.Tts);
        Assert.DoesNotContain("assigned", line.Terminal);
    }

    [Fact]
    public void Ifr_Tower_AssignedHeading_StatesItAfterRunway()
    {
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 2500, destinationRunway: "28R");
        ac.Targets.AssignedMagneticHeading = new MagneticHeading(270);
        SimScenarioState sc = MakeScenario("TWR");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Contains("runway two eight right, heading two seven zero, with information Alpha", line!.Tts);
        Assert.Contains("runway 28R, heading 270, with information Alpha", line.Terminal);
    }

    [Fact]
    public void Vfr_Approach_AssignedHeading_StatesIt()
    {
        AircraftState ac = MakeAircraft("N123AB", isVfr: true, altitude: 3000, destination: "KOAK", bearingFromAirport: 270, distanceNm: 10);
        ac.Targets.AssignedMagneticHeading = new MagneticHeading(270);
        SimScenarioState sc = MakeScenario("APP", primaryAirport: "KOAK");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Contains("heading two seven zero, request landing", line!.Tts);
        Assert.Contains("heading 270, request landing", line.Terminal);
    }

    [Fact]
    public void Vfr_Center_AssignedHeading_StatesIt()
    {
        AircraftState ac = MakeAircraft("N123AB", isVfr: true, altitude: 8500, destination: "KLAX", bearingFromAirport: 0, distanceNm: 15);
        ac.Targets.AssignedMagneticHeading = new MagneticHeading(90);
        SimScenarioState sc = MakeScenario("CTR", primaryAirport: "KOAK");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Contains("heading zero nine zero", line!.Tts);
        Assert.Contains("heading 090", line.Terminal);
        Assert.True(
            line.Tts.IndexOf("heading zero nine zero", StringComparison.Ordinal)
                < line.Tts.IndexOf("request flight following", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void Vfr_Tower_NoDestination_AssignedHeading_StatesIt()
    {
        AircraftState ac = MakeAircraft(
            "N123AB",
            isVfr: true,
            altitude: 1500,
            destination: "",
            bearingFromAirport: 0,
            distanceNm: 4,
            headingDeg: 180
        );
        ac.Targets.AssignedMagneticHeading = new MagneticHeading(270);
        SimScenarioState sc = MakeScenario("TWR", primaryAirport: "KOAK");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.EndsWith("four miles north at one thousand five hundred, heading two seven zero, request transition southbound.", line!.Tts);
        Assert.EndsWith("4 miles north at 1500, heading 270, request transition southbound.", line.Terminal);
    }

    [Fact]
    public void Ifr_Approach_AssignedSpeed_BeforeAtis()
    {
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 12000);
        ac.Targets.AssignedSpeed = 250;
        ac.Targets.HasExplicitSpeedCommand = true;
        SimScenarioState sc = MakeScenario("APP");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Contains("assigned two five zero knots", line!.Tts);
        Assert.True(
            line.Tts.IndexOf("assigned two five zero knots", StringComparison.Ordinal) < line.Tts.IndexOf("information", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void Vfr_Tower_NoDestination_LowAltitude_OmitsAtAltitudeClause()
    {
        AircraftState ac = MakeAircraft("N123AB", isVfr: true, altitude: 50, destination: "", bearingFromAirport: 0, distanceNm: 1, headingDeg: 180);
        SimScenarioState sc = MakeScenario("TWR", primaryAirport: "KOAK");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Equal($"tower, {N123AB}, boeing, one mile north, request transition southbound.", line!.Tts);
    }

    [Fact]
    public void Vfr_Center_DestinationDifferent_LowAltitude_OmitsAtAltitudeClause()
    {
        if (TestVnasData.NavigationDb is null)
        {
            return;
        }
        using IDisposable _ = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb);
        AircraftState ac = MakeAircraft("N123AB", isVfr: true, altitude: 50, destination: "KLAX", bearingFromAirport: 0, distanceNm: 15);
        SimScenarioState sc = MakeScenario("CTR", primaryAirport: "KOAK");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Equal($"center, {N123AB}, boeing, one five miles north of Oakland Airport, request flight following to {Spoken("KLAX")}.", line!.Tts);
    }

    [Fact]
    public void Ifr_Approach_LowAltitude_OmitsLevelAltitudeClause()
    {
        AircraftState ac = MakeAircraft("AAL123", isVfr: false, altitude: 50);
        SimScenarioState sc = MakeScenario("APP");

        PilotSpeechText? line = PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports);

        Assert.Equal("approach, american one twenty three, with information Alpha.", line!.Tts);
    }

    // ─────────────────────────────────────────────────────────────────────
    // BuildAirborneCheckIn — skip / fall-through cases
    // ─────────────────────────────────────────────────────────────────────

    [Fact]
    public void Skip_StudentPositionTypeIsGround()
    {
        AircraftState ac = MakeAircraft();
        SimScenarioState sc = MakeScenario("GND");

        Assert.Null(PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports));
    }

    [Fact]
    public void Skip_StudentPositionTypeIsNull()
    {
        AircraftState ac = MakeAircraft();
        SimScenarioState sc = MakeScenario(null);

        Assert.Null(PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports));
    }

    [Fact]
    public void Skip_StudentPositionTypeUnknown()
    {
        AircraftState ac = MakeAircraft();
        SimScenarioState sc = MakeScenario("FSS");

        Assert.Null(PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports));
    }

    // ─────────────────────────────────────────────────────────────────────
    // Direction quantizer unit tests
    // ─────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(0, "north")]
    [InlineData(22.4, "north")]
    [InlineData(22.6, "northeast")]
    [InlineData(45, "northeast")]
    [InlineData(67.4, "northeast")]
    [InlineData(67.6, "east")]
    [InlineData(90, "east")]
    [InlineData(135, "southeast")]
    [InlineData(180, "south")]
    [InlineData(225, "southwest")]
    [InlineData(270, "west")]
    [InlineData(315, "northwest")]
    [InlineData(337.4, "northwest")]
    [InlineData(337.6, "north")]
    [InlineData(359.9, "north")]
    [InlineData(360, "north")]
    public void BearingToCardinal8_QuantizesCorrectly(double bearingDeg, string expected) =>
        Assert.Equal(expected, PilotResponder.BearingToCardinal8(bearingDeg));

    [Theory]
    [InlineData(0, CompassPoint.North)]
    [InlineData(44.9, CompassPoint.North)]
    [InlineData(45.1, CompassPoint.East)]
    [InlineData(90, CompassPoint.East)]
    [InlineData(134.9, CompassPoint.East)]
    [InlineData(135.1, CompassPoint.South)]
    [InlineData(180, CompassPoint.South)]
    [InlineData(224.9, CompassPoint.South)]
    [InlineData(225.1, CompassPoint.West)]
    [InlineData(270, CompassPoint.West)]
    [InlineData(314.9, CompassPoint.West)]
    [InlineData(315.1, CompassPoint.North)]
    [InlineData(359.9, CompassPoint.North)]
    public void HeadingToBoundCardinal_QuantizesCorrectly(double headingDeg, CompassPoint expected) =>
        Assert.Equal(expected, PilotResponder.HeadingToBoundCardinal(headingDeg));

    // ─────────────────────────────────────────────────────────────────────
    // PilotProactive.TickAirborneCheckIn — gate / idempotency tests
    // ─────────────────────────────────────────────────────────────────────

    private static Func<string, LatLon?> AirportLookup(string airportId, LatLon pos) => id => id == airportId ? pos : null;

    [Fact]
    public void TickAirborneCheckIn_FiresOnceAndSetsHasMadeInitialContact()
    {
        AircraftState ac = MakeAircraft("AAL123", altitude: 6000);
        SimScenarioState sc = MakeScenario("APP", primaryAirport: "KOAK");

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));

        Assert.Single(ac.PendingPilotTransmissions);
        Assert.Contains("approach", PilotLineAt(ac, 0));
        Assert.True(ac.HasMadeInitialContact);
    }

    [Fact]
    public void TickAirborneCheckIn_DoesNotRefireOnSubsequentTicks()
    {
        AircraftState ac = MakeAircraft("AAL123", altitude: 6000);
        SimScenarioState sc = MakeScenario("APP", primaryAirport: "KOAK");
        Func<string, LatLon?> lookup = AirportLookup("KOAK", AirportPos);

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, lookup);
        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, lookup);
        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, lookup);

        Assert.Single(ac.PendingPilotTransmissions);
    }

    [Fact]
    public void TickAirborneCheckIn_OnGround_DoesNotFire()
    {
        AircraftState ac = MakeAircraft();
        ac.IsOnGround = true;
        SimScenarioState sc = MakeScenario("APP", primaryAirport: "KOAK");

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));

        Assert.Empty(ac.PendingPilotTransmissions);
        Assert.False(ac.HasMadeInitialContact);
    }

    [Fact]
    public void TickAirborneCheckIn_HasMadeInitialContact_DoesNotFire()
    {
        AircraftState ac = MakeAircraft();
        ac.HasMadeInitialContact = true;
        SimScenarioState sc = MakeScenario("APP", primaryAirport: "KOAK");

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));

        Assert.Empty(ac.PendingPilotTransmissions);
    }

    [Fact]
    public void TickAirborneCheckIn_StudentPositionTypeGround_DoesNotFire()
    {
        AircraftState ac = MakeAircraft();
        SimScenarioState sc = MakeScenario("GND", primaryAirport: "KOAK");

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));

        Assert.Empty(ac.PendingPilotTransmissions);
        Assert.False(ac.HasMadeInitialContact);
    }

    [Fact]
    public void TickAirborneCheckIn_StudentPositionTypeNull_DoesNotFire()
    {
        AircraftState ac = MakeAircraft();
        SimScenarioState sc = MakeScenario(null, primaryAirport: "KOAK");

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));

        Assert.Empty(ac.PendingPilotTransmissions);
    }

    [Fact]
    public void TickAirborneCheckIn_SoloModeOff_DoesNotFire()
    {
        AircraftState ac = MakeAircraft();
        SimScenarioState sc = MakeScenario("APP", soloMode: false, primaryAirport: "KOAK");

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));

        Assert.Empty(ac.PendingPilotTransmissions);
    }

    [Fact]
    public void TickAirborneCheckIn_AirportLookupReturnsNull_DoesNotFire()
    {
        AircraftState ac = MakeAircraft();
        SimScenarioState sc = MakeScenario("APP", primaryAirport: "KOAK");

        // Lookup returns null for unknown airport — VFR template needs the airport position,
        // and IFR Approach/Center don't strictly need it but the gate is uniform: no airport,
        // no fire.
        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, _ => null);

        Assert.Empty(ac.PendingPilotTransmissions);
        Assert.False(ac.HasMadeInitialContact);
    }

    [Fact]
    public void TickAirborneCheckIn_ApproachStudent_WaitsForAcceptedHandoff()
    {
        var student = TrackOwner.CreateStars("NCT_APP", "NCT", 4, "A");
        var previousOwner = TrackOwner.CreateStars("ZOA_CTR", "ZOA", 1, "C");
        AircraftState ac = MakeAircraft("AAL123", altitude: 6000);
        ac.Track.Owner = previousOwner;
        ac.Track.HandoffPeer = student;
        SimScenarioState sc = MakeScenario("APP", primaryAirport: "KOAK");
        sc.StudentPosition = student;

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));

        Assert.Empty(ac.PendingPilotTransmissions);
        Assert.False(ac.HasMadeInitialContact);

        ac.Track.Owner = student;
        ac.Track.HandoffPeer = null;
        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));

        Assert.Single(ac.PendingPilotTransmissions);
        Assert.True(ac.HasMadeInitialContact);
    }

    [Fact]
    public void TickAirborneCheckIn_InsideTheTowersArrivalSide_DoesNotFire()
    {
        // On final the pilot is the tower's (AIM 5-4-3.a): no initial call to an approach student, even when nothing
        // else has latched HasMadeInitialContact (an AI tower answered the on-final call, for instance).
        AircraftState ac = MakeAircraft("AAL123", altitude: 1000);
        ac.Phases = new PhaseList();
        ac.Phases.Add(new FinalApproachPhase());
        SimScenarioState sc = MakeScenario("APP", primaryAirport: "KOAK");

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));

        Assert.Empty(ac.PendingPilotTransmissions);
        Assert.False(ac.HasMadeInitialContact);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TickAirborneCheckIn_PatternTrafficTunedToNothingWithARadarStudent_DoesNotFire(bool inEffect)
    {
        // Closed traffic stays with the tower, whatever the pilot is tuned to: no initial call to the radar student.
        (AircraftState ac, SimScenarioState sc) = TunedSetup(null);
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("OAK", "30") ?? throw new InvalidOperationException("OAK 30 not in navdata");
        // Closed traffic is in effect at once; an option given early waits for its runway operation. Both keep the circuit.
        ac.TowerPlan = new TowerPlan(
            AfterRunway.Keep,
            TransferAt.RunwayEndHalfMile,
            runway,
            ac.RunwayOperationCount,
            Immediate: inEffect,
            ClosedTraffic.Assigned
        );
        // The closed-traffic takeoff's initial climb, the circuit a CTO MLT gives it still ahead.
        StartPhases(
            ac,
            runway,
            new InitialClimbPhase { Departure = new DefaultDeparture(), CruiseAltitude = 1500 },
            new UpwindPhase(),
            new CrosswindPhase(),
            new DownwindPhase(),
            new BasePhase(),
            new FinalApproachPhase()
        );

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));

        Assert.Empty(ac.PendingPilotTransmissions);
        Assert.False(ac.HasMadeInitialContact);
    }

    [Fact]
    public void TickAirborneCheckIn_PatternTrafficVectoredOutOfThePattern_CallsTheStudent()
    {
        // The vector cleared the circuit: the closed-traffic plan stands, but the aircraft no longer flies the pattern.
        (AircraftState ac, SimScenarioState sc) = TunedSetup(null);
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("OAK", "30") ?? throw new InvalidOperationException("OAK 30 not in navdata");
        ac.TowerPlan = new TowerPlan(
            AfterRunway.Keep,
            TransferAt.RunwayEndHalfMile,
            runway,
            ac.RunwayOperationCount,
            Immediate: true,
            ClosedTraffic.Assigned
        );
        Assert.Null(ac.Phases);

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));

        AssertCheckedInWithTheStudent(ac);
    }

    [Fact]
    public void TickAirborneCheckIn_ClearedForAnApproachFarOut_CallsTheStudent()
    {
        // An approach clearance writes a full stop far out: the aircraft is not yet the tower's.
        (AircraftState ac, SimScenarioState sc) = ArrivalWithAFullStopPlan(new ApproachNavigationPhase { Fixes = [] });

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));

        AssertCheckedInWithTheStudent(ac);
    }

    [Fact]
    public void TickAirborneCheckIn_FullStopOnFinal_DoesNotFire()
    {
        (AircraftState ac, SimScenarioState sc) = ArrivalWithAFullStopPlan(new FinalApproachPhase());

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));

        Assert.Empty(ac.PendingPilotTransmissions);
        Assert.False(ac.HasMadeInitialContact);
    }

    [Theory]
    [InlineData("TG")]
    [InlineData("COPT")]
    public void TickAirborneCheckIn_ClearedForTheOptionFarOut_CallsTheStudent(string option)
    {
        if (TestArtccConfig.LoadZoa() is not { } zoa)
        {
            return;
        }

        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.OnFinalAtOak, zoa, 7, []);
        AircraftState ac = engine.FindAircraft(AiTestFixture.Callsign)!;
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("OAK", "30") ?? throw new InvalidOperationException("OAK 30 not in navdata");
        ac.Position = GeoMath.ProjectPoint(
            new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
            new TrueHeading(runway.TrueHeading.Degrees + 180),
            25
        );
        ac.TrueHeading = runway.TrueHeading;
        ac.Altitude = 6000;
        CommandResult approach = engine.SendCommand(AiTestFixture.Callsign, "CAPP I30 OAK");
        Assert.True(approach.Success, approach.Message);
        CommandResult cleared = engine.SendCommand(AiTestFixture.Callsign, option);
        Assert.True(cleared.Success, cleared.Message);
        Assert.IsType<ApproachNavigationPhase>(ac.Phases?.CurrentPhase);
        Assert.Equal(AfterRunway.Keep, ac.TowerPlan?.AfterRunway);
        ac.TunedPosition = null;
        SimScenarioState sc = MakeScenario("APP", primaryAirport: "KOAK");
        sc.StudentPosition = ApproachStudent;

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));

        Assert.Contains(ac.PendingPilotTransmissions, call => call.IsInitialContact);
        Assert.True(ac.HasMadeInitialContact);
    }

    /// <summary>A radar-student arrival 25 NM out on the KOAK 30 course, under a full-stop plan, flying <paramref name="phase"/>.</summary>
    private static (AircraftState Aircraft, SimScenarioState Scenario) ArrivalWithAFullStopPlan(Phase phase)
    {
        (AircraftState ac, SimScenarioState sc) = TunedSetup(null);
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("OAK", "30") ?? throw new InvalidOperationException("OAK 30 not in navdata");
        ac.Position = GeoMath.ProjectPoint(
            new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
            new TrueHeading(runway.TrueHeading.Degrees + 180),
            25
        );
        ac.TowerPlan = new TowerPlan(
            AfterRunway.FullStop,
            TransferAt.RunwayEndHalfMile,
            runway,
            ac.RunwayOperationCount,
            Immediate: false,
            ClosedTraffic.None
        );
        StartPhases(ac, runway, phase);
        return (ac, sc);
    }

    private static void StartPhases(AircraftState ac, RunwayInfo runway, params Phase[] phases)
    {
        ac.Phases = new PhaseList { AssignedRunway = runway };
        foreach (Phase phase in phases)
        {
            ac.Phases.Add(phase);
        }

        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
    }

    [Fact]
    public void TickAirborneCheckIn_InInitialClimb_StillFires()
    {
        // Departures are outside the arrival-side family: they do check in with departure control (AIM 5-2-9).
        AircraftState ac = MakeAircraft("AAL123", altitude: 2000);
        ac.Phases = new PhaseList();
        ac.Phases.Add(new InitialClimbPhase());
        SimScenarioState sc = MakeScenario("APP", primaryAirport: "KOAK");

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));

        Assert.Single(ac.PendingPilotTransmissions);
        Assert.True(ac.HasMadeInitialContact);
    }

    private static readonly TrackOwner ApproachStudent = TrackOwner.CreateStars("NCT_APP", "NCT", 4, "A");

    private static readonly TrackOwner UnstaffedCenter = TrackOwner.CreateStars("ZOA_CTR", "ZOA", 1, "C");

    /// <summary>An APP-student solo scenario whose SOP gate passes (nobody owns the track), the pilot tuned to <paramref name="tuned"/>.</summary>
    private static (AircraftState Aircraft, SimScenarioState Scenario) TunedSetup(TrackOwner? tuned)
    {
        AircraftState ac = MakeAircraft("AAL123", altitude: 6000);
        ac.TunedPosition = tuned;
        SimScenarioState sc = MakeScenario("APP", primaryAirport: "KOAK");
        sc.StudentPosition = ApproachStudent;
        return (ac, sc);
    }

    private static readonly LatLon SfoPos = new(37.6189, -122.3750);

    /// <summary>
    /// An SFO_TWR-student solo scenario on the real ZOA initial-contact catalog, the track owned by SFO_B_APP (unstaffed) and
    /// no handoff yet; the caller sets the tuned position.
    /// </summary>
    private static (AircraftState Aircraft, SimScenarioState Scenario, TrackOwner Tower, TrackOwner Approach) SfoTowerSetup(ArtccConfigRoot zoa)
    {
        TrackOwner tower = zoa.ResolvePosition(zoa.FindPositionByCallsign("SFO_TWR", null)!.Id)!;
        TrackOwner approach = zoa.ResolvePosition(zoa.FindPositionByCallsign("SFO_B_APP", null)!.Id)!;
        AircraftState ac = MakeAircraft("AAL123", altitude: 3000);
        ac.Track.Owner = approach;
        SimScenarioState sc = MakeScenario("TWR", primaryAirport: "SFO");
        sc.StudentPosition = tower;
        sc.ArtccId = "ZOA";
        sc.InitialContactTransfers = NavigationDatabase.Instance.InitialContactTransfers;
        return (ac, sc, tower, approach);
    }

    private static void AssertHeldWithOneWarning(AircraftState ac, string expectedWarning, TrackOwner tuned)
    {
        Assert.Empty(ac.PendingPilotTransmissions);
        Assert.Equal(expectedWarning, Assert.Single(ac.PendingWarnings));
        Assert.False(ac.HasMadeInitialContact);
        Assert.Same(tuned, ac.TunedPosition);
    }

    [Fact]
    public void TickAirborneCheckIn_TunedToAPositionOtherThanItsOwner_NoHandoff_HoldsAndWarnsOnce()
    {
        // The track has no owner, so the tuned Center position is not the aircraft's track owner.
        (AircraftState ac, SimScenarioState sc) = TunedSetup(UnstaffedCenter);
        string expected =
            "check-in held, tuned to ZOA_CTR: "
            + PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports)!.Terminal;

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));
        AssertHeldWithOneWarning(ac, expected, UnstaffedCenter);

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));
        AssertHeldWithOneWarning(ac, expected, UnstaffedCenter);
    }

    [Fact]
    public void TickAirborneCheckIn_TunedElsewhere_NoHandoff_HoldsAndWarnsOnce()
    {
        (AircraftState ac, SimScenarioState sc) = TunedSetup(TrackOwner.Elsewhere);
        string expected =
            "check-in held, tuned to another frequency: "
            + PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports)!.Terminal;

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));
        AssertHeldWithOneWarning(ac, expected, TrackOwner.Elsewhere);

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));
        AssertHeldWithOneWarning(ac, expected, TrackOwner.Elsewhere);
    }

    [Fact]
    public void TickAirborneCheckIn_ToldToLeave_WithAPendingHandoff_MakesNoCall()
    {
        (AircraftState ac, SimScenarioState sc) = TunedSetup(TrackOwner.Elsewhere);
        ac.Track.HandoffPeer = ApproachStudent;
        var contact = new CompoundCommand([new ParsedBlock(null, [new ContactCommand("OAK_TWR")])]);
        SimulationEngine.DeferForReaction(ac, contact, seconds: 5, DispatchOrigin.Human, facilityHint: null);
        Assert.Single(ac.DeferredDispatches).MarkedToldToLeave = true;

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));

        Assert.Empty(ac.PendingPilotTransmissions);
        Assert.Empty(ac.PendingWarnings);
        Assert.False(ac.HasMadeInitialContact);
        Assert.False(ac.AirborneCheckInHeldWarned);
        Assert.Same(TrackOwner.Elsewhere, ac.TunedPosition);
    }

    [Fact]
    public void TickAirborneCheckIn_StudentOwnedTrack_PilotSentToCenter_NoHandoff_HoldsAndWarnsOnce()
    {
        (AircraftState ac, SimScenarioState sc) = TunedSetup(UnstaffedCenter);
        ac.Track.Owner = ApproachStudent;
        string expected =
            "check-in held, tuned to ZOA_CTR: "
            + PilotResponder.BuildAirborneCheckIn(ac, sc, AirportPos, AirspaceDatabase.Default, NoAirports)!.Terminal;

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));
        AssertHeldWithOneWarning(ac, expected, UnstaffedCenter);

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));
        AssertHeldWithOneWarning(ac, expected, UnstaffedCenter);
    }

    [Fact]
    public void TickAirborneCheckIn_TunedToAnotherPosition_HandoffToStudentPending_CallsAndRetunes()
    {
        if (TestArtccConfig.LoadZoa() is not { } zoa)
        {
            return;
        }

        // The track is SFO_B_APP's, handing off to the SFO_TWR student, while the pilot is tuned to a third position (Center).
        // With an owner the SOP gate needs the real ZOA catalog; the pending handoff to the student makes the call.
        (AircraftState ac, SimScenarioState sc, TrackOwner tower, _) = SfoTowerSetup(zoa);
        ac.TunedPosition = UnstaffedCenter;
        ac.Track.HandoffPeer = tower;

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("SFO", SfoPos));

        PilotTransmission call = Assert.Single(ac.PendingPilotTransmissions);
        Assert.True(call.IsInitialContact);
        Assert.True(ac.HasMadeInitialContact);
        Assert.Null(ac.TunedPosition);
        Assert.Empty(ac.PendingWarnings);
    }

    [Fact]
    public void TickAirborneCheckIn_TunedToItsOwnUnstaffedTrackOwner_SopPasses_CallsAndRetunes()
    {
        if (TestArtccConfig.LoadZoa() is not { } zoa)
        {
            return;
        }

        // ZOA's SOP lets an SFO_B_APP track call SFO_TWR with no handoff (noHandoffNecessary, the real catalog): the comms
        // transfer is implied, so a pilot tuned to its own unstaffed owner calls the student.
        (AircraftState ac, SimScenarioState sc, _, TrackOwner approach) = SfoTowerSetup(zoa);
        ac.TunedPosition = approach;

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("SFO", SfoPos));

        PilotTransmission call = Assert.Single(ac.PendingPilotTransmissions);
        Assert.True(call.IsInitialContact);
        Assert.True(ac.HasMadeInitialContact);
        Assert.Null(ac.TunedPosition);
        Assert.Empty(ac.PendingWarnings);
    }

    [Fact]
    public void TickAirborneCheckIn_TunedToItsOwnAiStaffedTrackOwner_SopPasses_CallsAndRetunes()
    {
        if (TestArtccConfig.LoadZoa() is not { } zoa)
        {
            return;
        }

        // As the unstaffed case, with the owner AI-staffed: the pilot was auto-tracked to it (no AI controller's CT moved it),
        // so the SOP-gated check-in with the student still happens.
        (AircraftState ac, SimScenarioState sc, _, TrackOwner approach) = SfoTowerSetup(zoa);
        sc.ArtccConfig = zoa;
        sc.SetAiStaffedPositions([TestAiPositions.FromCatalog(zoa, "SFO", "SFO_B_APP")]);
        Assert.Contains(sc.PilotContacts.Positions, p => (p.Agent == PilotAnsweringAgent.ControllerAi) && (p.Owner?.Callsign == "SFO_B_APP"));
        ac.TunedPosition = approach;

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("SFO", SfoPos));

        PilotTransmission call = Assert.Single(ac.PendingPilotTransmissions);
        Assert.True(call.IsInitialContact);
        Assert.True(ac.HasMadeInitialContact);
        Assert.Null(ac.TunedPosition);
        Assert.Empty(ac.PendingWarnings);
    }

    [Fact]
    public void TickAirborneCheckIn_HeldThenAccepted_CallsTheStudent()
    {
        (AircraftState ac, SimScenarioState sc) = TunedSetup(UnstaffedCenter);
        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));
        Assert.Empty(ac.PendingPilotTransmissions);

        // The student accepts the handoff: TrackEngine.TuneToStudentOnAccept puts the pilot back on the student's side.
        ac.TunedPosition = null;
        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));

        Assert.Single(ac.PendingPilotTransmissions);
        Assert.Single(ac.PendingWarnings);
        Assert.True(ac.HasMadeInitialContact);
    }

    [Fact]
    public void TickAirborneCheckIn_TunedToAnAiStaffedTower_HoldsTheCallUntilTheTowerTransfersIt()
    {
        if (TestArtccConfig.LoadZoa() is not { } zoa)
        {
            return;
        }

        (AircraftState ac, SimScenarioState sc, TrackOwner aiTower) = AiTowerTunedSetup(zoa);
        DepartingOak30(ac, 0.2);

        // The AI Tower transfers the departure about half a mile past the runway end (7110.65 3-9-3.b.1): until then the call waits.
        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));
        Assert.Empty(ac.PendingPilotTransmissions);
        Assert.False(ac.HasMadeInitialContact);
        Assert.Equal(aiTower, ac.TunedPosition);
        // The hold is the expected handoff, not a fault: the instructor is not warned.
        Assert.Empty(ac.PendingWarnings);
        Assert.False(ac.AirborneCheckInHeldWarned);

        // The tower's CT names the student: the pilot is on the student's frequency and checks in.
        ac.TunedPosition = null;
        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));

        PilotTransmission call = Assert.Single(ac.PendingPilotTransmissions);
        Assert.True(call.IsInitialContact);
        Assert.True(ac.HasMadeInitialContact);
        Assert.Null(ac.TunedPosition);
        Assert.Empty(ac.PendingWarnings);
    }

    [Theory]
    [InlineData("vfr")]
    [InlineData("helicopter")]
    public void TickAirborneCheckIn_TunedToAnAiStaffedTower_DepartureTheTowerDoesNotTransfer_CallsTheStudentAtLiftoff(string kind)
    {
        if (TestArtccConfig.LoadZoa() is not { } zoa)
        {
            return;
        }

        (AircraftState ac, SimScenarioState sc, _) = AiTowerTunedSetup(zoa);
        DepartingOak30(ac, 0.2);
        if (kind == "vfr")
        {
            ac.FlightPlan.FlightRules = "VFR";
        }
        else
        {
            ac.AircraftType = "S76";
            Assert.Equal(AircraftCategory.Helicopter, AircraftCategorization.Categorize(ac.AircraftType));
        }

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));

        AssertCheckedInWithTheStudent(ac);
    }

    [Fact]
    public void TickAirborneCheckIn_AirborneSpawnTunedToAnAiStaffedTower_CallsTheStudentAtOnce()
    {
        if (TestArtccConfig.LoadZoa() is not { } zoa)
        {
            return;
        }

        // No departure phase off an OAK runway: the tower never watches it, so nothing would ever transfer it.
        (AircraftState ac, SimScenarioState sc, _) = AiTowerTunedSetup(zoa);
        Assert.Null(ac.Phases);

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));

        AssertCheckedInWithTheStudent(ac);
    }

    [Fact]
    public void TickAirborneCheckIn_DepartureTunedToAnAiStaffedTower_CallsTheStudentOncePastTheTowersWatchRadius()
    {
        if (TestArtccConfig.LoadZoa() is not { } zoa)
        {
            return;
        }

        (AircraftState ac, SimScenarioState sc, TrackOwner aiTower) = AiTowerTunedSetup(zoa);
        DepartingOak30(ac, HandToDepartureRule.WatchRadiusNm - 0.5);
        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));
        Assert.Empty(ac.PendingPilotTransmissions);
        Assert.Equal(aiTower, ac.TunedPosition);

        // Past the watch radius with no transfer (none found, a human-assigned aircraft, a brain reset): the pilot calls the student.
        RunwayInfo runway = ac.Phases!.AssignedRunway!;
        ac.Position = GeoMath.ProjectPoint(
            new LatLon(runway.EndLatitude, runway.EndLongitude),
            runway.TrueHeading,
            HandToDepartureRule.WatchRadiusNm + 0.5
        );
        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));

        AssertCheckedInWithTheStudent(ac);
    }

    [Fact]
    public void TickAirborneCheckIn_IfrMissedApproachWithNoAiTower_CallsTheStudentOncePastTheThresholdAndHalfAMileClear()
    {
        // No AI Tower to transfer it: the missed approach is an arrival until it crosses the landing threshold (7110.65 4-8-12),
        // so the call waits only until the transfer point.
        AircraftState ac = MakeAircraft("AAL123", altitude: 1500);
        RunwayInfo runway = MissedApproachOffOak30(ac);
        SimScenarioState sc = MakeScenario("APP", primaryAirport: "KOAK");
        ac.Position = GeoMath.ProjectPoint(
            new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
            new TrueHeading(runway.TrueHeading.Degrees + 180),
            1.5
        );

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));
        Assert.Empty(ac.PendingPilotTransmissions);
        Assert.False(ac.HasMadeInitialContact);

        ac.Position = GeoMath.ProjectPoint(new LatLon(runway.EndLatitude, runway.EndLongitude), runway.TrueHeading, 0.6);
        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));

        AssertCheckedInWithTheStudent(ac);
    }

    [Fact]
    public void TickAirborneCheckIn_IfrMissedApproachTunedToAnAiStaffedTower_HoldsTheCallPastTheThresholdUntilTheTowerTransfersIt()
    {
        if (TestArtccConfig.LoadZoa() is not { } zoa)
        {
            return;
        }

        (AircraftState ac, SimScenarioState sc, TrackOwner aiTower) = AiTowerTunedSetup(zoa);
        RunwayInfo runway = MissedApproachOffOak30(ac);
        ac.Position = GeoMath.ProjectPoint(new LatLon(runway.EndLatitude, runway.EndLongitude), runway.TrueHeading, 0.6);

        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));
        Assert.Empty(ac.PendingPilotTransmissions);
        Assert.Equal(aiTower, ac.TunedPosition);
        Assert.Empty(ac.PendingWarnings);

        // The tower's CT names the student: the pilot is on the student's frequency and checks in.
        ac.TunedPosition = null;
        PilotProactive.TickAirborneCheckIn(ac, sc, AirspaceDatabase.Default, AirportLookup("KOAK", AirportPos));

        AssertCheckedInWithTheStudent(ac);
    }

    /// <summary>The plan a missed approach off an instrument approach to KOAK 30 writes (TowerPlanWriter.ApplyGoAround).</summary>
    private static RunwayInfo MissedApproachOffOak30(AircraftState ac)
    {
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("OAK", "30") ?? throw new InvalidOperationException("OAK 30 not in navdata");
        ac.TowerPlan = new TowerPlan(
            AfterRunway.Transfer,
            TransferAt.PastThreshold,
            runway,
            ac.RunwayOperationCount,
            Immediate: true,
            ClosedTraffic.None
        );
        return runway;
    }

    /// <summary>The approach-student scenario with the AI OAK_TWR staffed and the pilot tuned to it.</summary>
    private static (AircraftState Aircraft, SimScenarioState Scenario, TrackOwner AiTower) AiTowerTunedSetup(ArtccConfigRoot zoa)
    {
        (AircraftState ac, SimScenarioState sc) = TunedSetup(null);
        sc.ArtccConfig = zoa;
        sc.SetAiStaffedPositions([TestAiPositions.OakTower(zoa)]);
        TrackOwner? aiTower = Assert.Single(sc.PilotContacts.Positions, p => p.Agent == PilotAnsweringAgent.ControllerAi).Owner;
        Assert.NotNull(aiTower);
        ac.TunedPosition = aiTower;
        return (ac, sc, aiTower);
    }

    /// <summary>
    /// Puts the aircraft in its initial climb off KOAK 30, that far past the runway end along its course, with the plan a CTO
    /// writes: transferred about half a mile past the runway end, in effect at once (<see cref="AircraftState.TowerPlan"/>).
    /// </summary>
    private static void DepartingOak30(AircraftState ac, double pastEndNm)
    {
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("OAK", "30") ?? throw new InvalidOperationException("OAK 30 not in navdata");
        ac.TowerPlan = new TowerPlan(
            AfterRunway.Transfer,
            TransferAt.RunwayEndHalfMile,
            runway,
            ac.RunwayOperationCount,
            Immediate: true,
            ClosedTraffic.None
        );
        ac.Position = GeoMath.ProjectPoint(new LatLon(runway.EndLatitude, runway.EndLongitude), runway.TrueHeading, pastEndNm);
        ac.Phases = new PhaseList { AssignedRunway = runway };
        ac.Phases.Add(new InitialClimbPhase { Departure = new DefaultDeparture(), CruiseAltitude = 5000 });
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
    }

    private static void AssertCheckedInWithTheStudent(AircraftState ac)
    {
        PilotTransmission call = Assert.Single(ac.PendingPilotTransmissions);
        Assert.True(call.IsInitialContact);
        Assert.True(ac.HasMadeInitialContact);
        Assert.Null(ac.TunedPosition);
        Assert.False(ac.AirborneCheckInHeldWarned);
    }
}
