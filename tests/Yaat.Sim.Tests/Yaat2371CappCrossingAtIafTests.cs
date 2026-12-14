using Microsoft.Extensions.Logging;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests;

/// <summary>
/// A CAPP whose route ends at a fix that is another transition's through-fix enters the approach at the transition
/// that begins there. N71MB on a 250 vector, CFIX KLIDE 40 then CAPP for KSJC I30L, must fly KLIDE, ZULUP, JENES,
/// HIVAK — never the BORED transition, which carries KLIDE as a later leg.
/// </summary>
public class Yaat2371CappCrossingAtIafTests
{
    [Fact]
    public void SelectBestTransition_RouteFixIsAnotherTransitionsIaf_SelectsTheTransitionBeginningThere()
    {
        TestVnasData.EnsureInitialized();
        NavigationDatabase navDb = NavigationDatabase.Instance;
        CifpApproachProcedure procedure = KsjcI30l();
        AircraftState aircraft = N71mb();
        (double Lat, double Lon) klide = Assert.NotNull(navDb.GetFixPosition("KLIDE"));
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "KLIDE", Position = new LatLon(klide.Lat, klide.Lon) });
        CifpTransition? selected = ApproachCommandHandler.SelectBestTransition(procedure, aircraft);
        Assert.Equal("KLIDE", selected?.Name);
    }

    [Fact]
    public void SelectBestTransition_FiledRouteFixIsAnotherTransitionsIaf_SelectsTheTransitionBeginningThere()
    {
        CifpApproachProcedure procedure = KsjcI30l();
        AircraftState aircraft = N71mb();
        aircraft.FlightPlan.Route = "DEZRT2 MVA GYLET STUBL KLIDE";
        Assert.Empty(aircraft.Targets.NavigationRoute);
        CifpTransition? selected = ApproachCommandHandler.SelectBestTransition(procedure, aircraft);
        Assert.Equal("KLIDE", selected?.Name);
    }

    /// <summary>
    /// YAAT-3208: the 250 vector meets the localizer about 9 NM outside KLIDE, so the CAPP holds the heading to the localizer
    /// and then flies KLIDE with the 4,000 crossing the controller gave there; never via BORED.
    /// </summary>
    [Fact]
    public void Capp_OnVectorAfterCrossingAtKlide_HoldsTheVectorThenCrossesKlide()
    {
        AircraftState aircraft = N71mb();
        aircraft.Targets.AssignedMagneticHeading = new MagneticHeading(250);
        DispatchContext ctx = TestDispatch.Context(new Random(1));
        Dispatch(aircraft, "CFIX KLIDE 40", ctx);
        Dispatch(aircraft, "CAPP", ctx);

        Assert.NotNull(aircraft.Phases);
        Assert.IsType<InterceptCoursePhase>(aircraft.Phases.Phases[0]);
        AssertNeverViaBored(aircraft);
        ApproachNavigationPhase nav = Assert.Single(aircraft.Phases.Phases.OfType<ApproachNavigationPhase>());
        Assert.Equal(1, aircraft.Phases.Phases.IndexOf(nav));
        Assert.Equal("KLIDE", nav.Fixes[0].Name);
        Assert.Equal(CifpAltitudeRestrictionType.At, nav.Fixes[0].Altitude?.Type);
        Assert.Equal(4000, nav.Fixes[0].Altitude?.Altitude1Ft);
        Assert.Equal("KLIDE", aircraft.Phases.ActiveApproach?.TransitionName);
    }

    /// <summary>
    /// YAAT-3208, flown: until it captures the localizer the aircraft tracks the 250 vector, then crosses KLIDE at 4,000.
    /// </summary>
    [Fact]
    public void Capp_OnVectorAfterCrossingAtKlide_TrackHoldsTheVectorUntilTheLocalizer()
    {
        AircraftState aircraft = N71mb();
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        var vector = new MagneticHeading(250);
        aircraft.Targets.AssignedMagneticHeading = vector;
        SimulationEngine engine = NewEngine();
        engine.World.AddAircraft(aircraft);
        CommandResult cfix = engine.SendCommand(aircraft.Callsign, "CFIX KLIDE 40");
        Assert.True(cfix.Success, cfix.Message);
        CommandResult capp = engine.SendCommand(aircraft.Callsign, "CAPP I30L");
        Assert.True(capp.Success, capp.Message);
        InterceptCoursePhase intercept = Assert.IsType<InterceptCoursePhase>(aircraft.Phases?.CurrentPhase);
        ApproachNavigationPhase nav = Assert.Single(aircraft.Phases!.Phases.OfType<ApproachNavigationPhase>());

        double worstOffVectorDeg = 0.0;
        double? atKlide = null;
        for (int t = 0; (t < 1800) && (atKlide is null); t++)
        {
            engine.TickOneSecond();
            AssertNeverViaBored(aircraft);
            if (intercept.Status == PhaseStatus.Active)
            {
                // The declination is read once the engine has placed the aircraft.
                TrueHeading vectorTrue = vector.ToTrue(aircraft.Declination);
                worstOffVectorDeg = Math.Max(worstOffVectorDeg, aircraft.TrueTrack.AbsAngleTo(vectorTrue));
            }

            if (nav.CurrentFixIndex > 0)
            {
                atKlide = aircraft.Altitude;
            }
        }

        Assert.Equal(PhaseStatus.Completed, intercept.Status);
        Assert.True(worstOffVectorDeg <= 3.0, $"the track left the vector by {worstOffVectorDeg:F1} degrees before the capture");
        Assert.True(atKlide is not null, "the aircraft never sequenced KLIDE");
        Assert.InRange(atKlide.Value, 3800.0, 4200.0);
    }

    /// <summary>
    /// A guard near KLIDE: a vector predicted to meet the localizer 0.3 NM outside KLIDE, with a 30 kt wind blowing down
    /// the localizer, keeps the KLIDE crossing, and once on the localizer the aircraft never turns back to KLIDE.
    /// </summary>
    [Fact]
    public void Capp_JoinJustOutsideKlide_NeverTurnsBackToIt()
    {
        (SimulationEngine engine, AircraftState aircraft, TrueHeading course) = OnTheVectorMeetingTheLocalizer(insideKlideNm: -0.3, windKts: 30);
        CommandResult cfix = engine.SendCommand(aircraft.Callsign, "CFIX KLIDE 40");
        Assert.True(cfix.Success, cfix.Message);
        CommandResult capp = engine.SendCommand(aircraft.Callsign, "CAPP I30L");
        Assert.True(capp.Success, capp.Message);
        Assert.Contains(aircraft.Phases!.Phases.OfType<ApproachNavigationPhase>(), n => n.Fixes[0].Name == "KLIDE");

        double worstDeg = WorstOffCourseAfterJoiningDeg(engine, aircraft, course);

        Assert.True(worstDeg <= 30.0, $"the aircraft turned {worstDeg:F0} degrees off the localizer after joining it");
    }

    /// <summary>
    /// A CAPP whose approach navigation keeps the KLIDE crossing, with the aircraft already on the localizer half a mile
    /// past KLIDE when the intercept completes: KLIDE is sequenced at the start, and the track never leaves the localizer.
    /// </summary>
    [Fact]
    public void Capp_JoinAlreadyPastKlide_SequencesKlideWithoutATurnBack()
    {
        (SimulationEngine engine, AircraftState aircraft, TrueHeading course) = OnTheVectorMeetingTheLocalizer(insideKlideNm: -3.0, windKts: 0);
        CommandResult cfix = engine.SendCommand(aircraft.Callsign, "CFIX KLIDE 40");
        Assert.True(cfix.Success, cfix.Message);
        CommandResult capp = engine.SendCommand(aircraft.Callsign, "CAPP I30L");
        Assert.True(capp.Success, capp.Message);
        InterceptCoursePhase intercept = Assert.IsType<InterceptCoursePhase>(aircraft.Phases?.CurrentPhase);
        ApproachNavigationPhase nav = Assert.Single(aircraft.Phases!.Phases.OfType<ApproachNavigationPhase>());
        Assert.Equal("KLIDE", nav.Fixes[0].Name);

        (double Lat, double Lon) klide = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition("KLIDE"));
        aircraft.Position = GeoMath.ProjectPoint(new LatLon(klide.Lat, klide.Lon), course, 0.5);
        aircraft.TrueHeading = course;
        aircraft.TrueTrack = course;
        TickUntil(engine, () => intercept.Status != PhaseStatus.Active, 60);
        Assert.Equal(PhaseStatus.Completed, intercept.Status);

        double worstDeg = 0.0;
        for (int t = 0; t < 90; t++)
        {
            engine.TickOneSecond();
            worstDeg = Math.Max(worstDeg, aircraft.TrueTrack.AbsAngleTo(course));
        }

        Assert.True(nav.CurrentFixIndex > 0, "KLIDE, behind the aircraft, was not sequenced");
        Assert.True(worstDeg <= 10.0, $"the track left the localizer by {worstDeg:F0} degrees");
    }

    /// <summary>
    /// A vector meeting the localizer two miles inside KLIDE drops the KLIDE crossing, with a log line naming it, and the
    /// aircraft never turns back to KLIDE.
    /// </summary>
    [Fact]
    public void Capp_OnVectorMeetingTheLocalizerInsideKlide_DropsTheKlideCrossing()
    {
        (SimulationEngine engine, AircraftState aircraft, TrueHeading course) = OnTheVectorMeetingTheLocalizer(insideKlideNm: 2.0, windKts: 0);
        CommandResult cfix = engine.SendCommand(aircraft.Callsign, "CFIX KLIDE 40");
        Assert.True(cfix.Success, cfix.Message);
        var log = new InformationLogCapture();
        SimLog.InitializeForTest(LoggerFactory.Create(builder => builder.AddProvider(log).SetMinimumLevel(LogLevel.Information)));
        CommandResult capp = engine.SendCommand(aircraft.Callsign, "CAPP I30L");
        Assert.True(capp.Success, capp.Message);

        Assert.IsType<InterceptCoursePhase>(aircraft.Phases?.CurrentPhase);
        Assert.DoesNotContain(aircraft.Phases!.Phases.OfType<ApproachNavigationPhase>(), n => !n.IsMissedApproach);
        Assert.Contains(log.Lines, l => l.Contains("crossing at KLIDE dropped", StringComparison.Ordinal));
        double worstDeg = WorstOffCourseAfterJoiningDeg(engine, aircraft, course);
        // A capped vectored join overshoots and corrects back across the localizer (YAAT-3223); turning back to KLIDE would be far past 45 degrees.
        Assert.True(worstDeg <= 45.0, $"the aircraft turned {worstDeg:F0} degrees off the localizer after joining it");
    }

    /// <summary>
    /// N71MB on the 250 vector, six miles short of where it meets the I30L localizer <paramref name="insideKlideNm"/> inside
    /// KLIDE (negative: outside), with a wind of <paramref name="windKts"/> blowing down the localizer; and the localizer's
    /// course, KLIDE to ZULUP.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft, TrueHeading Course) OnTheVectorMeetingTheLocalizer(
        double insideKlideNm,
        double windKts
    )
    {
        AircraftState aircraft = N71mb();
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        SimulationEngine engine = NewEngine();
        engine.World.AddAircraft(aircraft);
        engine.TickOneSecond();
        (double Lat, double Lon) klidePos = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition("KLIDE"));
        (double Lat, double Lon) zulupPos = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition("ZULUP"));
        var klide = new LatLon(klidePos.Lat, klidePos.Lon);
        var course = new TrueHeading(GeoMath.BearingTo(klide, new LatLon(zulupPos.Lat, zulupPos.Lon)));
        LatLon meeting =
            (insideKlideNm >= 0)
                ? GeoMath.ProjectPoint(klide, course, insideKlideNm)
                : GeoMath.ProjectPoint(klide, course.ToReciprocal(), -insideKlideNm);
        var vector = new MagneticHeading(250);
        TrueHeading vectorTrue = vector.ToTrue(aircraft.Declination);
        aircraft.Position = GeoMath.ProjectPoint(meeting, vectorTrue.ToReciprocal(), 6.0);
        aircraft.TrueHeading = vectorTrue;
        aircraft.Targets.AssignedMagneticHeading = vector;
        if (windKts > 0)
        {
            double fromMagnetic = course.ToReciprocal().ToMagnetic(aircraft.Declination).Degrees;
            engine.World.Weather = new WeatherProfile
            {
                WindLayers =
                [
                    new WindLayer
                    {
                        Altitude = 6000,
                        Direction = fromMagnetic,
                        Speed = windKts,
                    },
                ],
            };
        }

        return (engine, aircraft, course);
    }

    /// <summary>
    /// Flies the intercept to its capture, then four minutes on: the largest track error off <paramref name="course"/> once
    /// the track has first come within 10 degrees of it.
    /// </summary>
    private static double WorstOffCourseAfterJoiningDeg(SimulationEngine engine, AircraftState aircraft, TrueHeading course)
    {
        InterceptCoursePhase intercept = Assert.IsType<InterceptCoursePhase>(aircraft.Phases?.CurrentPhase);
        TickUntil(engine, () => intercept.Status != PhaseStatus.Active, 900);
        Assert.Equal(PhaseStatus.Completed, intercept.Status);
        bool joined = false;
        double worstDeg = 0.0;
        for (int t = 0; t < 240; t++)
        {
            engine.TickOneSecond();
            double offDeg = aircraft.TrueTrack.AbsAngleTo(course);
            joined |= offDeg <= 10.0;
            if (joined)
            {
                worstDeg = Math.Max(worstDeg, offDeg);
            }
        }

        Assert.True(joined, "the track never came within 10 degrees of the localizer");
        return worstDeg;
    }

    /// <summary>Captures the Information-level and higher lines SimLog emits while installed.</summary>
    private sealed class InformationLogCapture : ILoggerProvider, ILogger
    {
        private readonly List<string> _lines = [];

        public IReadOnlyList<string> Lines
        {
            get
            {
                lock (_lines)
                {
                    return [.. _lines];
                }
            }
        }

        ILogger ILoggerProvider.CreateLogger(string categoryName) => this;

        IDisposable? ILogger.BeginScope<TState>(TState state) => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                lock (_lines)
                {
                    _lines.Add(formatter(state, exception));
                }
            }
        }

        public void Dispose() { }
    }

    private static void AssertNeverViaBored(AircraftState aircraft)
    {
        IEnumerable<string> names = aircraft
            .Targets.NavigationRoute.Select(t => t.Name)
            .Concat(aircraft.Phases?.Phases.OfType<ApproachNavigationPhase>().SelectMany(n => n.Fixes).Select(f => f.Name) ?? []);
        Assert.DoesNotContain("BORED", names);
        Assert.DoesNotContain("SWIGS", names);
    }

    /// <summary>
    /// A CAPP out of a hold at the IAF onto the transition that begins there leaves the IAF on the approach's route, so the
    /// on-route check finds it before the passed list: a CFIX at the IAF is accepted.
    /// </summary>
    [Fact]
    public void HoldAtTheIaf_CappStartingThere_CfixAtTheIaf_IsAccepted()
    {
        AircraftState aircraft = N71mb();
        aircraft.FlightPlan.Route = "DEZRT2 MVA GYLET STUBL KLIDE";
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        SimulationEngine engine = NewEngine();
        engine.World.AddAircraft(aircraft);
        CommandResult hold = engine.SendCommand(aircraft.Callsign, "HOLDP KLIDE 290 1M R");
        Assert.True(hold.Success, hold.Message);
        TickUntil(engine, () => (aircraft.Phases?.CurrentPhase is HoldingPatternPhase) && (aircraft.Targets.NavigationRoute.Count == 0), 1800);

        CommandResult capp = engine.SendCommand(aircraft.Callsign, "CAPP I30L");
        Assert.True(capp.Success, capp.Message);
        ApproachNavigationPhase nav = Assert.Single(aircraft.Phases!.Phases.OfType<ApproachNavigationPhase>());
        Assert.Equal("KLIDE", nav.Fixes[0].Name);

        CommandResult cfix = engine.SendCommand(aircraft.Callsign, "CFIX KLIDE 040");

        Assert.True(cfix.Success, cfix.Message);
    }

    private static CifpApproachProcedure KsjcI30l()
    {
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure? procedure = NavigationDatabase.Instance.GetApproach("KSJC", "I30L");
        Assert.NotNull(procedure);
        Assert.True(procedure.Transitions.ContainsKey("BORED"), "fixture: I30L has the BORED transition");
        Assert.True(procedure.Transitions.ContainsKey("KLIDE"), "fixture: I30L has the KLIDE transition");
        return procedure;
    }

    private static AircraftState N71mb()
    {
        TestVnasData.EnsureInitialized();
        var aircraft = new AircraftState
        {
            Callsign = "N71MB",
            AircraftType = "C25B",
            TrueHeading = new TrueHeading(262.5),
            Altitude = 6000,
            IndicatedAirspeed = 210,
            Position = new LatLon(37.0620, -121.4757),
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KSLC",
                Destination = "KSJC",
                Route = "DEZRT2 MVA GYLET STUBL RAZRR5",
            },
        };
        aircraft.Targets.AssignedAltitude = 6000;
        aircraft.Targets.TargetAltitude = 6000;
        aircraft.Approach.Expected = "I30L";
        return aircraft;
    }

    private static SimulationEngine NewEngine() =>
        new(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "capp-iaf-hold",
                ScenarioName = "capp iaf hold",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "SJC",
                CommandRunDelayMinSeconds = 0,
                CommandRunDelayMaxSeconds = 0,
            },
        };

    private static void TickUntil(SimulationEngine engine, Func<bool> done, int maxSeconds)
    {
        for (int t = 0; t < maxSeconds && !done(); t++)
        {
            engine.TickOneSecond();
        }

        Assert.True(done(), $"the condition did not hold within {maxSeconds} s");
    }

    private static void Dispatch(AircraftState aircraft, string text, DispatchContext ctx)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess, $"parse failed for '{text}': {parsed.Reason}");
        CommandResult result = CommandDispatcher.DispatchCompound(parsed.Value!, aircraft, ctx);
        Assert.True(result.Success, $"'{text}' was refused: {result.Message}");
    }
}
