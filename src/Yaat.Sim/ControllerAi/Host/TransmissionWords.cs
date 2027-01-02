using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>
/// The words an AI position says for a command it is about to give, made from the aircraft as it stands: gathers what
/// <see cref="ControllerSpeech"/> needs beyond the command. A host asks before it dispatches the command, since the dispatch
/// changes what the words are read from (the stand a push leaves, the bar a crossing clears, the first transmission).
/// </summary>
public static class TransmissionWords
{
    private static readonly ILogger Log = SimLog.CreateLogger("TransmissionWords");

    private static readonly RunwaysOnTheWay NothingAhead = new([], null);

    /// <summary>What a <c>CROSS</c> says beyond the runway it names (<see cref="ControllerSpeechContext"/>).</summary>
    private sealed record CrossingAhead(string? Taxiway, IReadOnlyList<string> ClearedRunways, string? HoldShort)
    {
        public static CrossingAhead Unknown { get; } = new(null, [], null);
    }

    /// <summary>The traffic a taxi was told to wait for, and which way it was told.</summary>
    private sealed record Wait(TaxiConditionForm Form, string Callsign);

    /// <summary>The command a canonical text says, and the traffic it waits for; null when it waits for none.</summary>
    private sealed record Shape(ParsedCommand Command, Wait? Wait);

    /// <summary>Where a request finds its aircraft.</summary>
    private sealed record Setting(SimulationEngine Engine, SimScenarioState Scenario, AiCommandRequest Request, AircraftState Aircraft)
    {
        public AirportGroundLayout? Layout => Aircraft.Ground.Layout ?? Engine.ResolveGroundLayout(Aircraft);
    }

    /// <summary>
    /// What the position says for <paramref name="request"/>. Null when the command has no words, for a taxi given to an aircraft
    /// still in its landing phase (it is installed another way, so its route is not known here), and when the words cannot be made,
    /// which is logged. Changes nothing in <paramref name="engine"/>.
    /// </summary>
    public static PilotSpeechText? For(SimulationEngine engine, AiCommandRequest request)
    {
        try
        {
            return Said(engine, request);
        }
        catch (Exception ex)
        {
            Log.NoWords(ex, request.From.Callsign, request.Canonical, request.Callsign);
            return null;
        }
    }

    private static PilotSpeechText? Said(SimulationEngine engine, AiCommandRequest request)
    {
        SimScenarioState scenario = engine.Scenario ?? throw new InvalidOperationException("no scenario is loaded");
        AircraftState aircraft =
            engine.FindAircraft(request.Callsign) ?? throw new InvalidOperationException($"there is no aircraft {request.Callsign}");
        if (ShapeOf(request.Canonical) is not { } shape)
        {
            return null;
        }

        if ((shape.Command is TaxiCommand) && (aircraft.Phases?.CurrentPhase is LandingPhase))
        {
            return null;
        }

        return ControllerSpeech.Say(shape.Command, ContextOf(new Setting(engine, scenario, request, aircraft), shape));
    }

    /// <summary>
    /// What the words can say of <paramref name="canonical"/>: one command, or a <c>TAXI</c> that waits for traffic. Null for anything
    /// else, since words that drop a part of it would tell the crew something other than what it was given.
    /// </summary>
    private static Shape? ShapeOf(string canonical) =>
        CommandParser.ParseCompound(canonical).Value is not { Blocks: [{ } block] }
            ? null
            : block switch
            {
                { Condition: null, Commands: [{ } only] } => new Shape(only, null),
                { Condition: null, Commands: [TaxiCommand taxi, GiveWayCommand { Location: null } after] } => new Shape(
                    taxi,
                    new Wait(TaxiConditionForm.GiveWay, after.TargetCallsign)
                ),
                { Condition: GiveWayCondition before, Commands: [TaxiCommand taxi] } => new Shape(
                    taxi,
                    new Wait(TaxiConditionForm.Behind, before.TargetCallsign)
                ),
                _ => null,
            };

    /// <summary>The traffic as it is now: a crew is told where it is and moves when the words are said.</summary>
    private static TaxiCondition? ConditionOf(Setting setting, Wait? wait)
    {
        if (wait is null)
        {
            return null;
        }

        AircraftState traffic =
            setting.Engine.FindAircraft(wait.Callsign) ?? throw new InvalidOperationException($"there is no traffic {wait.Callsign}");
        AirportGroundLayout layout = setting.Layout ?? throw new InvalidOperationException("the aircraft is on no airport layout");
        bool taxiing = !GroundWaitChain.StandsStill(traffic) && (traffic.Phases?.CurrentPhase is not (PushbackPhase or TugReleasePhase));
        return new TaxiCondition(wait.Form, GroundTrafficSaid.Seen(traffic, layout, taxiing));
    }

    private static ControllerSpeechContext ContextOf(Setting setting, Shape shape)
    {
        ParsedCommand command = shape.Command;
        AiPositionConfig from = setting.Request.From;
        bool first = !setting.Aircraft.AiSpokenToByPositionIds.Contains(from.PositionId);
        CrossingAhead crossing = (command is CrossRunwayCommand cross) ? CrossingOf(setting, cross) : CrossingAhead.Unknown;
        return new ControllerSpeechContext
        {
            Aircraft = setting.Aircraft,
            RadioName = string.IsNullOrWhiteSpace(from.RadioName) ? FacilityShortname.From(from.Callsign) : from.RadioName,
            FirstTransmission = first,
            ShortenRegistration = !first && CanShortenRegistration(setting),
            TaxiRoute = (command is TaxiCommand taxi) ? RouteOf(setting, taxi) : null,
            TaxiCondition = ConditionOf(setting, shape.Wait),
            CrossingTaxiway = crossing.Taxiway,
            CrossingClearedRunways = crossing.ClearedRunways,
            CrossingHoldShortRunway = crossing.HoldShort,
            AfterTheRelease = (command is ResumeCommand) ? AfterTheReleaseOf(setting) : NothingAhead,
            ContactTarget = (command is ContactCommand { Target: { } target }) ? ContactTargetOf(setting, target) : null,
            PushAtYourDiscretion = (command is PushbackCommand) && PushbackDiscretion.AppliesTo(setting.Aircraft, setting.Layout),
            StandbyReason = setting.Request.StandbyWords,
        };
    }

    /// <summary>
    /// Whether the position may say the registration short: the pilots' own rule (<see cref="SpokenFormDraws.CanShortenCallsign"/>)
    /// against every other callsign whose pilot talks to the position. A position past its first transmission has the aircraft in
    /// two-way communication and on its frequency.
    /// </summary>
    private static bool CanShortenRegistration(Setting setting)
    {
        string frequency = FrequencyOf(setting);
        return SpokenFormDraws.CanShortenCallsign(
            setting.Aircraft.Callsign,
            acknowledged: true,
            leftStudentFrequency: false,
            setting.Engine.World.GetSnapshot().Where(other => IsOn(other, frequency)).Select(other => other.Callsign)
        );
    }

    private static bool IsOn(AircraftState aircraft, string frequency) =>
        string.Equals(SimulationWorld.FrequencyKeyFor(aircraft.TunedPosition), frequency, StringComparison.OrdinalIgnoreCase);

    /// <summary>The frequency pilots talk to the position on: the student's when it is the student's position.</summary>
    private static string FrequencyOf(Setting setting)
    {
        AiPositionConfig from = setting.Request.From;
        bool isTheStudents = setting.Scenario.PilotContacts.Positions.Any(p => (p.PositionId == from.PositionId) && p.SharesTheStudentsCallsign);
        return SimulationWorld.FrequencyKeyFor(isTheStudents ? null : from.Identity);
    }

    /// <summary>The route the dispatch will give the aircraft, its runway crossings settled as at install.</summary>
    private static ControllerTaxiRoute RouteOf(Setting setting, TaxiCommand taxi)
    {
        AirportGroundLayout layout = setting.Layout ?? throw new InvalidOperationException("the aircraft is on no airport layout");
        SimScenarioState scenario = setting.Scenario;
        GroundCommandHandler.TaxiDispatch dispatch = TaxiInstruction.DispatchOf(scenario, setting.Engine.World);
        TaxiRoute route =
            GroundCommandHandler.ResolveTaxiRoute(setting.Aircraft, taxi, layout, dispatch)
            ?? throw new InvalidOperationException("the taxi resolves to no route");
        GroundCommandHandler.TaxiCrossings settled = GroundCommandHandler.SettleRunwayCrossings(
            setting.Aircraft,
            layout,
            route,
            new GroundCommandHandler.RunwayCrossingRules(
                scenario.AutoCrossRunwayMode,
                scenario.ActiveRunways,
                ClearsHeldCrossing: dispatch.ClearsHeldCrossing || dispatch.CrossGivenWithTaxi
            )
        );
        return new ControllerTaxiRoute(route, settled.UnsaidBars, EndChooser(setting));
    }

    private static PhraseologyVerbalizer.RunwayEndChooser EndChooser(Setting setting) =>
        new(setting.Aircraft, setting.Layout, setting.Scenario.ActiveRunways);

    /// <summary>
    /// The taxiway the crossing is at, then the runways on the route after it: those the aircraft is already cleared to cross, up to
    /// the first it must hold short of (<see cref="ControllerSpeech.RunwaysAhead"/>). The clearance covers every bar of its own
    /// runway. The departure runway's bar is one to hold short of, since a crossing clearance does not assign the runway, and is
    /// never one to cross. <see cref="CrossingAhead.Unknown"/> without a route that has the crossing.
    /// </summary>
    private static CrossingAhead CrossingOf(Setting setting, CrossRunwayCommand cross)
    {
        if ((cross.RunwayIds is not [{ } runway]) || (setting.Aircraft.ActiveOrStoredTaxiRoute is not { } route))
        {
            return CrossingAhead.Unknown;
        }

        List<HoldShortPoint> bars = [.. ControllerSpeech.InRouteOrder(route, IsRunwayBar)];
        int crossed = bars.FindIndex(bar => !bar.IsCleared && IsCrossed(bar));
        if (crossed < 0)
        {
            return CrossingAhead.Unknown;
        }

        PhraseologyVerbalizer.RunwayEndChooser chooser = EndChooser(setting);
        RunwaysOnTheWay ahead = ControllerSpeech.RunwaysAhead(
            bars.Skip(crossed + 1).Where(bar => !IsCrossed(bar) && !IsClearedDepartureBar(bar)),
            bar => PhraseologyVerbalizer.RunwayEndNamed(bar.TargetName!, [], chooser)
        );
        return new CrossingAhead(TaxiwayAt(setting, route, bars[crossed]), ahead.Cross, ahead.HoldShortOf?.Name);

        bool IsCrossed(HoldShortPoint bar) => HoldShortAnnotator.TargetMatches(bar.TargetName, runway);
    }

    /// <summary>
    /// What a release from the hold short of a taxiway the aircraft stops at next leads to: the runways after it that the aircraft is
    /// already cleared to cross, up to the first runway or taxiway it must hold short of, the departure runway's bar included, as the pilot
    /// reads it back (<see cref="GroundCommandHandler.BareResumeReadback"/>). A hold short of a spot is where the aircraft stops, and has
    /// no words here, so nothing beyond it is said. Nothing either for an aircraft under a hold: the release clears that hold alone.
    /// </summary>
    private static RunwaysOnTheWay AfterTheReleaseOf(Setting setting)
    {
        if (
            (setting.Aircraft.Ground.Hold is not null)
            || (setting.Aircraft.Ground.AssignedTaxiRoute is not { } route)
            || (TaxiRouteProgress.NextUnclearedTaxiwayHold(setting.Aircraft, setting.Layout) is not { } released)
        )
        {
            return NothingAhead;
        }

        int at = GroundCommandHandler.BarSegment(route, released.Point);
        PhraseologyVerbalizer.RunwayEndChooser chooser = EndChooser(setting);
        return ControllerSpeech.RunwaysAhead(
            ControllerSpeech
                .InRouteOrder(
                    route,
                    bar => (IsRunwayBar(bar) || ControllerSpeech.IsTaxiwayHold(bar) || IsSpotStop(bar)) && !IsClearedDepartureBar(bar)
                )
                .Where(bar => GroundCommandHandler.BarSegment(route, bar) > at)
                .TakeWhile(bar => !IsSpotStop(bar)),
            bar => PhraseologyVerbalizer.RunwayEndNamed(bar.TargetName!, [], chooser)
        );
    }

    private static bool IsRunwayBar(HoldShortPoint bar) => (bar.TargetName is { Length: > 0 }) && HoldingShortPhase.ProtectsRunway(bar);

    private static bool IsSpotStop(HoldShortPoint bar) =>
        (bar is { IsCleared: false, Reason: HoldShortReason.ExplicitHoldShort }) && HoldShortTarget.IsSpotTargetName(bar.TargetName);

    private static bool IsClearedDepartureBar(HoldShortPoint bar) => bar.IsCleared && (bar.Reason == HoldShortReason.DestinationRunway);

    /// <summary>The taxiway <paramref name="bar"/> sits on, else the one the route reaches it on.</summary>
    private static string? TaxiwayAt(Setting setting, TaxiRoute route, HoldShortPoint bar) =>
        ((setting.Layout?.Nodes.TryGetValue(bar.NodeId, out GroundNode? node) ?? false) ? RunwayHoldBars.BarTaxiwayName(node!) : null)
        ?? route.Segments.FirstOrDefault(segment => segment.ToNodeId == bar.NodeId)?.TaxiwayName;

    private static ControllerContactTarget ContactTargetOf(Setting setting, string target)
    {
        AiPositionConfig from = setting.Request.From;
        DispatchContext dispatch = setting.Engine.BuildDispatchContext(
            setting.Aircraft,
            isScenarioScripted: true,
            isControllerAi: true,
            from.Identity.FacilityId
        );
        if (ContactCommandHandler.ResolveNamedTransfer(target, setting.Aircraft, dispatch, out CommandResult? refusal) is not { } to)
        {
            throw new InvalidOperationException(refusal?.Message ?? $"{target} names no position");
        }

        // The position's own facility, not the one of its STARS sector (TransferTarget.TunedTo), which a tower shares with its TRACON.
        FacilityConfig? facility = setting.Scenario.ArtccConfig?.FindFacilityForPositionCallsign(to.Detail);
        return new ControllerContactTarget(
            to.Detail,
            to.FacilityName,
            to.FrequencyMhz ?? throw new InvalidOperationException($"{target} has no frequency"),
            string.Equals(facility?.Id, from.FacilityId, StringComparison.OrdinalIgnoreCase)
        );
    }
}

internal static partial class TransmissionWordsLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "{Position}: no words for {Canonical} to {Callsign}; it is given without them")]
    internal static partial void NoWords(this ILogger logger, Exception exception, string position, string canonical, string callsign);
}
