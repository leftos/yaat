using System.Collections.ObjectModel;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Scenarios;

namespace Yaat.Client.Services;

internal static class AddCommandSuggester
{
    internal static bool TryAddAddArgumentSuggestions(
        CommandInputParseResult parsed,
        string fullText,
        CommandScheme scheme,
        ObservableCollection<SuggestionItem> suggestions,
        string? primaryAirportId,
        IReadOnlyCollection<string> parkingNames,
        int maxSuggestions
    )
    {
        if (!scheme.Patterns.TryGetValue(CanonicalCommandType.Add, out CommandPattern? addPattern))
        {
            return false;
        }

        if (parsed.Tokens.Length < 1 || !MatchesAnyAlias(parsed.Tokens[0], addPattern))
        {
            return false;
        }

        // Cursor-aware view of typed args. ADD always lives at index 0; completedArgs is the
        // 0-based position the user is currently editing (relative to ADD's args).
        int completedArgs = parsed.ParameterIndex;
        if (completedArgs < 0)
        {
            return false;
        }
        string partial = fullText[parsed.ActiveTokenStart..parsed.CaretIndex];

        switch (completedArgs)
        {
            case 0:
                AddAddOptions(
                    fullText,
                    parsed.ActiveTokenStart,
                    parsed.ActiveTokenEnd,
                    partial,
                    suggestions,
                    maxSuggestions,
                    ("I", "IFR — Instrument flight rules"),
                    ("V", "VFR — Visual flight rules")
                );
                break;

            case 1:
                AddAddOptions(
                    fullText,
                    parsed.ActiveTokenStart,
                    parsed.ActiveTokenEnd,
                    partial,
                    suggestions,
                    maxSuggestions,
                    ("S", "Small — GA/light aircraft"),
                    ("S+", "SmallPlus — Upper-small bizjets/commuters"),
                    ("L", "Large — Narrow-body + regional jets"),
                    ("H", "Heavy — Wide-body")
                );
                break;

            case 2:
            {
                if (parsed.Tokens.Length > 2)
                {
                    WeightClass? weight = ParseWeightToken(parsed.Tokens[2]);
                    if (weight is not null)
                    {
                        AddEngineOptions(
                            fullText,
                            parsed.ActiveTokenStart,
                            parsed.ActiveTokenEnd,
                            partial,
                            weight.Value,
                            suggestions,
                            maxSuggestions
                        );
                    }
                }
                break;
            }

            case >= 3:
                AddPositionSuggestions(
                    parsed.Tokens,
                    fullText,
                    parsed.ActiveTokenStart,
                    parsed.ActiveTokenEnd,
                    partial,
                    completedArgs,
                    suggestions,
                    primaryAirportId,
                    parkingNames,
                    maxSuggestions
                );
                break;
        }

        return suggestions.Count > 0;
    }

    internal static void AddAddOptions(
        string fullText,
        int activeTokenStart,
        int activeTokenEnd,
        string partial,
        ObservableCollection<SuggestionItem> suggestions,
        int maxSuggestions,
        params (string Value, string Description)[] options
    )
    {
        foreach ((string? value, string? desc) in options)
        {
            if (suggestions.Count >= maxSuggestions)
            {
                break;
            }

            if (partial.Length > 0 && !value.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            (string? insertText, int caret) = CommandInputController.BuildTokenReplacement(fullText, activeTokenStart, activeTokenEnd, value);
            suggestions.Add(
                new SuggestionItem
                {
                    Kind = SuggestionKind.Command,
                    Text = value,
                    Description = desc,
                    InsertText = insertText,
                    CaretAfterInsert = caret,
                }
            );
        }
    }

    internal static WeightClass? ParseWeightToken(string token)
    {
        return token.ToUpperInvariant() switch
        {
            "S" => WeightClass.Small,
            "S+" => WeightClass.SmallPlus,
            "L" => WeightClass.Large,
            "H" => WeightClass.Heavy,
            _ => null,
        };
    }

    internal static EngineKind? ParseEngineToken(string token)
    {
        return token.ToUpperInvariant() switch
        {
            "P" => EngineKind.Piston,
            "T" => EngineKind.Turboprop,
            "J" => EngineKind.Jet,
            "H" => EngineKind.Helicopter,
            _ => null,
        };
    }

    private static void AddEngineOptions(
        string fullText,
        int activeTokenStart,
        int activeTokenEnd,
        string partial,
        WeightClass weight,
        ObservableCollection<SuggestionItem> suggestions,
        int maxSuggestions
    )
    {
        (string, string)[] options = weight switch
        {
            WeightClass.Small =>
            [
                ("P", "Piston — " + FormatTypes(weight, EngineKind.Piston)),
                ("T", "Turboprop — " + FormatTypes(weight, EngineKind.Turboprop)),
                ("H", "Helicopter — " + FormatTypes(weight, EngineKind.Helicopter)),
            ],
            WeightClass.SmallPlus =>
            [
                ("T", "Turboprop — " + FormatTypes(weight, EngineKind.Turboprop)),
                ("J", "Jet — " + FormatTypes(weight, EngineKind.Jet)),
            ],
            WeightClass.Large => [("J", "Jet — " + FormatTypes(weight, EngineKind.Jet))],
            WeightClass.Heavy => [("J", "Jet — " + FormatTypes(weight, EngineKind.Jet))],
            _ => [],
        };

        AddAddOptions(fullText, activeTokenStart, activeTokenEnd, partial, suggestions, maxSuggestions, options);
    }

    private static string FormatTypes(WeightClass weight, EngineKind engine)
    {
        string[]? types = AircraftGenerator.GetTypesForCombo(weight, engine);
        return types is not null ? string.Join(", ", types) : "";
    }

    private static void AddPositionSuggestions(
        string[] words,
        string fullText,
        int activeTokenStart,
        int activeTokenEnd,
        string partial,
        int completedArgs,
        ObservableCollection<SuggestionItem> suggestions,
        string? primaryAirportId,
        IReadOnlyCollection<string> parkingNames,
        int maxSuggestions
    )
    {
        if (completedArgs == 3)
        {
            if (partial.StartsWith('@'))
            {
                string spotPartial = partial.Length > 1 ? partial[1..] : "";
                TryAddFrdPreview(fullText, activeTokenStart, activeTokenEnd, spotPartial, suggestions);
                AddParkingSuggestions(fullText, activeTokenStart, activeTokenEnd, spotPartial, suggestions, parkingNames, maxSuggestions);
            }
            else if (partial.Contains('.'))
            {
                // User is typing an arrival route — WAYPOINT.STAR[.RUNWAY] (e.g. TBARR.TBARR4.34R).
                AddArrivalRouteSuggestions(fullText, activeTokenStart, activeTokenEnd, partial, suggestions, primaryAirportId, maxSuggestions);
            }
            else
            {
                // Show all position variant hints + runway suggestions
                AddAddOptions(
                    fullText,
                    activeTokenStart,
                    activeTokenEnd,
                    partial,
                    suggestions,
                    maxSuggestions,
                    ("-", "Airborne — -{bearing} {dist_nm} {alt_ft}"),
                    ("@", "At fix/FRD — @{fix_or_FRD} {alt_ft} (paste a Copy FRD string after @), or at parking — @{spot}"),
                    ("{wpt}.{star}.{rwy}", "Arrival on a STAR — e.g. TBARR.TBARR4.34R")
                );
                AddRunwaySuggestions(fullText, activeTokenStart, activeTokenEnd, partial, suggestions, primaryAirportId, maxSuggestions);
            }
            return;
        }

        // Determine which variant the user is typing
        bool isBearingVariant = words.Length > 4 && words[4].StartsWith('-');
        bool isFixVariant = words.Length > 4 && words[4].StartsWith('@');
        bool isArrivalVariant = words.Length > 4 && !words[4].StartsWith('-') && !words[4].StartsWith('@') && words[4].Contains('.');

        if (isBearingVariant)
        {
            if (completedArgs >= 6)
            {
                AddTypeAndAirlineOverrides(words, fullText, activeTokenStart, activeTokenEnd, partial, suggestions, maxSuggestions);
            }
        }
        else if (isFixVariant)
        {
            if (completedArgs == 4 && IsCompleteFrdToken(words[4][1..]))
            {
                AddAddOptions(
                    fullText,
                    activeTokenStart,
                    activeTokenEnd,
                    partial,
                    suggestions,
                    maxSuggestions,
                    ("{altitude}", "Required — hundreds of feet (035 = 3500 ft), literal feet (3500), or AGL (KOAK+010)")
                );
            }
            else if (completedArgs >= 5)
            {
                AddTypeAndAirlineOverrides(words, fullText, activeTokenStart, activeTokenEnd, partial, suggestions, maxSuggestions);
            }
        }
        else if (isArrivalVariant)
        {
            // Trailing args after the route token are order-independent and optional.
            AddAddOptions(
                fullText,
                activeTokenStart,
                activeTokenEnd,
                partial,
                suggestions,
                maxSuggestions,
                ("{altitude}", "Current altitude in hundreds (e.g. 110) — omit to auto-compute"),
                ("LVL", "Hold level instead of descend via"),
                ("SP", "Speed override — SP{kts}, e.g. SP250")
            );
            AddTypeAndAirlineOverrides(words, fullText, activeTokenStart, activeTokenEnd, partial, suggestions, maxSuggestions);
        }
        else
        {
            // Runway variant: after runway, next arg is either a distance (nm) or a type/airline override
            if (completedArgs == 4)
            {
                AddAddOptions(
                    fullText,
                    activeTokenStart,
                    activeTokenEnd,
                    partial,
                    suggestions,
                    maxSuggestions,
                    ("{distance}", "Distance in nm — spawns on final (e.g. 5, 10)")
                );
                AddTypeAndAirlineOverrides(words, fullText, activeTokenStart, activeTokenEnd, partial, suggestions, maxSuggestions);
            }
            else if (completedArgs >= 5)
            {
                AddTypeAndAirlineOverrides(words, fullText, activeTokenStart, activeTokenEnd, partial, suggestions, maxSuggestions);
            }
        }
    }

    private static void AddRunwaySuggestions(
        string fullText,
        int activeTokenStart,
        int activeTokenEnd,
        string partial,
        ObservableCollection<SuggestionItem> suggestions,
        string? primaryAirportId,
        int maxSuggestions
    )
    {
        if (string.IsNullOrEmpty(primaryAirportId))
        {
            return;
        }

        IReadOnlyList<RunwayInfo> runways = NavigationDatabase.Instance.GetRunways(primaryAirportId);
        foreach (RunwayInfo rwy in runways)
        {
            // Show both ends of each physical runway
            string[] designators = rwy.Id.End1.Equals(rwy.Id.End2, StringComparison.OrdinalIgnoreCase) ? [rwy.Id.End1] : [rwy.Id.End1, rwy.Id.End2];

            foreach (string designator in designators)
            {
                if (suggestions.Count >= maxSuggestions)
                {
                    break;
                }

                if (partial.Length > 0 && !designator.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                (string? insertText, int caret) = CommandInputController.BuildTokenReplacement(
                    fullText,
                    activeTokenStart,
                    activeTokenEnd,
                    designator
                );
                suggestions.Add(
                    new SuggestionItem
                    {
                        Kind = SuggestionKind.Command,
                        Text = designator,
                        Description = "Runway — lined up, or add distance for final",
                        InsertText = insertText,
                        CaretAfterInsert = caret,
                    }
                );
            }
        }
    }

    /// <summary>
    /// Suggests the primary airport's parking/helipad/spot names for the <c>@{spot}</c> position
    /// variant. The name universe comes from the loaded ground layout via
    /// <see cref="CommandInputController.ParkingNamesProvider"/>, matching what the server's
    /// spawn-at-parking lookup can resolve.
    /// </summary>
    private static void AddParkingSuggestions(
        string fullText,
        int activeTokenStart,
        int activeTokenEnd,
        string spotPartial,
        ObservableCollection<SuggestionItem> suggestions,
        IReadOnlyCollection<string> parkingNames,
        int maxSuggestions
    )
    {
        foreach (string? name in parkingNames.Order(StringComparer.OrdinalIgnoreCase))
        {
            if (suggestions.Count >= maxSuggestions)
            {
                break;
            }

            if (spotPartial.Length > 0 && !name.StartsWith(spotPartial, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            (string? insertText, int caret) = CommandInputController.BuildTokenReplacement(fullText, activeTokenStart, activeTokenEnd, "@" + name);
            suggestions.Add(
                new SuggestionItem
                {
                    Kind = SuggestionKind.Command,
                    Text = $"@{name}",
                    Description = "Parking — spawn parked at this spot",
                    InsertText = insertText,
                    CaretAfterInsert = caret,
                }
            );
        }
    }

    /// <summary>
    /// Live validation row for a fix/radial/distance position being typed after <c>@</c> (e.g. a
    /// pasted radar-scope "Copy FRD" string). Shows the parsed breakdown when the anchor fix
    /// resolves, and what is missing or wrong otherwise. A radial-only token whose anchor is not a
    /// known fix is left to the parking suggestions — spot names like "GA101" parse as fix+radial
    /// too.
    /// </summary>
    private static void TryAddFrdPreview(
        string fullText,
        int activeTokenStart,
        int activeTokenEnd,
        string spotPartial,
        ObservableCollection<SuggestionItem> suggestions
    )
    {
        (string Fix, int? Radial, int? Distance)? parsed = FrdResolver.ParseFrd(spotPartial);
        if (parsed is not { Radial: int radial })
        {
            return;
        }

        string upperFix = parsed.Value.Fix.ToUpperInvariant();
        int? distance = parsed.Value.Distance;
        // A spawn position names a place, so the anchor resolves as ADD resolves it: a fix, or an airport by any of its ids (PAO).
        bool fixKnown = NavigationDatabase.Instance.GetFixOrAirportPosition(upperFix) is not null;

        string description;
        if (!fixKnown)
        {
            if (distance is null)
            {
                return;
            }

            description = $"FRD — fix '{upperFix}' not found in navdata";
        }
        else if (radial is < 1 or > 360)
        {
            description = "FRD — radial must be 001–360";
        }
        else if (distance is null)
        {
            description = $"FRD {upperFix} {radial:000}°M — add a 3-digit distance (e.g. {upperFix}{radial:000}010)";
        }
        else
        {
            description = $"FRD — {upperFix} {radial:000}°M / {distance.Value} nm; add {{altitude}} to spawn here";
        }

        string token = "@" + spotPartial.ToUpperInvariant();
        (string? insertText, int caret) = CommandInputController.BuildTokenReplacement(fullText, activeTokenStart, activeTokenEnd, token);
        suggestions.Add(
            new SuggestionItem
            {
                Kind = SuggestionKind.Command,
                Text = token,
                Description = description,
                InsertText = insertText,
                CaretAfterInsert = caret,
            }
        );
    }

    /// <summary>
    /// True when the <c>@</c>-stripped position token is a complete fix/radial/distance string, so
    /// the next slot must be the spawn altitude rather than a type/airline override.
    /// </summary>
    private static bool IsCompleteFrdToken(string token) => FrdResolver.ParseFrd(token) is { Radial: not null, Distance: not null };

    private static void AddArrivalRouteSuggestions(
        string fullText,
        int activeTokenStart,
        int activeTokenEnd,
        string partial,
        ObservableCollection<SuggestionItem> suggestions,
        string? primaryAirportId,
        int maxSuggestions
    )
    {
        if (string.IsNullOrEmpty(primaryAirportId))
        {
            return;
        }

        // partial is "WAYPOINT.", "WAYPOINT.STAR" or "WAYPOINT.STAR." — complete the STAR, then the runway,
        // both scoped to the primary airport (no global pickers).
        string[] dotParts = partial.Split('.');

        if (dotParts.Length == 2)
        {
            string starPartial = dotParts[1];
            foreach (CifpStarProcedure star in NavigationDatabase.Instance.GetStars(primaryAirportId))
            {
                if (suggestions.Count >= maxSuggestions)
                {
                    break;
                }

                if (starPartial.Length > 0 && !star.ProcedureId.StartsWith(starPartial, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string value = $"{dotParts[0]}.{star.ProcedureId}";
                (string? insertText, int caret) = CommandInputController.BuildTokenReplacement(fullText, activeTokenStart, activeTokenEnd, value);
                suggestions.Add(
                    new SuggestionItem
                    {
                        Kind = SuggestionKind.Command,
                        Text = value,
                        Description = "Arrival via STAR — add .{rwy} for a runway transition",
                        InsertText = insertText,
                        CaretAfterInsert = caret,
                    }
                );
            }

            return;
        }

        if (dotParts.Length == 3)
        {
            string rwPartial = dotParts[2];
            foreach (RunwayInfo rwy in NavigationDatabase.Instance.GetRunways(primaryAirportId))
            {
                string[] designators = rwy.Id.End1.Equals(rwy.Id.End2, StringComparison.OrdinalIgnoreCase)
                    ? [rwy.Id.End1]
                    : [rwy.Id.End1, rwy.Id.End2];

                foreach (string designator in designators)
                {
                    if (suggestions.Count >= maxSuggestions)
                    {
                        break;
                    }

                    if (rwPartial.Length > 0 && !designator.StartsWith(rwPartial, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string value = $"{dotParts[0]}.{dotParts[1]}.{designator}";
                    (string? insertText, int caret) = CommandInputController.BuildTokenReplacement(fullText, activeTokenStart, activeTokenEnd, value);
                    suggestions.Add(
                        new SuggestionItem
                        {
                            Kind = SuggestionKind.Command,
                            Text = value,
                            Description = "Runway transition — descend via (add LVL to hold level)",
                            InsertText = insertText,
                            CaretAfterInsert = caret,
                        }
                    );
                }
            }
        }
    }

    private static void AddTypeAndAirlineOverrides(
        string[] words,
        string fullText,
        int activeTokenStart,
        int activeTokenEnd,
        string partial,
        ObservableCollection<SuggestionItem> suggestions,
        int maxSuggestions
    )
    {
        WeightClass? weight = ParseWeightToken(words[2]);
        EngineKind? engine = ParseEngineToken(words[3]);
        if (weight is null || engine is null)
        {
            return;
        }

        string[]? types = AircraftGenerator.GetTypesForCombo(weight.Value, engine.Value);
        if (types is not null)
        {
            foreach (string type in types)
            {
                if (suggestions.Count >= maxSuggestions)
                {
                    break;
                }

                if (partial.Length > 0 && !type.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                (string? insertText, int caret) = CommandInputController.BuildTokenReplacement(fullText, activeTokenStart, activeTokenEnd, type);
                suggestions.Add(
                    new SuggestionItem
                    {
                        Kind = SuggestionKind.Command,
                        Text = type,
                        Description = "Aircraft type override",
                        InsertText = insertText,
                        CaretAfterInsert = caret,
                    }
                );
            }
        }

        if (partial.Length == 0 || partial.StartsWith('*'))
        {
            string airlinePartial = partial.Length > 1 ? partial[1..] : "";
            foreach (string airline in AircraftGenerator.GetAirlines())
            {
                if (suggestions.Count >= maxSuggestions)
                {
                    break;
                }

                if (airlinePartial.Length > 0 && !airline.StartsWith(airlinePartial, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string display = $"*{airline}";
                (string? insertText, int caret) = CommandInputController.BuildTokenReplacement(fullText, activeTokenStart, activeTokenEnd, display);
                suggestions.Add(
                    new SuggestionItem
                    {
                        Kind = SuggestionKind.Command,
                        Text = display,
                        Description = "Airline callsign override",
                        InsertText = insertText,
                        CaretAfterInsert = caret,
                    }
                );
            }
        }
    }

    private static bool MatchesAnyAlias(string token, CommandPattern pattern)
    {
        foreach (string alias in pattern.Aliases)
        {
            if (string.Equals(token, alias, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
