using Yaat.ControllerAi.Picture;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>A departure judged behind other traffic, with what every leader row is measured against.</summary>
/// <param name="Aircraft">The departure.</param>
/// <param name="Start">Where its roll starts.</param>
/// <param name="Pavements">The runway in use and its close parallels (<see cref="OppositeDirection.PavementsOf"/>).</param>
/// <param name="Inputs">The runway, the world and the time.</param>
internal sealed record JudgedDeparture(AircraftState Aircraft, RollStart Start, IReadOnlyList<RunwayInfo> Pavements, GateInputs Inputs)
{
    /// <summary><paramref name="departure"/> off the runway of <paramref name="inputs"/>.</summary>
    public static JudgedDeparture Of(AircraftState departure, GateInputs inputs) =>
        new(departure, RollStart.Of(departure, inputs), OppositeDirection.PavementsOf(inputs), inputs);
}

/// <summary>
/// Fills the core's leader rows: which departures another aircraft made or is cleared for on the runway in use and its parallels, how those
/// lie to the judged departure's, and whether it is ahead on the runway or uses it from the other end. For an arrival it fills what comes
/// from the other end.
/// </summary>
internal static class LeaderRows
{
    /// <summary>The row of <paramref name="other"/>; null when it says nothing the core reads.</summary>
    /// <param name="other">The other aircraft.</param>
    /// <param name="kind">How it uses the runway in use (<see cref="RunwaySurface.KindOf"/>).</param>
    /// <param name="departure">The judged departure.</param>
    public static LeaderRow? Of(AircraftState other, RunwayUseKind? kind, JudgedDeparture departure)
    {
        GateInputs inputs = departure.Inputs;
        var row = new LeaderRow
        {
            Wake = WakeOf(other, departure),
            UsesFromOtherEnd = OppositeDirection.UseBy(other, departure.Pavements, inputs),
            Ahead = DepartureSpacing.IsDepartureAhead(other, kind, inputs)
                ? DepartureSpacing.SpacingOf(other, departure.Aircraft, departure.Start, inputs)
                : null,
        };
        bool leaves = row.Wake is not { Awaited: null, AwaitedFromOtherEnd: null, Departed: null };
        return (leaves || (row.UsesFromOtherEnd != OtherEndUse.None) || (row.Ahead is not null)) ? row : null;
    }

    /// <summary>
    /// The row of <paramref name="other"/> as an arrival to the runway in use sees it: its use of that runway or a close parallel from the
    /// other end, and the departure it is cleared for or made there. The flight paths of a close parallel are taken to cross. It has no
    /// spacing as a departure ahead. Null when it says nothing the core reads.
    /// </summary>
    /// <param name="other">The other aircraft.</param>
    /// <param name="arrival">The judged arrival.</param>
    /// <param name="pavements">The runway in use and its close parallels (<see cref="OppositeDirection.PavementsOf"/>).</param>
    /// <param name="inputs">The runway, the world and the time.</param>
    public static LeaderRow? ForArrival(AircraftState other, AircraftState arrival, IReadOnlyList<RunwayInfo> pavements, GateInputs inputs)
    {
        OtherEndUse use = OppositeDirection.UseBy(other, pavements, inputs);
        LeaderRunway? awaited = OppositeDirection.AwaitedBy(other, pavements) is { } otherEnd ? HeadOn(otherEnd, inputs.Runway, _ => true) : null;
        LeaderDeparture? departed =
            LeadDeparture.MadeBy(other, inputs) is { } made
            && pavements.Any(pavement => GateTraffic.IsSamePavement(pavement, made.Runway))
            && OppositeDirection.IsOtherEnd(made.Runway, inputs)
                ? FromOtherEnd(other, made, inputs.Runway, _ => true)
                : null;
        if ((use == OtherEndUse.None) && (awaited is null) && (departed is null))
        {
            return null;
        }

        return new LeaderRow
        {
            Wake = new LeaderWake
            {
                AircraftId = other.Callsign,
                Category = CoreCategories.Of(RunwayDepartureSeparation.CwtCategoryOf(other.AircraftType)),
                DepartureCategory = CoreCategories.Of(RunwayDepartureSeparation.CwtCategoryOf(arrival.AircraftType)),
                FromIntersection = false,
                Awaited = null,
                AwaitedFromOtherEnd = awaited,
                Departed = departed,
            },
            UsesFromOtherEnd = use,
            Ahead = null,
        };
    }

    /// <summary>What the wake turbulence rules read of <paramref name="other"/>, a departure or not.</summary>
    /// <param name="other">The other aircraft.</param>
    /// <param name="departure">The judged departure.</param>
    public static LeaderWake WakeOf(AircraftState other, JudgedDeparture departure)
    {
        GateInputs inputs = departure.Inputs;
        return new LeaderWake
        {
            AircraftId = other.Callsign,
            Category = CoreCategories.Of(RunwayDepartureSeparation.CwtCategoryOf(other.AircraftType)),
            DepartureCategory = CoreCategories.Of(RunwayDepartureSeparation.CwtCategoryOf(departure.Aircraft.AircraftType)),
            FromIntersection = departure.Start.IsFromIntersection(inputs.Runway),
            Awaited = LeadDeparture.AwaitedBy(other, departure.Pavements, inputs) is { } awaited ? SameDirection(other, awaited, departure) : null,
            AwaitedFromOtherEnd = OppositeDirection.AwaitedBy(other, departure.Pavements) is { } otherEnd
                ? HeadOn(otherEnd, inputs.Runway, own => PathsCross(other, own, departure))
                : null,
            Departed = DepartedBy(other, departure),
        };
    }

    /// <summary>The departure <paramref name="other"/> made from the runway in use, either end, or from a parallel; null when it made none.</summary>
    private static LeaderDeparture? DepartedBy(AircraftState other, JudgedDeparture departure)
    {
        if (LeadDeparture.MadeBy(other, departure.Inputs) is not { } made)
        {
            return null;
        }

        if (OppositeDirection.IsOtherEnd(made.Runway, departure.Inputs))
        {
            return FromOtherEnd(other, made, departure.Inputs.Runway, own => PathsCross(other, own, departure));
        }

        return SameDirection(other, made, departure) is { } runway
            ? new LeaderDeparture(runway, FromOtherEnd: false, made.RollStartedAtSeconds, made.AirborneAtSeconds)
            : null;
    }

    /// <summary>
    /// The departure <paramref name="made"/> from the other end of <paramref name="runway"/> or of a parallel. Only a recorded one counts:
    /// an aircraft still over a runway with no record is using it.
    /// </summary>
    private static LeaderDeparture? FromOtherEnd(AircraftState other, LeadDeparture made, RunwayInfo runway, Func<RunwayInfo, bool> pathsCross) =>
        other.LastRunwayUse is null or { IsBrokenOff: true }
            ? null
            : new LeaderDeparture(HeadOn(made.Runway, runway, pathsCross), FromOtherEnd: true, made.RollStartedAtSeconds, made.AirborneAtSeconds);

    /// <summary>
    /// How the runway and start of <paramref name="lead"/> lie; null when its runway is neither the one in use, from the same end, nor
    /// parallel.
    /// </summary>
    private static LeaderRunway? SameDirection(AircraftState other, LeadDeparture lead, JudgedDeparture departure)
    {
        RunwayInfo runway = departure.Inputs.Runway;
        bool startsApart = RollStart.AreApart(lead.Runway, lead.RollStartedAlongFt, runway, departure.Start.AlongFt);
        if (GateTraffic.IsSamePavement(lead.Runway, runway))
        {
            return lead.Runway.IsActiveEnd(runway.Designator) ? OnTheRunwayInUse(startsApart) : null;
        }

        return RunwayGeometry.AreParallelRunways(lead.Runway, runway)
            ? new LeaderRunway(
                SamePavement: false,
                OppositeDirection.SeparationFt(lead.Runway, runway),
                PathsCross(other, lead.Runway, departure),
                startsApart,
                ThresholdsOffset: RollStart.AreApart(lead.Runway, 0, runway, 0)
            )
            : null;
    }

    /// <summary>
    /// How <paramref name="own"/>, the other end of <paramref name="runway"/>, the runway in use, or of a parallel, lies;
    /// <paramref name="pathsCross"/> is asked for a parallel only.
    /// </summary>
    private static LeaderRunway HeadOn(RunwayInfo own, RunwayInfo runway, Func<RunwayInfo, bool> pathsCross) =>
        GateTraffic.IsSamePavement(own, runway)
            ? OnTheRunwayInUse(startsApart: true)
            : new LeaderRunway(
                SamePavement: false,
                OppositeDirection.SeparationFt(runway, own),
                pathsCross(own),
                StartsApart: true,
                ThresholdsOffset: false
            );

    private static LeaderRunway OnTheRunwayInUse(bool startsApart) =>
        new(SamePavement: true, CentrelineFt: 0, PathsCross: true, startsApart, ThresholdsOffset: false);

    private static bool PathsCross(AircraftState other, RunwayInfo own, JudgedDeparture departure) =>
        DepartureTurn.PathsCross(other, own, departure.Aircraft, departure.Inputs.Runway, departure.Inputs.Intended);
}
