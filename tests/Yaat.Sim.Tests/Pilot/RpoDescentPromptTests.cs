using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.Simulation;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// In an RPO room a pilot says when it needs to start down: once about a minute before its top of descent and once past
/// it, then again only after it has been stepped down and has levelled. Real KOAK navdata and the OAKES3 arrival of
/// <see cref="DescentRequestTests"/>.
/// </summary>
public class RpoDescentPromptTests
{
    private readonly ITestOutputHelper _output;

    public RpoDescentPromptTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void Setting_SurvivesASnapshot()
    {
        if (BuildHarness() is not { } source || BuildHarness() is not { } target)
        {
            return;
        }

        Assert.False(source.Engine.Scenario!.PilotsSayWhenToDescend);
        source.Engine.Scenario.PilotsSayWhenToDescend = true;

        target.Engine.RestoreFromSnapshot(source.Engine.CaptureSnapshot());

        Assert.True(target.Engine.Scenario!.PilotsSayWhenToDescend);
    }

    [Fact]
    public void Setting_RecordedChange_TurnsItOnAndOff()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        harness.Engine.ApplySettingChange(new RecordedSettingChange(0, "PilotsSayWhenToDescend", "True"));
        Assert.True(harness.Engine.Scenario!.PilotsSayWhenToDescend);
        harness.Engine.ApplySettingChange(new RecordedSettingChange(0, "PilotsSayWhenToDescend", "False"));
        Assert.False(harness.Engine.Scenario.PilotsSayWhenToDescend);
    }

    [Fact]
    public void Memory_SurvivesASnapshotRoundTrip()
    {
        AircraftState aircraft = Bare();
        aircraft.RpoDescentPrompt = new RpoDescentPrompt(RpoDescentPromptLine.Ahead, 16000, true);

        var restored = AircraftState.FromSnapshot(aircraft.ToSnapshot(), null);

        Assert.Equal(new RpoDescentPrompt(RpoDescentPromptLine.Ahead, 16000, true), restored.RpoDescentPrompt);
    }

    [Fact]
    public void Memory_AbsentByDefault()
    {
        AircraftSnapshotDto dto = Bare().ToSnapshot();

        string json = JsonSerializer.Serialize(dto, RecordingJsonOptions.Default);

        Assert.DoesNotContain(nameof(AircraftSnapshotDto.RpoDescentPrompt), json);
        Assert.Null(AircraftState.FromSnapshot(dto, null).RpoDescentPrompt);
    }

    [Fact]
    public void Memory_UndefinedLineInASnapshot_Throws()
    {
        AircraftState aircraft = Bare();
        aircraft.RpoDescentPrompt = new RpoDescentPrompt((RpoDescentPromptLine)7, 16000, false);
        AircraftSnapshotDto dto = aircraft.ToSnapshot();

        Assert.Throws<InvalidDataException>(() => AircraftState.FromSnapshot(dto, null));
    }

    private const string AheadLine = "request lower, approaching top of descent.";
    private const string PastLine = "request lower, past top of descent.";

    /// <summary>The fix the staged jet's descent aims at (see <see cref="DescentRequestTests"/>).</summary>
    private const string TargetFix = "FFIST";

    /// <summary>The distance flown beyond its profile that puts the jet 1,000 ft above it, and 2 NM more.</summary>
    private const double PastMarginNm = 1000.0 / 300.0;
    private const double WellPastMarginNm = PastMarginNm + 2.0;

    /// <summary>Where a B763 level at 16,000 ft with no route is on the field's profile: (16,000 - 9) / 300, and 10 NM to slow.</summary>
    private const double NoRouteTopOfDescentNm = ((16000.0 - 9.0) / 300.0) + 10.0;

    [Fact]
    public void WellBeforeTopOfDescent_Nothing() => AssertSilentAt(9.0);

    [Fact]
    public void NinetySecondsBefore_Nothing()
    {
        if (StageSecondsBefore(90) is { } staged)
        {
            Tick(staged, 1);
            Assert.Empty(staged.Lines);
        }
    }

    [Fact]
    public void FortyFiveSecondsBefore_SaysAheadOnce()
    {
        if (StageSecondsBefore(45) is { } staged)
        {
            Tick(staged, 10);
            Assert.Equal([AheadLine], staged.Lines);
        }
    }

    [Theory]
    [InlineData(45)]
    [InlineData(20)]
    public void BeforeTopOfDescent_AheadThenPast(int secondsBefore)
    {
        if (StageSecondsBefore(secondsBefore) is not { } staged)
        {
            return;
        }

        Tick(staged, 1);
        Assert.Equal([AheadLine], staged.Lines);
        TickUntilLines(staged, 2, 180);

        Assert.Equal([AheadLine, PastLine], staged.Lines);
        double pastNm = TopOfDescentNm(staged.Aircraft) - PastMarginNm;
        Assert.InRange(DistanceToTargetNm(staged.Aircraft), pastNm - 0.3, pastNm + 0.05);
        Tick(staged, 60);
        Assert.Equal(2, staged.Lines.Count);
    }

    [Fact]
    public void FiveHundredAboveWithNothingSaid_Nothing() => AssertSilentAt(-500.0 / 300.0);

    [Fact]
    public void PastAtTheFirstTick_SaysPastOnly()
    {
        if (StageAt(-WellPastMarginNm) is { } staged)
        {
            Tick(staged, 30);
            Assert.Equal([PastLine], staged.Lines);
        }
    }

    [Theory]
    [InlineData(270.0)]
    [InlineData(90.0)]
    public void NoRoute_SaysOnlyPast(double track)
    {
        AircraftState aircraft = Arrival(NoRouteTopOfDescentNm + 3.0, track);
        SimScenarioState scenario = RpoScenario();

        PilotProactive.TickRpoDescentPrompt(aircraft, scenario, Airport);
        Assert.Empty(aircraft.PendingWarnings);

        aircraft.Position = FromField(NoRouteTopOfDescentNm - 4.0);
        PilotProactive.TickRpoDescentPrompt(aircraft, scenario, Airport);
        Assert.Equal([PastLine], aircraft.PendingWarnings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RouteAhead_AheadLineNeedsNoAssignedHeading(bool onHeading)
    {
        // The route's fix is on the way to the field, so the distance along it is the straight one.
        AircraftState aircraft = Arrival(NoRouteTopOfDescentNm + 3.0, 270.0);
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "MID", Position = FromField(30.0) });
        aircraft.Targets.AssignedMagneticHeading = onHeading ? new MagneticHeading(255) : null;
        Assert.InRange(aircraft.GroundSpeed, 200, 500);

        PilotProactive.TickRpoDescentPrompt(aircraft, RpoScenario(), Airport);

        Assert.Equal(onHeading ? [] : [AheadLine], aircraft.PendingWarnings);
    }

    [Theory]
    [InlineData("DVIA")]
    [InlineData("DM 120")]
    [InlineData("AT FFIST DM 090")]
    [InlineData("WAIT 600 DM 090")]
    [InlineData("CFIX FFIST 090")]
    [InlineData("CAPP I30")]
    public void DescentInHand_Nothing(string command)
    {
        if (StageAt(-WellPastMarginNm, enabled: false) is not { } staged)
        {
            return;
        }

        SendOk(staged, command);
        Enable(staged);
        Tick(staged, 5);

        Assert.Empty(staged.Lines);
    }

    [Fact]
    public void Holding_Nothing()
    {
        if (StageAt(-WellPastMarginNm, enabled: false) is not { } staged)
        {
            return;
        }

        SendOk(staged, $"HOLD {TargetFix} 090 R");
        for (int t = 0; (t < 900) && (staged.Aircraft.Phases?.CurrentPhase is not HoldingPatternPhase); t++)
        {
            staged.Engine.TickOneSecond();
        }

        Assert.IsType<HoldingPatternPhase>(staged.Aircraft.Phases?.CurrentPhase);
        Enable(staged);
        Tick(staged, 30);

        Assert.Empty(staged.Lines);
    }

    [Theory]
    [InlineData("none", 1)]
    [InlineData("tuned away", 0)]
    [InlineData("climbing", 0)]
    [InlineData("initial climb", 0)]
    [InlineData("inside 10 NM", 0)]
    [InlineData("VFR", 0)]
    [InlineData("no destination", 0)]
    [InlineData("on the ground", 0)]
    [InlineData("solo room", 0)]
    [InlineData("setting off", 0)]
    public void PastTheProfile_Vetoes(string veto, int expectedLines)
    {
        AircraftState aircraft = Arrival(NoRouteTopOfDescentNm - 10.0, 270.0);
        SimScenarioState scenario = RpoScenario();
        ApplyVeto(veto, aircraft, scenario);

        PilotProactive.TickRpoDescentPrompt(aircraft, scenario, Airport);

        Assert.Equal(expectedLines, aircraft.PendingWarnings.Count);
        Assert.Empty(aircraft.PendingPilotSpeech);
        Assert.Null(aircraft.PendingPilotRequest);
    }

    private static void ApplyVeto(string veto, AircraftState aircraft, SimScenarioState scenario)
    {
        switch (veto)
        {
            case "tuned away":
                aircraft.TunedPosition = TrackOwner.Elsewhere;
                break;
            case "climbing":
                aircraft.Targets.AssignedAltitude = 18000;
                break;
            case "initial climb":
                aircraft.Phases = new PhaseList();
                aircraft.Phases.Add(new InitialClimbPhase());
                break;
            case "inside 10 NM":
                aircraft.Position = FromField(8.0);
                break;
            case "VFR":
                aircraft.FlightPlan.FlightRules = "VFR";
                break;
            case "no destination":
                aircraft.FlightPlan.Destination = "";
                break;
            case "on the ground":
                aircraft.IsOnGround = true;
                break;
            case "solo room":
                scenario.SoloTrainingMode = true;
                break;
            case "setting off":
                scenario.PilotsSayWhenToDescend = false;
                break;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThroughTheEngineTick_WarningOrPilotSpeech(bool showPilotSpeech)
    {
        if (StageAt(-WellPastMarginNm) is not { } staged)
        {
            return;
        }

        staged.Engine.Scenario!.RpoShowPilotSpeech = showPilotSpeech;
        Tick(staged, 5);

        Assert.Equal(showPilotSpeech ? 0 : 1, staged.Lines.Count);
        Assert.Equal(showPilotSpeech ? 1 : 0, staged.Speech.Count);
        if (showPilotSpeech)
        {
            Assert.Equal(PastLine, staged.Speech[0].TerminalForRpo);
            Assert.EndsWith(", request lower.", staged.Speech[0].Tts);
        }
    }

    [Fact]
    public void SteppedDown_LevelWellAbove_SaysPastOnceMore()
    {
        if (StagePast() is not { } staged)
        {
            return;
        }

        while (DistanceToTargetNm(staged.Aircraft) > 15.0)
        {
            Tick(staged, 1);
        }

        SendOk(staged, "DM 120");
        TickUntilLevel(staged, 12000);
        Tick(staged, 10);

        Assert.Equal([PastLine, PastLine], staged.Lines);
    }

    [Fact]
    public void SteppedDown_LevelUnderTheProfile_AheadThenPastAtTwoThousand()
    {
        if (StageSecondsBefore(45) is not { } staged)
        {
            return;
        }

        Tick(staged, 1);
        SendOk(staged, "DM 140");
        TickUntilLevel(staged, 14000);
        TickUntilLines(staged, 3, 300);

        Assert.Equal([AheadLine, AheadLine, PastLine], staged.Lines);
        Assert.True(staged.Aircraft.IndicatedAirspeed > 250, "The staging's profile assumes the slowdown distance");
        // 2,000 ft above the profile at 14,000 ft is where the lower line reads 12,000: 9,000 = FFIST's line, 9 the field's.
        double starNm = ((12000.0 - 9000.0) / 300.0) + 10.0;
        double fieldNm = ((12000.0 - 9.0) / 300.0) + 10.0 - TargetFromFieldNm(staged.Aircraft);
        double dueNm = Math.Max(starNm, fieldNm);
        Assert.InRange(DistanceToTargetNm(staged.Aircraft), dueNm - 0.5, dueNm + 0.05);
    }

    [Theory]
    [InlineData("DM 156", 15600)]
    [InlineData("CM 170", 17000)]
    public void AfterALine_LevelLessThanFiveHundredLower_Nothing(string command, int levelFt)
    {
        if (StagePast() is { } staged)
        {
            SendOk(staged, command);
            TickUntilLevel(staged, levelFt);
            Tick(staged, 30);
            Assert.Equal([PastLine], staged.Lines);
        }
    }

    [Fact]
    public void AfterALine_StillDescending_Nothing()
    {
        if (StagePast() is { } staged)
        {
            SendOk(staged, "DM 080");
            Tick(staged, 60);
            Assert.True(staged.Aircraft.VerticalSpeed < -100, "The aircraft is not descending");
            Assert.Equal([PastLine], staged.Lines);
        }
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData(12000.0, 0)]
    public void AfterALine_PauseInADescent_DoesNotStartAfresh(double? targetAltitudeFt, int expectedLines)
    {
        AircraftState aircraft = Arrival(NoRouteTopOfDescentNm - 20.0, 270.0);
        aircraft.RpoDescentPrompt = new RpoDescentPrompt(RpoDescentPromptLine.Past, 16000, false);
        aircraft.Altitude = 15000;
        aircraft.Targets.TargetAltitude = targetAltitudeFt;

        PilotProactive.TickRpoDescentPrompt(aircraft, RpoScenario(), Airport);

        Assert.Equal(expectedLines, aircraft.PendingWarnings.Count);
    }

    [Fact]
    public void SnapshotBetweenTheLines_SaysOnlyTheSecondOne()
    {
        if (StageSecondsBefore(45) is not { } source || BuildHarness() is not { } harness)
        {
            return;
        }

        Tick(source, 5);
        Assert.Equal([AheadLine], source.Lines);
        harness.Engine.RestoreFromSnapshot(source.Engine.CaptureSnapshot());
        Staged restored = Watch(harness.Engine, Assert.IsType<AircraftState>(harness.Engine.FindAircraft(source.Aircraft.Callsign)));

        Tick(restored, 180);

        Assert.Equal([PastLine], restored.Lines);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Issue1381Recording_GivesALineOnlyWithTheSettingOn(bool settingOn)
    {
        const string path = "TestData/issue1381-everyone-wants-lower-recording.yaat-bug-report-bundle.zip";
        if ((RecordingLoader.OpenArchive(path) is not { } archive) || (archive.ReadSnapshotAt(0) is not { } snapshot))
        {
            _output.WriteLine($"Skipped: {path} is not present");
            return;
        }

        using (archive)
        {
            var groundData = RecordingGroundData.VersionPinned(path, "the recorded t=0 state is replayed on the bundle's airport");
            var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
            SessionRecording recording = archive.ToBaseSessionRecording();
            engine.Replay(recording, 0);
            engine.RestoreFromSnapshot(snapshot.State);
            engine.ArmReplay(recording.Actions);
            Assert.False(engine.Scenario!.PilotsSayWhenToDescend);
            int lines = 0;
            engine.WarningEmitted += (_, warning) => lines += warning.StartsWith("request lower", StringComparison.Ordinal) ? 1 : 0;

            for (int second = 0; second < 900; second++)
            {
                engine.Scenario.SoloTrainingMode = false;
                engine.Scenario.PilotsSayWhenToDescend = settingOn;
                engine.ReplayOneSecond();
            }

            Assert.Equal(settingOn, lines > 0);
        }
    }

    [Fact]
    public void Star_AtOrAboveThenAt_TheLineIsFromTheAtFix_ForBothCalls() =>
        AssertBothCallsReadTheStarFrom(restrictions =>
            (restrictions[0].Type == CifpAltitudeRestrictionType.AtOrAbove)
            && (restrictions.FirstOrDefault(r => r.Type != CifpAltitudeRestrictionType.AtOrAbove)?.Type == CifpAltitudeRestrictionType.At)
        );

    [Fact]
    public void Star_OnlyAtOrAbove_TheFieldLineAlone_ForBothCalls() =>
        AssertBothCallsReadTheStarFrom(restrictions => restrictions.All(r => r.Type == CifpAltitudeRestrictionType.AtOrAbove));

    /// <summary>
    /// Flies the first real STAR whose published altitudes match, and whose first "at or above" floor would put the
    /// profile at least 400 ft under the right line, 5 NM before its first fix with a published altitude.
    /// </summary>
    private void AssertBothCallsReadTheStarFrom(Func<List<CifpAltitudeRestriction>, bool> wanted)
    {
        foreach (string airport in (string[])["KOAK", "KSFO", "KSJC", "KSMF", "KLAX", "KSAN", "KSEA", "KPDX", "KDEN", "KLAS", "KPHX"])
        {
            foreach (CifpStarProcedure star in NavigationDatabase.Instance.GetStars(airport))
            {
                if (StarRoute(airport, star, wanted) is { } found)
                {
                    _output.WriteLine($"{airport} {star.ProcedureId}: line {found.LineFt:F0}, with floors {found.FloorLineFt:F0}");
                    AssertCallsAt(airport, found, found.LineFt + 800.0, expected: false);
                    AssertCallsAt(airport, found, found.LineFt + 1100.0, expected: true);
                    return;
                }
            }
        }

        Assert.Fail("No STAR of these airports publishes that pattern");
    }

    private sealed record FoundStar(string StarId, List<NavigationTarget> Route, LatLon Start, double LineFt, double FloorLineFt);

    private static FoundStar? StarRoute(string airport, CifpStarProcedure star, Func<List<CifpAltitudeRestriction>, bool> wanted)
    {
        List<NavigationTarget> route = [];
        foreach (CifpLeg leg in star.CommonLegs)
        {
            if (leg.ResolveFixPosition(NavigationDatabase.Instance) is { } p)
            {
                route.Add(
                    new NavigationTarget
                    {
                        Name = leg.FixIdentifier,
                        Position = new LatLon(p.Lat, p.Lon),
                        AltitudeRestriction = leg.Altitude,
                    }
                );
            }
        }

        List<CifpAltitudeRestriction> restrictions = [.. route.Select(f => f.AltitudeRestriction).OfType<CifpAltitudeRestriction>()];
        if ((restrictions.Count == 0) || !wanted(restrictions) || (Airport(airport) is not { } field))
        {
            return null;
        }

        double elevationFt = Assert.IsType<double>(NavigationDatabase.Instance.GetAirportElevation(airport));
        LatLon start = GeoMath.ProjectPoint(route[0].Position, new TrueHeading(GeoMath.BearingTo(field, route[0].Position)), 5.0);
        double along = 0;
        LatLon previous = start;
        double? atLineFt = null;
        double? floorLineFt = null;
        foreach (NavigationTarget fix in route)
        {
            along += GeoMath.DistanceNm(previous, fix.Position);
            previous = fix.Position;
            if (fix.AltitudeRestriction is not { } r)
            {
                continue;
            }

            floorLineFt ??= r.Altitude1Ft + (300.0 * along);
            if (r.Type == CifpAltitudeRestrictionType.At)
            {
                atLineFt ??= r.Altitude1Ft + (300.0 * along);
            }
        }

        double fieldLineFt = elevationFt + (300.0 * (along + GeoMath.DistanceNm(previous, field)));
        double lineFt = Math.Min(fieldLineFt, atLineFt ?? double.MaxValue);
        bool tells = (floorLineFt is { } floor) && ((lineFt - floor) >= 400.0) && (GeoMath.DistanceNm(field, start) > 10.0);
        return tells ? new FoundStar(star.ProcedureId, route, start, lineFt, floorLineFt!.Value) : null;
    }

    private static void AssertCallsAt(string airport, FoundStar star, double altitudeFt, bool expected)
    {
        AircraftState Flying()
        {
            AircraftState aircraft = Arrival(20.0, 270.0);
            aircraft.Position = star.Start;
            aircraft.Altitude = altitudeFt;
            aircraft.IndicatedAirspeed = 240;
            aircraft.FlightPlan.Destination = airport;
            aircraft.HasMadeInitialContact = true;
            aircraft.HasControllerAcknowledgedInitialContact = true;
            aircraft.Procedure.ActiveStarId = star.StarId;
            aircraft.Targets.NavigationRoute.AddRange(star.Route);
            return aircraft;
        }

        AircraftState solo = Flying();
        PilotProactive.TickDescentRequest(solo, SoloScenario(), Airport);
        Assert.Equal(expected, solo.PendingPilotRequest is { Kind: PilotPendingRequestKind.Descent });

        AircraftState rpo = Flying();
        PilotProactive.TickRpoDescentPrompt(rpo, RpoScenario(), Airport);
        Assert.Equal(expected, rpo.PendingWarnings.Contains(PastLine));
    }

    [Theory]
    [InlineData(CifpAltitudeRestrictionType.At, 9000, true)]
    [InlineData(CifpAltitudeRestrictionType.AtOrBelow, 15000, true)]
    [InlineData(CifpAltitudeRestrictionType.Between, 15000, true)]
    [InlineData(CifpAltitudeRestrictionType.AtOrAbove, 9000, false)]
    [InlineData(CifpAltitudeRestrictionType.AtOrAbove, 17000, false)]
    [InlineData(CifpAltitudeRestrictionType.At, 16000, false)]
    [InlineData(CifpAltitudeRestrictionType.AtOrBelow, 17000, false)]
    public void ControllerCrossing_SilencesBothCallsOnlyWhenItTakesTheAircraftDown(CifpAltitudeRestrictionType type, int altitudeFt, bool silent)
    {
        AircraftState solo = WithCrossing(type, altitudeFt);
        PilotProactive.TickDescentRequest(solo, SoloScenario(), Airport);
        Assert.Equal(!silent, solo.PendingPilotRequest is { Kind: PilotPendingRequestKind.Descent });

        AircraftState rpo = WithCrossing(type, altitudeFt);
        PilotProactive.TickRpoDescentPrompt(rpo, RpoScenario(), Airport);
        Assert.Equal(!silent, rpo.PendingWarnings.Contains(PastLine));

        AircraftState asked = WithCrossing(type, altitudeFt);
        PilotPendingRequest request = PilotRequestTracker.RecordRequest(
            asked,
            PilotPendingRequestKind.Descent,
            0,
            new PilotSpeechText("request lower.", "approach, united three twenty five, request lower."),
            PilotRequestContext.Facility("approach")
        );
        double due = PilotRequestTracker.NormalFollowUpDelaySeconds;
        Assert.Equal(!silent, PilotRequestTracker.TryQueueFollowUp(asked, due, null, Airport));
        Assert.Equal(silent, request.ResponseState == PilotPendingRequestResponseState.Superseded);
    }

    [Fact]
    public void AtOrAboveCrossingBelow_IsNotFlown_SoThePilotStillSpeaks()
    {
        if (StageAt(-WellPastMarginNm, enabled: false) is not { } staged)
        {
            return;
        }

        double altitude = staged.Aircraft.Altitude;
        SendOk(staged, "CFIX FFIST A090");
        Enable(staged);
        Tick(staged, 60);

        Assert.InRange(staged.Aircraft.Altitude, altitude - 20, altitude + 20);
        Assert.Equal([PastLine], staged.Lines);
    }

    /// <summary>
    /// Solo, a crossing sent while the request for lower is open answers it, and starts the wait after a descent clearance,
    /// only when it takes the aircraft down: at once, and while it waits out the pilot's reaction or an AT condition.
    /// </summary>
    [Theory]
    [InlineData("CFIX FFIST 090", 0, true)]
    [InlineData("CFIX FFIST B090", 0, true)]
    [InlineData("CFIX FFIST A090", 0, false)]
    [InlineData("CFIX FFIST A090", 8, false)]
    [InlineData("AT FFIST CFIX FFIST A090", 0, false)]
    [InlineData("AT FFIST CFIX FFIST 090", 0, true)]
    [InlineData("CFIX FFIST 090", 8, true)]
    [InlineData("DCTF FFIST/090", 0, true)]
    [InlineData("DCTF FFIST/A090", 0, false)]
    public void SoloRequestOpen_ACrossingSent_AnswersItOnlyWhenItTakesTheAircraftDown(string command, int reactionSeconds, bool answers)
    {
        if (StageSoloRequest() is not { } staged)
        {
            return;
        }

        AircraftState aircraft = staged.Aircraft;
        PilotPendingRequest request = Assert.IsType<PilotPendingRequest>(aircraft.PendingPilotRequest);
        double askedAt = request.LastRequestedAtSeconds;
        staged.Engine.Scenario!.CommandRunDelayMinSeconds = reactionSeconds;
        staged.Engine.Scenario.CommandRunDelayMaxSeconds = reactionSeconds;
        double sentAt = staged.Engine.Scenario.ElapsedSeconds;
        SendOk(staged, command);

        Assert.Equal(reactionSeconds > 0, aircraft.DeferredDispatches.Count > 0);
        Assert.Equal(answers ? PilotPendingRequestResponseState.Satisfied : PilotPendingRequestResponseState.None, request.ResponseState);
        Assert.Equal(answers ? sentAt : null, aircraft.DescentClearedAtSeconds);
        Tick(staged, 130);
        Assert.Same(request, aircraft.PendingPilotRequest);
        Assert.Equal(answers ? askedAt : askedAt + PilotRequestTracker.NormalFollowUpDelaySeconds, request.LastRequestedAtSeconds, 3);
    }

    /// <summary>The staged jet past its top of descent with an approach student in solo training, its request for lower just made.</summary>
    private Staged? StageSoloRequest()
    {
        if (StageAt(-WellPastMarginNm, enabled: false) is not { } staged)
        {
            return null;
        }

        staged.Aircraft.HasMadeInitialContact = true;
        staged.Aircraft.HasControllerAcknowledgedInitialContact = true;
        staged.Engine.Scenario!.SoloTrainingMode = true;
        staged.Engine.Scenario.StudentPositionType = "APP";
        for (int t = 0; (t < 30) && (staged.Aircraft.PendingPilotRequest is null); t++)
        {
            staged.Engine.TickOneSecond();
        }

        Assert.True(staged.Aircraft.PendingPilotRequest is { Kind: PilotPendingRequestKind.Descent, IsOpen: true }, "No open request for lower");
        return staged;
    }

    private static AircraftState WithCrossing(CifpAltitudeRestrictionType type, int altitudeFt)
    {
        AircraftState aircraft = Arrival(NoRouteTopOfDescentNm - 10.0, 270.0);
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        int? lower = (type == CifpAltitudeRestrictionType.Between) ? 9000 : null;
        aircraft.Targets.NavigationRoute.Add(
            new NavigationTarget
            {
                Name = "MID",
                Position = FromField(30.0),
                AltitudeRestriction = new CifpAltitudeRestriction(type, altitudeFt, lower) { Source = CifpAltitudeRestrictionSource.Atc },
            }
        );
        return aircraft;
    }

    private static SimScenarioState SoloScenario()
    {
        SimScenarioState scenario = RpoScenario();
        scenario.SoloTrainingMode = true;
        scenario.StudentPositionType = "APP";
        return scenario;
    }

    private static LatLon? Airport(string id) => NavigationDatabase.Instance.GetAirportPosition(id) is { } p ? new LatLon(p.Lat, p.Lon) : null;

    private static LatLon FromField(double distanceNm) =>
        GeoMath.ProjectPoint(Assert.IsType<LatLon>(Airport("KOAK")), new TrueHeading(90), distanceNm);

    private static AircraftState Arrival(double fromFieldNm, double track) =>
        new()
        {
            Callsign = "UAL325",
            AircraftType = "B763",
            Position = FromField(fromFieldNm),
            TrueHeading = new TrueHeading(track),
            TrueTrack = new TrueHeading(track),
            Altitude = 16000,
            IndicatedAirspeed = 280,
            FlightPlan = new AircraftFlightPlan { FlightRules = "IFR", Destination = "KOAK" },
        };

    private static SimScenarioState RpoScenario() =>
        new()
        {
            ScenarioId = "rpo-descent-prompt",
            ScenarioName = "RPO descent prompt",
            RngSeed = 1,
            OriginalScenarioJson = "{}",
            PrimaryAirportId = "OAK",
            PilotsSayWhenToDescend = true,
        };

    private void AssertSilentAt(double fromTargetNm)
    {
        if (StageAt(fromTargetNm) is { } staged)
        {
            Tick(staged, 1);
            Assert.Empty(staged.Lines);
        }
    }

    private Staged? StagePast()
    {
        if (StageAt(-WellPastMarginNm) is not { } staged)
        {
            return null;
        }

        Tick(staged, 1);
        Assert.Equal([PastLine], staged.Lines);
        return staged;
    }

    private Staged? StageSecondsBefore(double seconds) => Stage(a => TopOfDescentNm(a) + (a.GroundSpeed * seconds / 3600.0), enabled: true);

    /// <summary>Stages the jet <paramref name="beyondTopNm"/> short of its top of descent, negative once past it.</summary>
    private Staged? StageAt(double beyondTopNm, bool enabled = true) => Stage(a => TopOfDescentNm(a) + beyondTopNm, enabled);

    private static double TargetFromFieldNm(AircraftState aircraft)
    {
        NavigationTarget target = aircraft.Targets.NavigationRoute.Single(f => f.Name == TargetFix);
        return GeoMath.DistanceNm(target.Position, Assert.IsType<LatLon>(Airport("KOAK")));
    }

    /// <summary>
    /// How far before FFIST the jet is on its profile: the further out of FFIST's line (9,000 ft there) and the field's,
    /// both with 10 NM to slow.
    /// </summary>
    private static double TopOfDescentNm(AircraftState aircraft) =>
        Math.Max(((16000.0 - 9000.0) / 300.0) + 10.0, NoRouteTopOfDescentNm - TargetFromFieldNm(aircraft));

    private Staged? Stage(Func<AircraftState, double> fromTargetNm, bool enabled)
    {
        if (BuildHarness() is not { } harness)
        {
            return null;
        }

        Staged staged = Watch(harness.Engine, harness.Aircraft);
        string first = staged.Aircraft.Targets.NavigationRoute[0].Name;
        for (int t = 0; (t < 1800) && staged.Aircraft.Targets.NavigationRoute.Exists(f => f.Name == first); t++)
        {
            staged.Engine.TickOneSecond();
        }

        SendOk(staged, "JARR OAKES3");
        foreach (NavigationTarget fix in staged.Aircraft.Targets.NavigationRoute)
        {
            _output.WriteLine($"{fix.Name} {fix.AltitudeRestriction?.Type} {fix.AltitudeRestriction?.Altitude1Ft}");
        }

        while (DistanceToTargetNm(staged.Aircraft) > fromTargetNm(staged.Aircraft))
        {
            staged.Engine.TickOneSecond();
        }

        if (enabled)
        {
            Enable(staged);
        }

        return staged;
    }

    private static void Enable(Staged staged) => staged.Engine.Scenario!.PilotsSayWhenToDescend = true;

    private static Staged Watch(SimulationEngine engine, AircraftState aircraft)
    {
        Staged staged = new(engine, aircraft, [], []);
        engine.WarningEmitted += (_, warning) =>
        {
            if (warning.StartsWith("request lower", StringComparison.Ordinal))
            {
                staged.Lines.Add(warning);
            }
        };
        engine.PilotSpeechEmitted += (_, speech) => staged.Speech.Add(speech);
        return staged;
    }

    private static double DistanceToTargetNm(AircraftState aircraft)
    {
        double along = 0;
        LatLon previous = aircraft.Position;
        foreach (NavigationTarget fix in aircraft.Targets.NavigationRoute)
        {
            along += GeoMath.DistanceNm(previous, fix.Position);
            previous = fix.Position;
            if (fix.Name == TargetFix)
            {
                return along;
            }
        }

        Assert.Fail($"{TargetFix} is not on the route");
        return 0;
    }

    private static void Tick(Staged staged, int seconds)
    {
        for (int t = 0; t < seconds; t++)
        {
            staged.Engine.TickOneSecond();
        }
    }

    private static void TickUntilLines(Staged staged, int count, int maxSeconds)
    {
        for (int t = 0; (t < maxSeconds) && (staged.Lines.Count < count); t++)
        {
            staged.Engine.TickOneSecond();
        }
    }

    private static void TickUntilLevel(Staged staged, int altitudeFt)
    {
        AircraftState aircraft = staged.Aircraft;
        for (int t = 0; (t < 600) && ((Math.Abs(aircraft.Altitude - altitudeFt) > 10) || (Math.Abs(aircraft.VerticalSpeed) >= 100)); t++)
        {
            staged.Engine.TickOneSecond();
        }

        Assert.InRange(aircraft.Altitude, altitudeFt - 20, altitudeFt + 20);
    }

    private void SendOk(Staged staged, string command)
    {
        CommandResult result = staged.Engine.SendCommand(staged.Aircraft.Callsign, command);
        _output.WriteLine($"{command} -> {result.Message}");
        Assert.True(result.Success, $"{command}: {result.Message}");
    }

    private static AircraftState Bare() => new() { Callsign = "UAL325", AircraftType = "B763" };

    private sealed record Staged(SimulationEngine Engine, AircraftState Aircraft, List<string> Lines, List<PilotSpeechText> Speech);

    private DescendViaSupersedesEarlierAltitudeTests.Harness? BuildHarness()
    {
        DescendViaSupersedesEarlierAltitudeTests.Harness? harness = DescendViaSupersedesEarlierAltitudeTests.BuildOakesHarness(_output, 16000);
        if (harness is null)
        {
            _output.WriteLine("KOAK ground layout is unavailable, skipping");
        }

        return harness;
    }
}
