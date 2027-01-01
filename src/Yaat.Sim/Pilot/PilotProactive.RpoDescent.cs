using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Pilot;

public static partial class PilotProactive
{
    /// <summary>The longest time before it is on its profile at which a pilot says it is approaching the top of descent.</summary>
    private const double RpoApproachingTopOfDescentSeconds = 60.0;

    /// <summary>How far below the altitude of its last line a level aircraft has been stepped down.</summary>
    private const double RpoSteppedDownFt = 500.0;

    /// <summary>
    /// In an RPO room with <see cref="SimScenarioState.PilotsSayWhenToDescend"/> on, an IFR arrival tells the instructor it
    /// needs to start down, so that a lower altitude can be asked for: once when it will be on its descent profile
    /// (<see cref="DescentProfileFt"/>) within <see cref="RpoApproachingTopOfDescentSeconds"/>, and once past it, by the
    /// margins and under the vetoes of the solo request (<see cref="ShouldNotAskForLower"/>). It records no pending request
    /// and neither reads nor writes the solo request's memory. Its own is <see cref="AircraftState.RpoDescentPrompt"/>,
    /// which starts afresh once the aircraft has been stepped down and has levelled.
    /// </summary>
    public static void TickRpoDescentPrompt(AircraftState aircraft, SimScenarioState scenario, Func<string, LatLon?> airportLookup)
    {
        if (!scenario.PilotsSayWhenToDescend || scenario.SoloTrainingMode)
        {
            return;
        }

        StartAfreshAfterStepDown(aircraft);
        if (DueRpoDescentLine(aircraft, scenario, airportLookup) is { } line)
        {
            SayRpoDescentLine(aircraft, scenario, line);
        }
    }

    /// <summary>
    /// Forgets the lines of the descent just flown once the aircraft is level <see cref="RpoSteppedDownFt"/> or more below
    /// where it said the last one, with no further descent authorised.
    /// </summary>
    private static void StartAfreshAfterStepDown(AircraftState aircraft)
    {
        if (
            (aircraft.RpoDescentPrompt is { Said: not RpoDescentPromptLine.None } memory)
            && (aircraft.Altitude <= (memory.SaidAtAltitudeFt - RpoSteppedDownFt))
            && IsLevelWhereItIsGoing(aircraft)
            && !DescentAuthorized(aircraft)
        )
        {
            aircraft.RpoDescentPrompt = memory with { Said = RpoDescentPromptLine.None, SteppedDown = true };
        }
    }

    /// <summary>
    /// Level at its assigned altitude, or at the one it is flying to with none assigned, so that a pause in a descent does
    /// not count.
    /// </summary>
    private static bool IsLevelWhereItIsGoing(AircraftState aircraft) =>
        IsLevel(aircraft)
        && (
            ((aircraft.Targets.AssignedAltitude ?? aircraft.Targets.TargetAltitude) is not { } goal)
            || (Math.Abs(aircraft.Altitude - goal) <= FlightPhysics.AltitudeSnapFt)
        );

    /// <summary>
    /// A fix's altitude as a limit from above (at, at or below, or a window's upper value) where it is under
    /// <paramref name="ceilingFt"/>, else null. An "at or above" floor asks for no descent.
    /// </summary>
    private static int? UpperBoundBelow(CifpAltitudeRestriction? altitude, double ceilingFt) =>
        altitude
            is { Type: CifpAltitudeRestrictionType.At or CifpAltitudeRestrictionType.AtOrBelow or CifpAltitudeRestrictionType.Between } restriction
        && (restriction.Altitude1Ft < ceilingFt)
            ? restriction.Altitude1Ft
            : null;

    /// <summary>Whether the fix carries a controller's crossing that takes an aircraft at <paramref name="altitudeFt"/> down.</summary>
    private static bool IsCrossingDown(NavigationTarget fix, double altitudeFt) => IsCrossingDown(fix.AltitudeRestriction, altitudeFt);

    private static bool IsCrossingDown(CifpAltitudeRestriction? crossing, double altitudeFt) =>
        (crossing?.Source == CifpAltitudeRestrictionSource.Atc) && (UpperBoundBelow(crossing, altitudeFt - FlightPhysics.AltitudeSnapFt) is not null);

    /// <summary>
    /// Whether <paramref name="command"/>, a controller's crossing (a CFIX, or a direct with altitudes), takes an aircraft at
    /// <paramref name="altitudeFt"/> down, as <see cref="IsCrossingDown(NavigationTarget, double)"/> judges it once it is on
    /// the route. Null for any other command.
    /// </summary>
    internal static bool? CrossesDown(ParsedCommand command, double altitudeFt) =>
        command switch
        {
            CrossFixCommand cross => IsCrossingDown(FlightCommandHandler.ToAltitudeRestriction(cross.Altitude, cross.AltType), altitudeFt),
            ConstrainedForceDirectToCommand direct => AnyCrossingDown(direct, altitudeFt),
            _ => null,
        };

    private static bool AnyCrossingDown(ConstrainedForceDirectToCommand direct, double altitudeFt)
    {
        foreach (ConstrainedFixAltitude at in direct.AltitudeConstraints.Values)
        {
            if (IsCrossingDown(FlightCommandHandler.ToAltitudeRestriction(at.AltitudeFt, at.AltType), altitudeFt))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasDeferredVerticalCommand(AircraftState aircraft)
    {
        foreach (DeferredDispatch deferred in aircraft.DeferredDispatches)
        {
            foreach (ParsedBlock block in deferred.Payload.Blocks)
            {
                if (AnyVertical(block.Commands, aircraft.Altitude))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a command here sets an altitude, a crossing counting only when it takes the aircraft down. A loop rather than
    /// a predicate, since every arrival is asked each second and a capturing one would allocate.
    /// </summary>
    private static bool AnyVertical(List<ParsedCommand> commands, double altitudeFt)
    {
        foreach (ParsedCommand command in commands)
        {
            bool vertical = (CommandDescriber.GetQueuedCommandDimension(command) & CommandDimension.Vertical) != CommandDimension.None;
            if (CrossesDown(command, altitudeFt) ?? vertical)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The line an airborne IFR arrival with a reason to ask has due now, or null.</summary>
    private static RpoDescentPromptLine? DueRpoDescentLine(AircraftState aircraft, SimScenarioState scenario, Func<string, LatLon?> airportLookup)
    {
        if (aircraft.IsOnGround || aircraft.FlightPlan.IsVfr || ShouldNotAskForLower(aircraft, scenario.StudentPosition, airportLookup))
        {
            return null;
        }

        return ResolveDescentDestination(aircraft, airportLookup) is { } destination ? NextRpoDescentLine(aircraft, destination) : null;
    }

    private static void SayRpoDescentLine(AircraftState aircraft, SimScenarioState scenario, RpoDescentPromptLine line)
    {
        bool steppedDown = aircraft.RpoDescentPrompt?.SteppedDown ?? false;
        aircraft.RpoDescentPrompt = new RpoDescentPrompt(line, aircraft.Altitude, steppedDown);
        string? facilityCallName = IsRadarStudent(scenario.StudentPositionType) ? StudentRadarFacilityCallName(scenario) : null;
        Log.SaysItNeedsLower(aircraft.Callsign, line, aircraft.Altitude);
        PilotSpeechText speech = PilotResponder.BuildRpoDescentPrompt(aircraft, line, facilityCallName);
        PilotResponder.RouteRpoTransmission(aircraft, scenario.SoloTrainingMode, scenario.RpoShowPilotSpeech, speech);
    }

    /// <summary>The line due now, or null: past the top of descent may come without the line before it, never the other way.</summary>
    private static RpoDescentPromptLine? NextRpoDescentLine(AircraftState aircraft, (LatLon Position, double ElevationFt) destination)
    {
        RpoDescentPromptLine said = aircraft.RpoDescentPrompt?.Said ?? RpoDescentPromptLine.None;
        if (said == RpoDescentPromptLine.Past)
        {
            return null;
        }

        double aboveFt = aircraft.Altitude - DescentProfileFt(aircraft, destination.Position, destination.ElevationFt, 0.0);
        if (aboveFt >= RpoPastMarginFt(aircraft))
        {
            return RpoDescentPromptLine.Past;
        }

        bool approaching = (said == RpoDescentPromptLine.None) && (aboveFt < 0.0) && IsOnProfileWithinAMinute(aircraft, destination);
        return approaching ? RpoDescentPromptLine.Ahead : null;
    }

    /// <summary>How far above the profile the aircraft is past its top of descent: the wider margin once it has been stepped down.</summary>
    private static double RpoPastMarginFt(AircraftState aircraft) =>
        aircraft.RpoDescentPrompt is { SteppedDown: true } ? StepDownRequestAboveProfileFt : FirstRequestAboveProfileFt;

    /// <summary>
    /// Whether level flight at the present ground speed puts the aircraft on its profile within
    /// <see cref="RpoApproachingTopOfDescentSeconds"/>. The distance is measured along the route, so there is none to tell
    /// on an assigned heading or with no route.
    /// </summary>
    private static bool IsOnProfileWithinAMinute(AircraftState aircraft, (LatLon Position, double ElevationFt) destination)
    {
        if ((aircraft.Targets.AssignedMagneticHeading is not null) || (aircraft.Targets.NavigationRoute.Count == 0))
        {
            return false;
        }

        double flownNm = aircraft.GroundSpeed * RpoApproachingTopOfDescentSeconds / 3600.0;
        return aircraft.Altitude >= DescentProfileFt(aircraft, destination.Position, destination.ElevationFt, flownNm);
    }
}

public static partial class PilotResponder
{
    /// <summary>
    /// A pilot's line to an RPO room that it needs to start down. Terminal <c>"request lower, approaching top of
    /// descent."</c> or <c>"request lower, past top of descent."</c>; spoken as <see cref="BuildDescentRequest"/> speaks,
    /// with no facility name when <paramref name="facilityCallName"/> is null.
    /// </summary>
    internal static PilotSpeechText BuildRpoDescentPrompt(AircraftState aircraft, RpoDescentPromptLine line, string? facilityCallName)
    {
        string where = (line == RpoDescentPromptLine.Ahead) ? "approaching" : "past";
        string facility = (facilityCallName is null) ? "" : $"{CleanFacilityCallName(facilityCallName, "approach")}, ";
        return new PilotSpeechText($"request lower, {where} top of descent.", $"{facility}{SpokenOwnCallsign(aircraft)}, request lower.");
    }
}

internal static partial class PilotProactiveLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: RPO descent line {Line} at {Altitude:F0} ft")]
    internal static partial void SaysItNeedsLower(this ILogger logger, string callsign, RpoDescentPromptLine line, double altitude);
}
