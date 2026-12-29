using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// An on-the-go instruction (<c>OTG FH 270, CM 30</c>) and an IFR go-around: the go-around flies it whole, straight up to its
/// altitude and onto its heading at the missed approach point or 400 ft above the field, whichever is later, in place of the
/// published missed approach; or it is gone whole, replaced by a go-around with its own heading, a landing clearance or a new
/// approach clearance. Real KOAK ILS 30 (published missed approach altitude 4,000), KOAK 30 visual and an approach with a named
/// missed approach point.
/// </summary>
public partial class OnTheGoGoAroundTests
{
    private const string Ifr = "SWA1234";
    internal const string OnTheGo = "OTG FH 270, CM 30";
    private const double NoTurnAglFt = 400.0;
    private const int HangGuardSeconds = 900;

    private const string IfrOnFinalAtOak30 = """
        {
          "id": "on-the-go-go-around",
          "name": "KSJC arrival on final at OAK 30",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "SWA1234",
              "aircraftType": "B738",
              "airportId": "OAK",
              "transponderMode": "C",
              "startingConditions": { "type": "OnFinal", "runway": "30", "distanceFromRunway": 6 },
              "flightplan": {
                "rules": "IFR", "departure": "KSJC", "destination": "KOAK", "cruiseAltitude": 5000, "cruiseSpeed": 250,
                "route": "", "remarks": "", "aircraftType": "B738"
              }
            }
          ]
        }
        """;

    public OnTheGoGoAroundTests()
    {
        TestVnasData.EnsureInitialized();
    }

    // ─── What replaces the instruction ───

    [Fact]
    public void GoAroundWithItsOwnHeadingAndAltitude_DropsTheOnTheGoInstruction()
    {
        Arrival arrival = OnTheIls30("LA; " + OnTheGo, 3.0);
        arrival.Send("GA 180 40");

        AssertFlies(arrival with { Map = null }, 180, 4000);
        arrival.AssertWarnedOf("GA 180", "FH 270, CM 3000");
    }

    [Fact]
    public void GoAroundOnRunwayHeading_DropsTheOnTheGoInstruction()
    {
        Arrival arrival = OnTheIls30("LA; " + OnTheGo, 3.0);
        arrival.Send("GA RH");
        arrival.AssertNothingWaits();

        arrival.Tick(300);

        Assert.True(arrival.Aircraft.TrueHeading.AbsAngleTo(arrival.Course) < 3, $"left the runway heading for {arrival.Aircraft.TrueHeading}");
        Assert.True(arrival.Aircraft.Altitude > 3500, $"levelled at {arrival.Aircraft.Altitude:F0} ft");
        arrival.AssertWarnedOf("GA RH", "FH 270, CM 3000");
    }

    [Fact]
    public void GoAroundIntoThePattern_DropsTheOnTheGoInstruction()
    {
        Arrival arrival = OnTheVisual30(3.0);
        arrival.Send(OnTheGo);
        arrival.Send("GA MLT");
        arrival.AssertNothingWaits();

        arrival.TickUntil(ac => ac.Phases?.CurrentPhase is DownwindPhase);

        Assert.NotEqual(3000, arrival.Aircraft.Targets.AssignedAltitude);
        arrival.AssertWarnedOf("GA MLT", "FH 270, CM 3000");
    }

    /// <summary>A refused go-around drops nothing: a traffic pattern is no instruction for IFR traffic on an instrument approach.</summary>
    [Fact]
    public void RefusedGoAround_KeepsTheOnTheGoInstruction()
    {
        Arrival arrival = OnTheIls30(OnTheGo, 3.0);

        Assert.False(arrival.Engine.SendCommand(Ifr, "GA MLT").Success);

        Assert.Contains(arrival.Aircraft.Queue.Blocks, IsWaitingOnTheGo);
    }

    [Fact]
    public void ClearedToLandAfterTheInstruction_TheGoAroundFliesThePublishedMissedApproach()
    {
        Arrival arrival = OnTheIls30(OnTheGo + "; SQ 4321", 3.0);
        arrival.Send("CLAND");
        arrival.AssertNothingWaits();
        arrival.AssertWarnedOf("CLAND", "FH 270, CM 3000");

        arrival.Send("GA");

        AssertFliesThePublishedMissed(arrival);
        arrival.TickUntil(ac => ac.Altitude > 3900);
    }

    [Theory]
    [InlineData("CLAND|" + OnTheGo)]
    [InlineData("CLAND; " + OnTheGo)]
    [InlineData("OTG FH 180, CM 50|CLAND; " + OnTheGo)]
    public void InstructionAfterTheLandingClearance_IsFlown(string lines)
    {
        Arrival arrival = OnTheIls30(null, 3.0);
        foreach (string line in lines.Split('|'))
        {
            arrival.Send(line);
        }

        arrival.Send("GA");

        AssertFlies(arrival, 270, 3000);
    }

    [Theory]
    [InlineData("CAPP I30 OAK")]
    [InlineData("JAPP I30 OAK")]
    public void ApproachClearedAgain_DropsTheInstruction(string clearance)
    {
        Arrival arrival = OnTheIls30(OnTheGo, 5.5);
        arrival.Send(clearance);

        Assert.DoesNotContain(arrival.Aircraft.Queue.Blocks, IsWaitingOnTheGo);
        arrival.AssertWarnedOf(clearance, "FH 270, CM 3000");
    }

    [Fact]
    public void ApproachClearedAgain_DropsAnInstructedAltitudeAlone()
    {
        Arrival arrival = OnTheIls30("OTG CM 30", 5.5);
        arrival.Send("CAPP I30 OAK");

        Assert.DoesNotContain(arrival.Aircraft.Queue.Blocks, IsWaitingOnTheGo);
    }

    /// <summary>A forced landing clears the aircraft to land too.</summary>
    [Fact]
    public void ForcedToLandAfterTheInstruction_EndsIt()
    {
        Arrival arrival = OnTheIls30(OnTheGo + "; SQ 4321", 3.0);
        arrival.Send("CLANDF");
        arrival.AssertNothingWaits();
        arrival.AssertWarnedOf("CLANDF", "FH 270, CM 3000");

        arrival.Send("GA");

        AssertFliesThePublishedMissed(arrival);
    }

    [Fact]
    public void ClearedToLandAndHoldShortAfterTheInstruction_EndsIt()
    {
        Arrival arrival = OnTheFinalOf("KSFO", "I28R", ["CEPIN", "AXMUL"]);
        arrival.Send(OnTheGo + "; SQ 4321");
        arrival.Send("LAHSO 1L");
        arrival.AssertNothingWaits();
        arrival.AssertWarnedOf("LAHSO", "FH 270, CM 3000");

        arrival.Send("GA");

        AssertFliesThePublishedMissed(arrival);
    }

    /// <summary>A clearance given before the instruction leaves it, however late it takes effect, across a snapshot too.</summary>
    [Theory]
    [InlineData("WAIT 15 CLAND", false)]
    [InlineData("WAIT 15 CLAND", true)]
    [InlineData("WAIT 15 CLANDF", false)]
    [InlineData("WAIT 15 CAPP I30 OAK", false)]
    [InlineData("LV 012 CLAND", false)]
    public void ClearanceGivenBeforeTheInstruction_KeepsItWhenItTakesEffect(string clearance, bool roundTrip)
    {
        Arrival arrival = OnTheIls30(null, 5.0);
        arrival.Send(clearance);
        arrival.Send(OnTheGo);
        if (roundTrip)
        {
            RoundTrip(arrival.Engine);
        }

        arrival.TickUntil(ac => (ac.DeferredDispatches.Count == 0) && ac.Queue.Blocks.TrueForAll(b => b.IsApplied || IsWaitingOnTheGo(b)));
        arrival.Tick(2);
        Assert.Contains(arrival.Aircraft.Queue.Blocks, IsWaitingOnTheGo);
        arrival.Send("GA");

        AssertFlies(arrival, 270, 3000);
    }

    [Theory]
    [InlineData("WAIT 5 CLAND", OnTheGo, false)]
    [InlineData("WAIT 5 CAPP I30 OAK", OnTheGo, false)]
    [InlineData("WAIT 5 CAPP I30 OAK", OnTheGo, true)]
    [InlineData("WAIT 5 CAPP I30 OAK", "OTG CM 30", false)]
    [InlineData("WAIT 5 JAPP I30 OAK", OnTheGo, false)]
    public void ClearanceGivenAfterTheInstruction_DropsItWhenItTakesEffect(string clearance, string instruction, bool roundTrip)
    {
        Arrival arrival = OnTheIls30(instruction, 5.0);
        arrival.Send(clearance);
        arrival.Tick(2);
        Assert.Contains(arrival.Aircraft.Queue.Blocks, IsWaitingOnTheGo);
        if (roundTrip)
        {
            RoundTrip(arrival.Engine);
        }

        arrival.TickUntil(ac => ac.DeferredDispatches.Count == 0);
        arrival.Tick(1);

        Assert.DoesNotContain(arrival.Aircraft.Queue.Blocks, IsWaitingOnTheGo);
        arrival.AssertWarnedOf("queue cleared by", "CM 3000");
    }

    /// <summary>
    /// A replacement replaces all of the climb-out, with one warning naming it: what the go-around could not have flown itself and
    /// what is chained behind the instruction too. A heading of 360 is described as 000.
    /// </summary>
    [Theory]
    [InlineData("OTG WAIT 20 FH 270", "FH 270")]
    [InlineData("OTG DCTF VPCOL, CM 30", "VPCOL|CM 3000")]
    [InlineData("OTG FH 270, CM 30; FH 360", "FH 270, CM 3000|FH 000")]
    [InlineData("OTG FH 270, CM 30; WAIT 20 FH 360", "FH 270, CM 3000|FH 000")]
    public void GoAroundWithItsOwnHeading_ReplacesAllOfTheInstruction(string instruction, string lost)
    {
        Arrival arrival = OnTheIls30(instruction, 3.0);
        arrival.Send("GA 180 40");
        arrival.AssertNothingWaits();
        arrival.Tick(1);
        string warning = Assert.Single(arrival.Warnings, w => w.Contains("queue cleared by GA 180", StringComparison.Ordinal));
        Assert.All(lost.Split('|'), part => Assert.True(warning.Contains(part, StringComparison.Ordinal), $"{part} is not in: {warning}"));

        AssertFlies(arrival with { Map = null }, 180, 4000);
    }

    /// <summary>What is no climb-out stays, with the WAIT ahead of it, and comes after the climb.</summary>
    [Theory]
    [InlineData("OTG FH 270, CM 30; SPD 210, FH 360", false)]
    [InlineData("OTG FH 270, SPD 210; FH 360", false)]
    [InlineData("OTG WAIT 20 SPD 210, FH 270", true)]
    public void GoAroundWithItsOwnHeading_KeepsTheSpeed(string instruction, bool waits)
    {
        Arrival arrival = OnTheIls30(instruction, 3.0);
        arrival.Send("GA 180 40");

        CommandBlock left = Assert.Single(arrival.Aircraft.Queue.Blocks, block => !block.IsApplied);
        Assert.Equal(BlockTriggerType.AfterCycleTerminator, left.Trigger?.Type);
        Assert.Equal(waits, left.IsWaitBlock);
        AssertFlies(arrival with { Map = null }, 180, 4000);
        arrival.AssertNothingWaits();
        Assert.Equal(210, arrival.Aircraft.Targets.AssignedSpeed);
        Assert.DoesNotContain(arrival.Warnings, warning => warning.Contains("lost after restore", StringComparison.Ordinal));
    }

    // ─── A second go-around ───

    [Theory]
    [InlineData("GA", 3000, false)]
    [InlineData("GA", 3000, true)]
    [InlineData("CM 40, GA", 4000, false)]
    public void SecondGoAround_GoesOnWithTheInstruction(string second, int altitudeFt, bool roundTrip)
    {
        Arrival arrival = OnTheIls30(OnTheGo, 3.0);
        arrival.Send("GA");
        arrival.Tick(28);
        if (roundTrip)
        {
            RoundTrip(arrival.Engine);
        }

        arrival.Send(second);

        Assert.Equal(altitudeFt, arrival.Aircraft.Targets.AssignedAltitude);
        AssertFlies(arrival, 270, altitudeFt);
    }

    [Fact]
    public void GoAroundAfterAPilotStartedOne_GoesOnWithTheInstruction()
    {
        Arrival arrival = OnTheIls30(OnTheGo, 3.0);
        arrival.TickUntil(ac => ac.Phases?.CurrentPhase is GoAroundPhase);
        arrival.Tick(3);
        arrival.Send("GA");

        AssertFlies(arrival, 270, 3000);
    }

    [Fact]
    public void SecondGoAround_OnAnInstructedAltitudeAlone_KeepsTheAltitude()
    {
        Arrival arrival = OnTheIls30("OTG CM 30", 3.0);
        arrival.Send("GA");
        arrival.Tick(28);
        arrival.Send("GA");

        Assert.Equal(3000, arrival.Aircraft.Targets.AssignedAltitude);
        AssertFliesThePublishedMissed(arrival);
        arrival.Tick(200);
        Assert.Equal(3000, arrival.Aircraft.Altitude, 50.0);
    }

    [Fact]
    public void SecondGoAroundWithItsOwnWords_ReplacesTheInstruction()
    {
        Arrival arrival = OnTheIls30(OnTheGo, 3.0);
        arrival.Send("GA");
        arrival.Tick(28);
        arrival.Send("GA 180 40");

        Assert.NotEqual(3000, arrival.Aircraft.Targets.AssignedAltitude);
        AssertFlies(arrival with { Map = null }, 180, 4000);
    }

    // ─── Given with or during the go-around ───

    [Theory]
    [InlineData("GA; " + OnTheGo, 0, 3000)]
    [InlineData("GA|" + OnTheGo, 5, 3000)]
    [InlineData("GA|OTG FH 270", 5, 4000)]
    [InlineData("CM 30, GA|OTG FH 270", 5, 3000)]
    [InlineData("OTG FH 180, CM 50|GA|" + OnTheGo, 5, 3000)]
    [InlineData("GA RH 40|" + OnTheGo, 1, 3000)]
    [InlineData("LV 012 GA; " + OnTheGo, 0, 3000)]
    public void InstructionWithOrDuringTheGoAround_IsFlown(string lines, int secondsBetween, int altitudeFt)
    {
        Arrival arrival = OnTheIls30(null, 4.0);
        foreach (string line in lines.Split('|'))
        {
            arrival.Tick(secondsBetween);
            arrival.Send(line);
        }

        arrival.TickUntil(ac => ac.Phases?.CurrentPhase is GoAroundPhase);
        arrival.AssertNothingWaits();
        Assert.DoesNotContain(arrival.Aircraft.Phases!.Phases, phase => phase is ApproachNavigationPhase { Status: PhaseStatus.Pending });

        AssertFlies(arrival, 270, altitudeFt);
    }

    [Fact]
    public void InstructionDuringAPilotStartedGoAround_IsFlown()
    {
        Arrival arrival = OnTheIls30(null, 3.0);
        arrival.TickUntil(ac => ac.Phases?.CurrentPhase is GoAroundPhase);
        arrival.Send(OnTheGo);

        arrival.AssertNothingWaits();
        AssertFlies(arrival, 270, 3000);
    }

    [Fact]
    public void InstructionDuringTheGoAroundOffAVisualApproach_TurnsAtTheThreshold()
    {
        Arrival arrival = OnTheVisual30(3.0);
        arrival.Send("GA");
        arrival.Tick(5);
        arrival.Send(OnTheGo);

        AssertFlies(arrival, 270, 3000);
        Assert.True(arrival.TurnedPastTheThreshold, "turned before the threshold");
    }

    /// <summary>The aircraft has turned to the heading given with the go-around: the later one is turned to from there.</summary>
    [Fact]
    public void InstructionAfterTheTurnToAnotherHeading_IsTurnedToAtOnce()
    {
        Arrival arrival = OnTheIls30(null, 3.0);
        arrival.Send("GA 180 40");
        arrival.TickUntil(ac => ac.TrueHeading.AbsAngleTo(arrival.TrueOf(180)) < 2);
        Assert.IsType<GoAroundPhase>(arrival.Aircraft.Phases?.CurrentPhase);
        arrival.Send("OTG FH 270, CM 50");

        arrival.Tick(90);

        Assert.True(Settled(arrival, 270, 5000), $"on {arrival.Aircraft.TrueHeading} at {arrival.Aircraft.Altitude:F0} ft");
    }

    [Fact]
    public void AltitudeAloneDuringTheGoAround_StaysOnThePublishedMissedApproach()
    {
        Arrival arrival = OnTheIls30(null, 3.0);
        arrival.Send("GA");
        arrival.Tick(5);
        arrival.Send("OTG CM 30");
        arrival.AssertNothingWaits();
        Assert.Equal(3000, arrival.Aircraft.Targets.AssignedAltitude);

        AssertFliesThePublishedMissed(arrival);
        arrival.Tick(200);
        Assert.Equal(3000, arrival.Aircraft.Altitude, 50.0);
    }

    [Fact]
    public void InstructionOnceTheGoAroundHasEnded_WaitsForTheNextOne()
    {
        Arrival arrival = OnTheIls30(null, 3.0);
        arrival.Send("GA");
        AssertFliesThePublishedMissed(arrival);
        arrival.Send(OnTheGo);
        arrival.Tick(30);

        Assert.Contains(arrival.Aircraft.Queue.Blocks, IsWaitingOnTheGo);
        Assert.IsType<ApproachNavigationPhase>(arrival.Aircraft.Phases?.CurrentPhase);
    }

    // ─── The go-around flies it ───

    [Theory]
    [InlineData("LA; " + OnTheGo, "GA", 3000)]
    [InlineData(OnTheGo, "GA", 3000)]
    [InlineData(OnTheGo, "CM 40, GA", 4000)]
    [InlineData("OTG FH 270, DM 30", "GA", 3000)]
    [InlineData("OTG H 270 CM 30", "GA", 3000)]
    public void CommandedGoAround_FliesTheHeadingAndAltitude(string instruction, string goAround, int altitudeFt)
    {
        Arrival arrival = OnTheIls30(instruction, 3.0);
        arrival.Send(goAround);

        Assert.DoesNotContain(arrival.Aircraft.Phases!.Phases, phase => phase is ApproachNavigationPhase { Status: PhaseStatus.Pending });
        Assert.Equal(altitudeFt, arrival.Aircraft.Targets.AssignedAltitude);
        arrival.AssertNothingWaits();

        AssertFlies(arrival, 270, altitudeFt);
        Assert.Equal(270, Assert.NotNull(arrival.Aircraft.Targets.AssignedMagneticHeading).Degrees, 6);
    }

    /// <summary>With no landing clearance the pilot goes around at the minimums, and flies the instruction as on a commanded one.</summary>
    [Fact]
    public void PilotStartedGoAround_FliesTheHeadingAndAltitude()
    {
        Arrival arrival = OnTheIls30(OnTheGo, 3.0);
        arrival.TickUntil(ac => ac.Phases?.CurrentPhase is GoAroundPhase);

        arrival.AssertNothingWaits();
        AssertFlies(arrival, 270, 3000);
    }

    [Fact]
    public void GoAroundPastTheThreshold_TurnsAt400Ft()
    {
        Arrival arrival = OnTheIls30("LA; " + OnTheGo, 0.3);
        PutLowPastTheThreshold(arrival);
        arrival.Send("GA");

        AssertFlies(arrival, 270, 3000);
    }

    [Fact]
    public void NamedMissedApproachPoint_IsPassedBeforeTheTurn()
    {
        Arrival arrival = InsideTheFafOf("KOAK", "R10L", "JEPAG", ["DATTS", "ENCOL"]);
        arrival.Send("OTG FH 180, CM 40");
        arrival.Send("GA");

        AssertFlies(arrival, 180, 4000);
    }

    /// <summary>A visual approach has no missed approach point: the turn waits for the threshold in its place.</summary>
    [Fact]
    public void VisualApproach_TurnsAtTheThreshold()
    {
        Arrival arrival = OnTheVisual30(3.0);
        arrival.Send(OnTheGo);
        arrival.Send("GA");

        AssertFlies(arrival, 270, 3000);
        Assert.True(arrival.TurnedPastTheThreshold, "turned before the threshold");
    }

    [Fact]
    public void VisualApproach_LowPastTheThreshold_TurnsAt400Ft()
    {
        Arrival arrival = OnTheVisual30(0.3);
        arrival.Send(OnTheGo);
        PutLowPastTheThreshold(arrival);
        arrival.Send("GA");

        AssertFlies(arrival, 270, 3000);
    }

    [Fact]
    public void VisualApproach_HeadingGivenWithTheGoAround_TurnsAt400Ft()
    {
        Arrival arrival = OnTheVisual30(3.0);
        arrival.Send("GA 270 30");

        AssertFlies(arrival with { Map = null }, 270, 3000);
    }

    /// <summary>
    /// KOAK RNAV 12 Y publishes 5,400 ft and caps a fix of its missed approach far below that: the heading leaves those fixes, so
    /// the climb is the published one.
    /// </summary>
    [Fact]
    public void HeadingOnly_IsNotHeldDownByACapOnTheMissedApproach()
    {
        Arrival arrival = OnTheFinalOf("KOAK", "R12-Y", ["ALCAT", "PLAZA"]);
        arrival.Send("OTG FH 180");
        arrival.Send("GA");

        AssertFlies(arrival, 180, 5400);
    }

    [Theory]
    [InlineData("OTG CM 15|GA")]
    [InlineData("GA|OTG CM 15")]
    public void AltitudeBelowTheCodedTurn_HoldsTheFirstLegAndWarnsOnce(string lines)
    {
        Arrival arrival = OnTheFinalOf("KOAK", "I28R", ["GROVE", "CUVSA"]);
        Assert.Equal(1900, arrival.Aircraft.Phases!.ActiveApproach!.MissedApproachTurnTriggerFt);
        arrival.SendAll(lines);
        arrival.AssertWarnedOf("on the go", "1500, its turn is at 1900");

        for (int t = 0; t < 300; t++)
        {
            arrival.Tick(1);
            Assert.True(arrival.Aircraft.Altitude < 1560, $"climbed to {arrival.Aircraft.Altitude:F0} ft");
        }

        Assert.IsType<GoAroundPhase>(arrival.Aircraft.Phases?.CurrentPhase);
        arrival.AssertWarnedOf("on the go", "1500, its turn is at 1900");
    }

    [Fact]
    public void AltitudeAtTheCodedTurn_DoesNotWarn()
    {
        Arrival arrival = OnTheFinalOf("KOAK", "I28R", ["GROVE", "CUVSA"]);
        arrival.SendAll("OTG CM 19|GA");
        arrival.Tick(2);

        Assert.DoesNotContain(arrival.Warnings, warning => warning.Contains("its turn is at", StringComparison.Ordinal));
    }

    [Fact]
    public void HeadingOnly_ClimbsToThePublishedMissedApproachAltitude()
    {
        Arrival arrival = OnTheIls30("OTG FH 270", 3.0);
        int publishedFt = Assert.NotNull(
            ApproachCommandHandler.GetMissedApproachAltitude(arrival.Aircraft.Phases!.ActiveApproach!.MissedApproachFixes)
        );
        arrival.Send("GA");

        AssertFlies(arrival, 270, publishedFt);
    }

    [Fact]
    public void AltitudeOnly_FliesThePublishedMissedApproachAtThatAltitude()
    {
        Arrival arrival = OnTheIls30("OTG CM 30", 3.0);
        arrival.Send("GA");
        arrival.AssertNothingWaits();

        AssertFliesThePublishedMissed(arrival);
        for (int t = 0; t < 200; t++)
        {
            arrival.Tick(1);
            Assert.True(arrival.Aircraft.Altitude < 3050, $"climbed to {arrival.Aircraft.Altitude:F0} ft on the missed approach");
        }

        Assert.Equal(3000, arrival.Aircraft.Altitude, 50.0);
    }

    [Theory]
    [InlineData("TL 330", 330, false)]
    [InlineData("TR 270", 270, true)]
    public void SaidTurnDirection_IsFlownTheLongWayRound(string turn, int heading, bool right)
    {
        Arrival arrival = OnTheIls30($"OTG {turn}, CM 30", 1.0);
        arrival.Send("GA");

        AssertFlies(arrival, heading, 3000);
        Assert.Equal(right, arrival.TurnedRight);
    }

    [Theory]
    [InlineData("LT 40", -40)]
    [InlineData("RT 40", 40)]
    [InlineData("FPH", 0)]
    public void RelativeTurn_IsTakenFromTheRunwayHeading(string turn, int degrees)
    {
        Arrival arrival = OnTheIls30($"OTG {turn}, CM 30", 1.0);
        double runway = Oak30().TrueHeading.ToMagnetic(arrival.Aircraft.Declination).Degrees;
        arrival.Send("GA");

        AssertFlies(arrival, runway + degrees, 3000);
    }

    [Fact]
    public void LaterInstruction_WinsForWhatItGives()
    {
        Arrival arrival = OnTheIls30(OnTheGo, 3.0);
        arrival.Send("OTG FH 360");
        arrival.Send("GA");

        arrival.AssertNothingWaits();
        AssertFlies(arrival, 360, 3000);
    }

    /// <summary>What the go-around does not fly waits behind the same condition, across a snapshot, and comes after the climb.</summary>
    [Theory]
    [InlineData("OTG FH 270, CM 30, SPD 210, FCA", false)]
    [InlineData("OTG SPD 210, FH 270, FCA, CM 30", true)]
    [InlineData("OTG FH 270, CM 30; SPD 210, FCA", true)]
    public void SpeedAndFrequencyChangeBesideTheHeading_StillComeAfterTheClimb(string instruction, bool roundTrip)
    {
        Arrival arrival = OnTheIls30(instruction, 3.0);
        arrival.Send("GA");
        arrival.Tick(2);
        if (roundTrip)
        {
            RoundTrip(arrival.Engine);
            arrival.Tick(2);
        }

        CommandBlock left = Assert.Single(arrival.Aircraft.Queue.Blocks, block => !block.IsApplied);
        Assert.Equal(BlockTriggerType.AfterCycleTerminator, left.Trigger?.Type);
        Assert.Equal([typeof(SpeedCommand), typeof(FrequencyChangeApprovedCommand)], left.ParsedCommands!.Select(command => command.GetType()));

        AssertFlies(arrival, 270, 3000);
        arrival.Tick(5);
        arrival.AssertNothingWaits();
        Assert.Equal(210, arrival.Aircraft.Targets.AssignedSpeed);
        Assert.DoesNotContain(arrival.Warnings, warning => warning.Contains("lost after restore", StringComparison.Ordinal));
    }

    /// <summary>A direct is not the go-around's to fly: it waits, and the altitude beside it is flown.</summary>
    [Fact]
    public void DirectBesideTheAltitude_WaitsAndTheAltitudeIsFlown()
    {
        Arrival arrival = OnTheIls30("OTG DCTF VPCOL, CM 30", 3.0);
        arrival.Send("GA");

        CommandBlock left = Assert.Single(arrival.Aircraft.Queue.Blocks, block => !block.IsApplied);
        Assert.IsType<ForceDirectToCommand>(Assert.Single(left.ParsedCommands!));
        Assert.Equal(3000, arrival.Aircraft.Targets.AssignedAltitude);
    }

    [Fact]
    public void HeadingBehindAWait_IsLeftWaiting()
    {
        Arrival arrival = OnTheIls30("OTG WAIT 30 FH 270", 3.0);
        arrival.Send("GA");

        Assert.Contains(arrival.Aircraft.Queue.Blocks, IsWaitingOnTheGo);
        AssertFliesThePublishedMissed(arrival);
    }

    /// <summary>Restored on final, with the go-around given before the next tick, or in the climb before the turn: the same track.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SnapshotOnFinalOrInTheClimb_FliesTheSameTrack(bool onFinal)
    {
        Arrival unbroken = OnTheIls30("LA; OTG TR 270, CM 30", 3.0);
        Arrival restored = OnTheIls30("LA; OTG TR 270, CM 30", 3.0);
        if (onFinal)
        {
            RoundTrip(restored.Engine);
        }

        unbroken.Send("GA");
        restored.Send("GA");
        unbroken.Tick(10);
        restored.Tick(10);
        if (!onFinal)
        {
            Assert.IsType<GoAroundPhase>(restored.Aircraft.Phases?.CurrentPhase);
            RoundTrip(restored.Engine);
        }

        for (int t = 0; t < 240; t++)
        {
            unbroken.Tick(1);
            restored.Tick(1);
            double apartNm = GeoMath.DistanceNm(unbroken.Aircraft.Position, restored.Aircraft.Position);
            Assert.True(apartNm < 0.001, $"t={t}: {apartNm:F3} NM apart");
            Assert.Equal(unbroken.Aircraft.Altitude, restored.Aircraft.Altitude, 0.5);
        }

        Assert.True(restored.Aircraft.TrueHeading.AbsAngleTo(restored.TrueOf(270)) < 2, $"on {restored.Aircraft.TrueHeading}");
    }

    [Theory]
    [InlineData(OnTheGo, "GA", 3000)]
    [InlineData(OnTheGo, "CM 40, GA", 4000)]
    public void OutsideTheFinalApproachFix_FliesTheFinalCourseToTheMissedApproachPointFirst(string instruction, string goAround, int altitudeFt)
    {
        Arrival arrival = OutsideTheFafOfTheIls30();
        arrival.Send(instruction);
        Assert.NotNull(PatternCommandHandler.OutsideTheFinalApproachFixRunway(arrival.Aircraft, null));
        arrival.Send(goAround);

        AssertFlies(arrival, 270, altitudeFt);
    }

    [Fact]
    public void OutsideTheFinalApproachFix_AltitudeOnly_FliesThePublishedMissedApproach()
    {
        Arrival arrival = OutsideTheFafOfTheIls30();
        arrival.Send("OTG CM 30");
        arrival.Send("GA");

        AssertFliesThePublishedMissed(arrival);
        Assert.Equal(3000, arrival.Aircraft.Targets.AssignedAltitude);
    }

    /// <summary>MLT in the climb-out makes it a pattern climb-out: nothing of the instruction is left.</summary>
    [Fact]
    public void LeftTrafficDuringTheClimbOut_EndsTheInstructedHeading()
    {
        Arrival arrival = OnTheIls30(OnTheGo, 1.0);
        arrival.Send("GA");
        arrival.TickUntil(ac => ac.Targets.AssignedMagneticHeading is not null);
        arrival.Send("MLT");

        Assert.Null(arrival.Aircraft.Targets.AssignedMagneticHeading);
        arrival.TickUntil(ac => ac.Phases?.CurrentPhase is DownwindPhase);
    }

    // ─── Never a descent ───

    [Theory]
    [InlineData("OTG FH 270, CM 15")]
    [InlineData("OTG FH 270, DM 15")]
    public void AboveTheInstructedAltitude_LevelsOffAndKeepsIt(string instruction)
    {
        Arrival arrival = OnTheIls30(instruction, 3.0);
        arrival.Aircraft.Altitude = 2500;
        arrival.Aircraft.VerticalSpeed = 0;
        arrival.Send("GA");

        Assert.Equal(2500, arrival.Aircraft.Targets.AssignedAltitude);
        AssertFlies(arrival, 270, 2500);
    }

    [Fact]
    public void AboveTheInstructedAltitude_OnThePublishedMissedApproach_LevelsOffAndKeepsIt()
    {
        Arrival arrival = OnTheIls30("OTG CM 15", 3.0);
        arrival.Aircraft.Altitude = 2500;
        arrival.Aircraft.VerticalSpeed = 0;
        arrival.Send("GA");

        AssertFliesThePublishedMissed(arrival);
        for (int t = 0; t < 200; t++)
        {
            arrival.Tick(1);
            Assert.Equal(2500, arrival.Aircraft.Altitude, 60.0);
        }
    }

    [Theory]
    [InlineData("OTG FH 270, CM 005", true)]
    [InlineData("OTG CM 005", false)]
    public void InstructedAltitudeTooLow_IsNotUsed(string instruction, bool heading)
    {
        Arrival arrival = OnTheIls30(instruction, 3.0);
        arrival.Send("GA");

        arrival.AssertWarnedOf("OTG", "500");
        Assert.Null(arrival.Aircraft.Targets.AssignedAltitude);
        if (heading)
        {
            AssertFlies(arrival, 270, 4000);
        }
        else
        {
            AssertFliesThePublishedMissed(arrival);
            arrival.TickUntil(ac => ac.Altitude > 3900);
        }
    }
}
