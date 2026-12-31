using System.Globalization;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.ControllerAi.Knowledge;

/// <summary>
/// The SOP's order of preference: the first configuration whose landing and departing runways at the airport are all
/// within their crosswind and tailwind limits is used. With no wind reported, or a variable one, which has no component,
/// that is the first of the order. When none is within limits, the configuration with the best headwind over its landing
/// runways is used, and the conflict is returned with it for the caller to file.
/// </summary>
public static class FacilityRunwayPreference
{
    /// <summary>The configuration for <paramref name="query"/>'s airport, with the conflict when it is over the limits.</summary>
    public static (RunwayUseDecision? Decision, string? Conflict) Select(
        FacilityOps ops,
        RunwayPreference preference,
        string source,
        FacilityRunwayQuery query
    )
    {
        SurfaceWind? wind = RunwayInUseResolver.SampleWind(
            query.Weather,
            query.AirportId,
            RunwayInUseResolver.WindPosition(query.Runways),
            query.MagneticModelDateUtc
        );
        SurfaceWind? judged = wind is { Variable: false } ? wind : null;
        bool wet = FacilityRunwayKnowledge.IsWet(query.Weather);
        List<Candidate> candidates = CandidatesAt(ops, preference, query.AirportId);
        string? passedOver = null;
        foreach (Candidate candidate in candidates)
        {
            if (judged is not null && (Failure(preference, query, judged, wet, candidate.Sets) is { } failure))
            {
                passedOver = $"{candidate.Name} passed over: {failure}";
                continue;
            }

            string why = passedOver is null ? "" : $"; {passedOver}";
            return (Decision(query, candidate, $"{Describe(wind)} ⇒ {candidate.Name} ({source}){why}"), null);
        }

        if (judged is null || (candidates.Count == 0))
        {
            return (null, null);
        }

        Candidate best = candidates.MaxBy(candidate => LandingHeadwind(query, judged, candidate.Sets))!;
        string conflict =
            $"{ops.FacilityId} knowledge has no configuration within limits ({Limits(preference, wet)}) for {Describe(wind)}; "
            + $"{best.Name} is used over the limits, for the best headwind on its landing runways";
        return (Decision(query, best, $"{Describe(wind)} ⇒ {best.Name}, over the limits ({source})"), conflict);
    }

    /// <summary>The order's configurations that depart something at the airport.</summary>
    private static List<Candidate> CandidatesAt(FacilityOps ops, RunwayPreference preference, string airportId)
    {
        var candidates = new List<Candidate>();
        foreach (string name in preference.Order)
        {
            RunwayConfiguration configuration =
                ops.Configuration(name) ?? throw new InvalidOperationException($"{ops.FacilityId} prefers undeclared configuration {name}");
            if (configuration.RunwaysAt(airportId) is { Departure.Count: > 0 } sets)
            {
                candidates.Add(new Candidate(configuration.Name, sets));
            }
        }

        return candidates;
    }

    private static RunwayUseDecision Decision(FacilityRunwayQuery query, Candidate candidate, string rationale) =>
        new(
            query.AirportId,
            [.. candidate.Sets.Departure.Select(RunwayIdentifier.NormalizeDesignator)],
            [.. candidate.Sets.Arrival.Select(RunwayIdentifier.NormalizeDesignator)],
            candidate.Name,
            RunwayUseSource.Knowledge,
            rationale
        );

    private static double LandingHeadwind(FacilityRunwayQuery query, SurfaceWind wind, ConfigurationRunways sets) =>
        sets
            .Arrival.Select(end => HeadingOf(query, end) is { } heading ? wind.HeadwindOn(heading) : double.NegativeInfinity)
            .DefaultIfEmpty(double.NegativeInfinity)
            .Max();

    private static double? HeadingOf(FacilityRunwayQuery query, string end) =>
        RunwayInUseResolver.PavementOf(query.Runways, end) is { } pavement
            ? RunwayInUseResolver.MagneticHeadingOf(pavement, end, query.MagneticModelDateUtc)
            : null;

    /// <summary>Why the first runway out of limits fails, or null when all of them are within.</summary>
    private static string? Failure(RunwayPreference preference, FacilityRunwayQuery query, SurfaceWind wind, bool wet, ConfigurationRunways sets)
    {
        IEnumerable<string?> landing = sets.Arrival.Select(end =>
            RunwayFailure(query, wind, end, LimitsOf(preference, preference.Waiver?.Landing, end, wet))
        );
        IEnumerable<string?> departing = sets.Departure.Select(end =>
            RunwayFailure(query, wind, end, LimitsOf(preference, preference.Waiver?.Departing, end, wet))
        );
        return landing.Concat(departing).FirstOrDefault(failure => failure is not null);
    }

    /// <summary>The limits of one runway end in one use: <paramref name="waived"/> lists the ends the waiver covers in that use.</summary>
    private static EndLimits LimitsOf(RunwayPreference preference, List<string>? waived, string end, bool wet)
    {
        RunwayWindLimits general = preference.Limits;
        string designator = RunwayIdentifier.NormalizeDesignator(end);
        bool covered = waived?.Any(w => RunwayIdentifier.NormalizeDesignator(w) == designator) == true;
        if (!covered)
        {
            return wet
                ? new EndLimits(general.CrosswindWetKt, general.TailwindWetKt, "wet")
                : new EndLimits(general.CrosswindDryKt, general.TailwindDryKt, "dry");
        }

        RunwayWaiver waiver = preference.Waiver!;
        return wet
            ? new EndLimits(general.CrosswindWetKt, waiver.TailwindWetKt, "waived wet")
            : new EndLimits(waiver.CrosswindDryKt, waiver.TailwindDryKt, "waived dry");
    }

    private static string? RunwayFailure(FacilityRunwayQuery query, SurfaceWind wind, string end, EndLimits limits)
    {
        if (HeadingOf(query, end) is not { } heading)
        {
            return $"runway {end} is not among the airport's runways";
        }

        double tailwind = wind.WorstTailwindOn(heading);
        if (tailwind > limits.TailwindKt)
        {
            return Over(end, tailwind, "tailwind", limits.TailwindKt, limits.Condition);
        }

        double crosswind = wind.WorstCrosswindOn(heading);
        return crosswind > limits.CrosswindKt ? Over(end, crosswind, "crosswind", limits.CrosswindKt, limits.Condition) : null;
    }

    private static string Over(string end, double actual, string component, double limit, string condition) =>
        string.Format(
            CultureInfo.InvariantCulture,
            "runway {0} has {1:F0} kt {2} over the {3:F0} kt {4} limit",
            end,
            actual,
            component,
            limit,
            condition
        );

    private static string Limits(RunwayPreference preference, bool wet)
    {
        RunwayWindLimits general = preference.Limits;
        string text = string.Format(
            CultureInfo.InvariantCulture,
            "{0}: {1:F0} kt crosswind, {2:F0} kt tailwind",
            wet ? "wet" : "dry",
            wet ? general.CrosswindWetKt : general.CrosswindDryKt,
            wet ? general.TailwindWetKt : general.TailwindDryKt
        );
        if (preference.Waiver is { } waiver)
        {
            text += string.Format(
                CultureInfo.InvariantCulture,
                "; on waived runways {0:F0} kt and {1:F0} kt",
                wet ? general.CrosswindWetKt : waiver.CrosswindDryKt,
                wet ? waiver.TailwindWetKt : waiver.TailwindDryKt
            );
        }

        return text;
    }

    private static string Describe(SurfaceWind? wind)
    {
        if (wind is null)
        {
            return "no wind reported";
        }

        string from = wind.Variable ? "variable" : wind.DirectionMagnetic.ToString("000", CultureInfo.InvariantCulture);
        string gusting = wind.GustKt is { } gust ? string.Format(CultureInfo.InvariantCulture, " gusting {0:F0}", gust) : "";
        return string.Format(CultureInfo.InvariantCulture, "wind {0} at {1:F0}{2} kt", from, wind.SpeedKt, gusting);
    }

    private sealed record Candidate(string Name, ConfigurationRunways Sets);

    private sealed record EndLimits(double CrosswindKt, double TailwindKt, string Condition);
}
