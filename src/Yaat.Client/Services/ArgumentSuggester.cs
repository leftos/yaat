using System.Collections.ObjectModel;
using Yaat.Client.Models;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.MilitaryRoutes;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;

namespace Yaat.Client.Services;

/// <summary>
/// Provides argument-level autocomplete suggestions driven by CommandRegistry metadata.
/// Literal overload parameters become selectable options; TypeHint-based parameters
/// (runway, fix) get contextual suggestions from the loaded data.
/// </summary>
internal static class ArgumentSuggester
{
    /// <summary>
    /// The text region a suggestion replaces: the whole input, the active token's bounds, and the partial
    /// the user has typed into it.
    /// </summary>
    private readonly record struct TokenSlot(string FullText, int Start, int End, string Partial);

    /// <summary>
    /// How one family of ground-layout names is offered: the sigil that prefixes the inserted token
    /// (empty for taxiways, <c>@</c> for stands, <c>$</c> for spots) and the dropdown description.
    /// </summary>
    private readonly record struct NameFlavor(string Sigil, string Description);

    /// <summary>
    /// The ground-layout name sets the suggester draws on: taxiways for taxiway-typed parameters, stands
    /// (parking + helipad) for the <c>@</c> sigil, taxi spots for the <c>$</c> sigil and spot-typed
    /// parameters.
    /// </summary>
    private readonly record struct LayoutNames(
        IReadOnlyCollection<string> Taxiways,
        IReadOnlyCollection<string> Stands,
        IReadOnlyCollection<string> Spots
    );

    private static readonly NameFlavor TaxiwayFlavor = new("", "Taxiway");
    private static readonly NameFlavor StandFlavor = new("@", "Parking/helipad");
    private static readonly NameFlavor SpotFlavor = new("$", "Spot");

    /// <summary>
    /// Tries to add argument suggestions for the current command verb + partial argument.
    /// Returns true if this command type has argument suggestions (even if none matched the partial).
    /// </summary>
    internal static bool TryAddArgumentSuggestions(
        CommandInputParseResult parsed,
        string fullText,
        AircraftModel? targetAircraft,
        IReadOnlyCollection<AircraftModel> aircraft,
        ObservableCollection<SuggestionItem> suggestions,
        string? primaryAirportId,
        IReadOnlyCollection<string> taxiwayNames,
        IReadOnlyCollection<string> spotNames,
        IReadOnlyCollection<string> standNames,
        int maxSuggestions
    )
    {
        if (parsed.VerbIndex < 0 || parsed.Definition is null)
        {
            return false;
        }

        if (parsed.Definition.ArgMode == ArgMode.None)
        {
            return false;
        }

        if (parsed.ParameterIndex < 0)
        {
            return false;
        }

        var names = new LayoutNames(taxiwayNames, standNames, spotNames);
        if ((parsed.Definition.Type == CanonicalCommandType.AirTaxi) && (parsed.ParameterIndex == 0))
        {
            AddAirTaxiDestinationSuggestions(parsed, fullText, names, suggestions, primaryAirportId, maxSuggestions);
            return true;
        }

        return AddRegistrySuggestions(parsed, fullText, targetAircraft, aircraft, suggestions, primaryAirportId, names, maxSuggestions);
    }

    /// <summary>
    /// The <c>ATXI</c> destination: runways bare, stands as <c>@NAME</c> and spots as <c>$NAME</c>, the markers the air
    /// taxi takes. Never bare taxiway names, which ATXI refuses; a typed sigil narrows the list to its own kind.
    /// </summary>
    private static void AddAirTaxiDestinationSuggestions(
        CommandInputParseResult parsed,
        string fullText,
        LayoutNames names,
        ObservableCollection<SuggestionItem> suggestions,
        string? primaryAirportId,
        int maxSuggestions
    )
    {
        string partial = fullText[parsed.ActiveTokenStart..parsed.CaretIndex];
        var slot = new TokenSlot(fullText, parsed.ActiveTokenStart, parsed.ActiveTokenEnd, partial);
        AddRunwaySuggestions(fullText, parsed.ActiveTokenStart, parsed.ActiveTokenEnd, partial, suggestions, primaryAirportId, maxSuggestions);
        AddLayoutNameSuggestions(slot, names.Stands, StandFlavor, suggestions, maxSuggestions);
        AddLayoutNameSuggestions(slot, names.Spots, SpotFlavor, suggestions, maxSuggestions);
    }

    private static bool AddRegistrySuggestions(
        CommandInputParseResult parsed,
        string fullText,
        AircraftModel? targetAircraft,
        IReadOnlyCollection<AircraftModel> aircraft,
        ObservableCollection<SuggestionItem> suggestions,
        string? primaryAirportId,
        LayoutNames names,
        int maxSuggestions
    )
    {
        CommandDefinition def = parsed.Definition!;
        int paramIndex = parsed.ParameterIndex;
        string partial = fullText[parsed.ActiveTokenStart..parsed.CaretIndex];

        // CVA has a custom parser path (LEFT|RIGHT|FOLLOW <cs>) that isn't declared via
        // Overloads or CompoundModifiers, so we handle its callsign flyout here.
        if (def.Type == CanonicalCommandType.ClearedVisualApproach && paramIndex >= 1)
        {
            // The token immediately before the active position. We look at the token at
            // paramIndex - 1 within typedArgs.
            int prevTypedIndex = paramIndex - 1;
            if (
                prevTypedIndex >= 0
                && prevTypedIndex < parsed.TypedArgs.Length
                && string.Equals(parsed.TypedArgs[prevTypedIndex], "FOLLOW", StringComparison.OrdinalIgnoreCase)
            )
            {
                AddCallsignSuggestions(fullText, parsed.ActiveTokenStart, parsed.ActiveTokenEnd, partial, aircraft, suggestions, maxSuggestions);
                return true;
            }
        }

        // PUSH @stand parks on the stand's own heading, so nothing may follow the stand: the parser refuses a
        // facing (an orientation or a facing taxiway) after it. Claim the slot so no facing is offered.
        if (IsAfterPushStand(parsed))
        {
            return true;
        }

        var slot = new TokenSlot(fullText, parsed.ActiveTokenStart, parsed.ActiveTokenEnd, partial);
        if (TryAddSigilSuggestions(parsed, slot, names, suggestions, maxSuggestions))
        {
            return true;
        }

        // Collect what kinds of suggestions exist at this parameter position
        bool hasLiterals = false;
        bool hasRunway = false;
        bool hasTaxiway = false;
        bool hasSpot = false;
        bool hasFix = false;
        bool hasApproach = false;
        bool hasCallsign = false;
        bool hasPatternLeg = false;
        bool hasAirway = false;

        // When the caret sits inside a compound modifier's argument region (e.g. the token after
        // `HS` in `TAXI A HS `), the modifier's own ArgHint decides the value suggestions — the
        // overload's clamped trailing parameter no longer applies once the parser has switched
        // modes (`CROSS 28R HS ` wants taxiway/runway targets, not more crossing runways).
        CompoundModifier? activeModifier = FindActiveModifier(def, parsed);
        if (activeModifier is { ArgHint: { } modifierHint })
        {
            hasRunway = IsRunwayHint(modifierHint);
            hasTaxiway = IsTaxiwayHint(modifierHint);
            hasSpot = IsSpotHint(modifierHint);
        }
        else
        {
            foreach (CommandOverload overload in def.Overloads)
            {
                int effectiveIndex = paramIndex;
                if (effectiveIndex >= overload.Parameters.Length)
                {
                    // A trailing repeatable parameter (e.g. CROSS's runway list) keeps offering its
                    // own suggestions past its declared index, so clamp onto it instead of skipping.
                    int lastIndex = overload.Parameters.Length - 1;
                    if (lastIndex < 0 || !overload.Parameters[lastIndex].Repeatable)
                    {
                        continue;
                    }
                    effectiveIndex = lastIndex;
                }

                // Check that any earlier literal params match what the user actually typed
                if (!OverloadMatchesPrecedingArgs(overload, parsed.Tokens, parsed.VerbIndex, effectiveIndex))
                {
                    continue;
                }

                CommandParameter param = overload.Parameters[effectiveIndex];
                if (param.IsLiteral)
                {
                    hasLiterals = true;
                }
                else if (IsApproachHint(param.TypeHint))
                {
                    hasApproach = true;
                }
                else if (IsFixHint(param.TypeHint))
                {
                    hasFix = true;
                }
                else if (IsCallsignHint(param.TypeHint))
                {
                    hasCallsign = true;
                }
                else if (IsPatternLegHint(param.TypeHint))
                {
                    hasPatternLeg = true;
                }
                else if (IsAirwayHint(param.TypeHint))
                {
                    hasAirway = true;
                }
                else
                {
                    // Runway and taxiway are not mutually exclusive ("taxiway/runway") — check both.
                    hasRunway |= IsRunwayHint(param.TypeHint);
                    hasTaxiway |= IsTaxiwayHint(param.TypeHint);
                    hasSpot |= IsSpotHint(param.TypeHint);
                }
            }
        }

        // Suggest compound modifiers as soon as they can mean something. A parameterless overload is a
        // complete command on its own, so a command that has one (CROSS, CTO, CLAND, EL/ER) offers its
        // modifiers from the first slot; where every overload takes arguments, each must have got them
        // first. A modifier flagged StandsAlone is a complete form at that first slot by itself (TAXI RWY
        // 28R, the no-route taxi), so it is offered there without one. A trailing repeatable parameter is
        // optional-to-repeat, so it does not block a modifier — CROSS 28R can offer both another runway
        // and the HS modifier.
        CompoundModifier[] offerableModifiers = OfferableModifiers(def, paramIndex);
        bool standaloneSlot = (paramIndex == 0) && offerableModifiers.Any(m => m.StandsAlone);
        bool hasModifiers =
            (offerableModifiers.Length > 0)
            && (
                standaloneSlot || def.Overloads.Any(o => o.Parameters.Length == 0) || def.Overloads.All(o => paramIndex >= RequiredBeforeModifiers(o))
            );

        if (
            !hasLiterals
            && !hasRunway
            && !hasTaxiway
            && !hasSpot
            && !hasFix
            && !hasApproach
            && !hasCallsign
            && !hasPatternLeg
            && !hasAirway
            && !hasModifiers
        )
        {
            return false;
        }

        if (hasLiterals)
        {
            AddOverloadLiteralSuggestions(def, parsed, fullText, partial, suggestions, maxSuggestions);
        }

        if (hasRunway)
        {
            AddRunwaySuggestions(fullText, parsed.ActiveTokenStart, parsed.ActiveTokenEnd, partial, suggestions, primaryAirportId, maxSuggestions);
        }

        // A standalone modifier is offered after the layout names in the same dropdown, so at the first slot
        // the taxiways leave room for it: a ten-row list filled by taxiways would hide TAXI RWY 28R entirely.
        int firstSlotNameCap = standaloneSlot ? Math.Max(0, maxSuggestions - offerableModifiers.Count(m => m.StandsAlone)) : maxSuggestions;
        if (hasTaxiway)
        {
            AddLayoutNameSuggestions(slot, names.Taxiways, TaxiwayFlavor, suggestions, firstSlotNameCap);
        }

        if (hasSpot)
        {
            AddLayoutNameSuggestions(slot, names.Spots, SpotFlavor, suggestions, maxSuggestions);
        }

        if (hasApproach)
        {
            bool includeVisual = def.Type == CanonicalCommandType.ExpectApproach;
            AddApproachSuggestions(slot, targetAircraft, includeVisual, suggestions, maxSuggestions);
        }

        if (hasAirway)
        {
            AddAirwaySuggestions(fullText, parsed.ActiveTokenStart, parsed.ActiveTokenEnd, partial, targetAircraft, suggestions, maxSuggestions);
        }

        if (hasFix)
        {
            FixSuggester.AddFixSuggestionsForActiveToken(
                fullText,
                parsed.ActiveTokenStart,
                parsed.ActiveTokenEnd,
                partial,
                targetAircraft,
                suggestions,
                maxSuggestions
            );
        }

        if (hasCallsign)
        {
            AddCallsignSuggestions(fullText, parsed.ActiveTokenStart, parsed.ActiveTokenEnd, partial, aircraft, suggestions, maxSuggestions);
        }

        if (hasPatternLeg)
        {
            AddPatternLegSuggestions(fullText, parsed.ActiveTokenStart, parsed.ActiveTokenEnd, partial, suggestions, maxSuggestions);
        }

        if (hasModifiers)
        {
            AddCompoundModifierSuggestions(offerableModifiers, parsed, fullText, partial, suggestions, maxSuggestions);
        }

        return true;
    }

    /// <summary>Whether the caret is on an argument after a <c>PUSH</c> or <c>PUSHF</c> whose first argument is an <c>@stand</c>.</summary>
    private static bool IsAfterPushStand(CommandInputParseResult parsed) =>
        (parsed.Definition!.Type is CanonicalCommandType.Pushback or CanonicalCommandType.ForcedPushback)
        && (parsed.ParameterIndex >= 1)
        && (parsed.TypedArgs.Length > 0)
        && parsed.TypedArgs[0].StartsWith('@');

    /// <summary>
    /// The parameter index at which an overload lets a compound modifier be offered, consulted only for a
    /// command whose every overload takes arguments. The first slot there belongs to the parameter: for
    /// <c>TAXI</c> it is where the instructor picks the first taxiway. A modifier flagged
    /// <see cref="CompoundModifier.StandsAlone"/> is offered at that first slot anyway, with its dropdown
    /// room reserved from the taxiway list; every other keyword is offered from the next slot on, and a
    /// keyword typed into the first slot still parses (<c>TAXI RWY 28R</c> is the no-route form). So an
    /// overload with parameters requires one of them, a trailing-repeatable-only overload one repeat, and
    /// a parameterless overload none.
    /// </summary>
    private static int RequiredBeforeModifiers(CommandOverload overload) =>
        overload.Parameters.Length == 0 ? 0 : Math.Max(1, FixedParamCount(overload));

    /// <summary>
    /// The count of fixed (non-repeatable) parameters in an overload. A single trailing repeatable
    /// parameter is optional-to-repeat, so it isn't counted — a compound modifier may legally follow
    /// the fixed parameters without any repeats.
    /// </summary>
    private static int FixedParamCount(CommandOverload overload)
    {
        int count = overload.Parameters.Length;
        if (count > 0 && overload.Parameters[count - 1].Repeatable)
        {
            count--;
        }
        return count;
    }

    private static bool OverloadMatchesPrecedingArgs(CommandOverload overload, string[] words, int verbIndex, int paramIndex)
    {
        for (int i = 0; i < paramIndex && i < overload.Parameters.Length; i++)
        {
            CommandParameter param = overload.Parameters[i];
            if (!param.IsLiteral)
            {
                continue;
            }

            int wordIndex = verbIndex + 1 + i;
            if (wordIndex >= words.Length)
            {
                return false;
            }

            if (!string.Equals(words[wordIndex], param.Name, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static void AddOverloadLiteralSuggestions(
        CommandDefinition def,
        CommandInputParseResult parsed,
        string fullText,
        string partial,
        ObservableCollection<SuggestionItem> suggestions,
        int maxSuggestions
    )
    {
        int paramIndex = parsed.ParameterIndex;
        // Track which literal values we've already added to avoid duplicates
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (CommandOverload overload in def.Overloads)
        {
            if (suggestions.Count >= maxSuggestions)
            {
                break;
            }

            if (paramIndex >= overload.Parameters.Length)
            {
                continue;
            }

            if (!OverloadMatchesPrecedingArgs(overload, parsed.Tokens, parsed.VerbIndex, paramIndex))
            {
                continue;
            }

            CommandParameter param = overload.Parameters[paramIndex];
            if (!param.IsLiteral)
            {
                continue;
            }

            if (!seen.Add(param.Name))
            {
                continue;
            }

            string description = overload.UsageHint ?? overload.VariantLabel ?? "";
            AddOption(fullText, parsed.ActiveTokenStart, parsed.ActiveTokenEnd, param.Name, description, partial, suggestions, maxSuggestions);
        }
    }

    /// <summary>
    /// The compound modifiers whose keyword may be offered at the caret's parameter position. A modifier the
    /// parser only reads off the leading token (<c>PUSH</c>'s and <c>TAXIAUTO</c>'s <c>@</c>/<c>$</c>) drops
    /// out past the first argument, where the same token means something else or nothing at all. At the first
    /// argument a command that has a modifier flagged <see cref="CompoundModifier.StandsAlone"/> and no
    /// parameterless overload offers only those: <c>TAXI RWY 28R</c> is a complete command with no route, and
    /// the rest need a route first.
    /// </summary>
    private static CompoundModifier[] OfferableModifiers(CommandDefinition def, int paramIndex)
    {
        if (def.CompoundModifiers is not { Length: > 0 } modifiers)
        {
            return [];
        }

        if (paramIndex == 0)
        {
            CompoundModifier[] standalone = [.. modifiers.Where(m => m.StandsAlone)];
            bool hasParameterlessOverload = def.Overloads.Any(o => o.Parameters.Length == 0);
            return (standalone.Length > 0) && !hasParameterlessOverload ? standalone : modifiers;
        }

        return [.. modifiers.Where(m => !m.LeadingTokenOnly)];
    }

    private static void AddCompoundModifierSuggestions(
        CompoundModifier[] modifiers,
        CommandInputParseResult parsed,
        string fullText,
        string partial,
        ObservableCollection<SuggestionItem> suggestions,
        int maxSuggestions
    )
    {
        // Collect already-typed modifier keywords so we don't re-suggest non-repeatable ones
        var typedModifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = parsed.VerbIndex + 1; i < parsed.Tokens.Length; i++)
        {
            // Skip the active token itself (the user is editing it)
            if (i == parsed.ActiveTokenIndex)
            {
                continue;
            }
            typedModifiers.Add(parsed.Tokens[i]);
        }

        foreach (CompoundModifier mod in modifiers)
        {
            if (suggestions.Count >= maxSuggestions)
            {
                break;
            }

            // Skip non-repeatable modifiers that are already typed
            if (!mod.Repeatable && typedModifiers.Contains(mod.Keyword))
            {
                continue;
            }

            string description = mod.ArgHint is not null ? $"+ {mod.ArgHint}" : "modifier";
            AddOption(fullText, parsed.ActiveTokenStart, parsed.ActiveTokenEnd, mod.Keyword, description, partial, suggestions, maxSuggestions);
        }
    }

    private static bool IsRunwayHint(string typeHint) => typeHint.Contains("runway", StringComparison.OrdinalIgnoreCase);

    private static bool IsTaxiwayHint(string typeHint) => typeHint.Contains("taxiway", StringComparison.OrdinalIgnoreCase);

    private static bool IsSpotHint(string typeHint) => typeHint.Contains("spot", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The self-contained sigil modifier (<c>@</c> parking, <c>$</c> spot) the command declares for the
    /// character the partial starts with, or null when the partial is not a sigil token or the command
    /// carries no such modifier. Metadata-driven, so TAXI and PUSH share one path with no per-verb code.
    /// </summary>
    private static CompoundModifier? FindSigilModifier(CommandDefinition def, string partial)
    {
        if ((partial.Length == 0) || ((partial[0] != '@') && (partial[0] != '$')))
        {
            return null;
        }

        if (def.CompoundModifiers is not { Length: > 0 } modifiers)
        {
            return null;
        }

        return modifiers.FirstOrDefault(m => (m.Keyword.Length == 1) && (m.Keyword[0] == partial[0]));
    }

    /// <summary>
    /// Value suggestions for a self-contained sigil modifier (<c>@NEW1</c>, <c>$S7</c>): keyword and value
    /// share one token, so the sigil the user just typed is the whole cue. True when this path owns the
    /// slot — including when it has nothing to offer, because a bare <c>@</c> must not fall through to
    /// taxiway or fix names. Two positions are not the sigil's: inside another modifier's argument region
    /// (<c>TAXI A HS @</c> names a hold-short target, which the server rejects as a parking) and, for a
    /// modifier the parser only reads off the leading token, any later argument (<c>PUSH TE @B27</c>
    /// would parse <c>@B27</c> as a facing taxiway).
    /// </summary>
    private static bool TryAddSigilSuggestions(
        CommandInputParseResult parsed,
        TokenSlot slot,
        LayoutNames names,
        ObservableCollection<SuggestionItem> suggestions,
        int maxSuggestions
    )
    {
        CommandDefinition def = parsed.Definition!;
        if (FindSigilModifier(def, slot.Partial) is not { } modifier)
        {
            return false;
        }

        if ((modifier.LeadingTokenOnly && (parsed.ParameterIndex != 0)) || (FindActiveModifier(def, parsed) is not null))
        {
            return false;
        }

        bool isStand = modifier.Keyword[0] == '@';
        AddLayoutNameSuggestions(slot, isStand ? names.Stands : names.Spots, isStand ? StandFlavor : SpotFlavor, suggestions, maxSuggestions);
        return true;
    }

    /// <summary>
    /// The compound modifier whose argument region the caret sits in, or null when the active token
    /// still belongs to the overload parameters. Mirrors the parser's mode semantics: a modifier
    /// keyword switches mode until the next keyword; a non-repeatable modifier's mode lasts one
    /// argument token (<c>RWY 28R</c>), a repeatable one until the next keyword (<c>HS C E</c>).
    /// Keyword-only modifiers (<c>NODEL</c>) and the <c>@</c>/<c>$</c> sigils (self-contained
    /// tokens) never open an argument region; the sigils get their value flyouts from
    /// <see cref="TryAddSigilSuggestions"/> instead, which skips a sigil that lands inside one.
    /// </summary>
    private static CompoundModifier? FindActiveModifier(CommandDefinition def, CommandInputParseResult parsed)
    {
        if (def.CompoundModifiers is not { Length: > 0 } modifiers)
        {
            return null;
        }

        CompoundModifier? active = null;
        int argTokensSinceKeyword = 0;
        for (int i = parsed.VerbIndex + 1; i < parsed.ActiveTokenIndex && i < parsed.Tokens.Length; i++)
        {
            CompoundModifier? keywordMatch = modifiers.FirstOrDefault(m =>
                (m.ArgHint is not null) && string.Equals(m.Keyword, parsed.Tokens[i], StringComparison.OrdinalIgnoreCase)
            );
            if (keywordMatch is not null)
            {
                active = keywordMatch;
                argTokensSinceKeyword = 0;
                continue;
            }

            argTokensSinceKeyword++;
            if (active is { Repeatable: false } && argTokensSinceKeyword >= 1)
            {
                active = null;
            }
        }

        return active;
    }

    private static bool IsAirwayHint(string typeHint)
    {
        return typeHint.Contains("airway", StringComparison.OrdinalIgnoreCase)
            || typeHint.Contains("military route", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsFixHint(string typeHint) => typeHint.Contains("fix name", StringComparison.OrdinalIgnoreCase);

    private static bool IsApproachHint(string typeHint) => typeHint.Contains("approach ID", StringComparison.OrdinalIgnoreCase);

    private static bool IsCallsignHint(string typeHint) => typeHint.Contains("callsign", StringComparison.OrdinalIgnoreCase);

    private static bool IsPatternLegHint(string typeHint) => typeHint.Contains("pattern leg", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Airway / military-route values for JAWY and CMTR.
    ///
    /// Tier 1 is the routes on the selected aircraft's filed flight plan — the same discipline
    /// <c>GetFiledAirways</c> uses for the radar context menu, because offering all several thousand
    /// published airways is useless. Tier 2 opens a prefix scan once two characters are typed.
    /// </summary>
    private static void AddAirwaySuggestions(
        string fullText,
        int activeTokenStart,
        int activeTokenEnd,
        string partial,
        AircraftModel? targetAircraft,
        ObservableCollection<SuggestionItem> suggestions,
        int maxSuggestions
    )
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<string>();

        foreach (string token in (targetAircraft?.Route ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string name = token.Split('.')[^1];
            if (navDb.IsAirway(name) && seen.Add(name))
            {
                candidates.Add(name);
            }
        }

        if (partial.Length >= 2)
        {
            foreach (string id in navDb.AirwayIds)
            {
                if (id.StartsWith(partial, StringComparison.OrdinalIgnoreCase) && seen.Add(id))
                {
                    candidates.Add(id);
                }
            }
        }

        candidates.Sort(StringComparer.OrdinalIgnoreCase);
        foreach (string id in candidates)
        {
            if (suggestions.Count >= maxSuggestions)
            {
                return;
            }

            if (partial.Length > 0 && !id.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            MilitaryRoute? route = navDb.GetMilitaryRoute(id);
            string description = route is null ? "Airway" : $"Military training route ({route.Type.ToString().ToUpperInvariant()})";
            (string? insertText, int caret) = CommandInputController.BuildTokenReplacement(fullText, activeTokenStart, activeTokenEnd, id);
            suggestions.Add(
                new SuggestionItem
                {
                    Kind = SuggestionKind.Command,
                    Text = id,
                    Description = description,
                    InsertText = insertText,
                    CaretAfterInsert = caret,
                }
            );
        }
    }

    private static void AddPatternLegSuggestions(
        string fullText,
        int activeTokenStart,
        int activeTokenEnd,
        string partial,
        ObservableCollection<SuggestionItem> suggestions,
        int maxSuggestions
    )
    {
        (string Value, string Description)[] legs = [("UPWIND", "Upwind leg"), ("CROSSWIND", "Crosswind leg"), ("DOWNWIND", "Downwind leg")];

        foreach ((string? value, string? description) in legs)
        {
            if (suggestions.Count >= maxSuggestions)
            {
                return;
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
                    Description = description,
                    InsertText = insertText,
                    CaretAfterInsert = caret,
                }
            );
        }
    }

    private static void AddCallsignSuggestions(
        string fullText,
        int activeTokenStart,
        int activeTokenEnd,
        string partial,
        IReadOnlyCollection<AircraftModel> aircraft,
        ObservableCollection<SuggestionItem> suggestions,
        int maxSuggestions
    )
    {
        foreach (AircraftModel ac in aircraft)
        {
            if (suggestions.Count >= maxSuggestions)
            {
                return;
            }

            if (partial.Length > 0 && !ac.Callsign.Contains(partial, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string desc = $"{ac.FiledAircraftType} {ac.Departure}-{ac.Destination}".Trim();
            (string? insertText, int caret) = CommandInputController.BuildTokenReplacement(fullText, activeTokenStart, activeTokenEnd, ac.Callsign);
            suggestions.Add(
                new SuggestionItem
                {
                    Kind = SuggestionKind.Callsign,
                    Text = ac.Callsign,
                    Description = desc,
                    InsertText = insertText,
                    CaretAfterInsert = caret,
                }
            );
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
            string[] designators = RunwayDesignators(rwy);

            foreach (string designator in designators)
            {
                if (suggestions.Count >= maxSuggestions)
                {
                    return;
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
                        Description = "Runway",
                        InsertText = insertText,
                        CaretAfterInsert = caret,
                    }
                );
            }
        }
    }

    /// <summary>
    /// Offers ground-layout names for the active token: taxiways bare, parking/helipad stands as
    /// <c>@NAME</c>, taxi spots as <c>$NAME</c>. The flavour's sigil is part of the inserted text and a
    /// partial typed with or without it matches. Names come out ordered and capped at
    /// <paramref name="maxSuggestions"/>; an empty set (no ground layout loaded) adds nothing, so the
    /// dropdown degrades to whatever else the parameter offers.
    /// </summary>
    private static void AddLayoutNameSuggestions(
        TokenSlot slot,
        IReadOnlyCollection<string> names,
        NameFlavor flavor,
        ObservableCollection<SuggestionItem> suggestions,
        int maxSuggestions
    )
    {
        bool hasSigil = (flavor.Sigil.Length > 0) && slot.Partial.StartsWith(flavor.Sigil, StringComparison.Ordinal);
        string namePartial = hasSigil ? slot.Partial[flavor.Sigil.Length..] : slot.Partial;
        foreach (string? name in names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            if (suggestions.Count >= maxSuggestions)
            {
                return;
            }

            if ((namePartial.Length > 0) && !name.StartsWith(namePartial, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string token = flavor.Sigil + name;
            (string? insertText, int caret) = CommandInputController.BuildTokenReplacement(slot.FullText, slot.Start, slot.End, token);
            suggestions.Add(
                new SuggestionItem
                {
                    Kind = SuggestionKind.Command,
                    Text = token,
                    Description = flavor.Description,
                    InsertText = insertText,
                    CaretAfterInsert = caret,
                }
            );
        }
    }

    private static void AddApproachSuggestions(
        TokenSlot slot,
        AircraftModel? targetAircraft,
        bool includeVisual,
        ObservableCollection<SuggestionItem> suggestions,
        int maxSuggestions
    )
    {
        if (string.IsNullOrEmpty(targetAircraft?.Destination))
        {
            return;
        }

        IReadOnlyList<CifpApproachProcedure> approaches = NavigationDatabase.Instance.GetApproaches(targetAircraft.Destination);
        string normalizedPartial = NavigationDatabase.NormalizeApproachShorthand(slot.Partial);
        foreach (CifpApproachProcedure approach in approaches)
        {
            if (suggestions.Count >= maxSuggestions)
            {
                break;
            }

            if (
                slot.Partial.Length > 0
                && !approach.ApproachId.StartsWith(slot.Partial, StringComparison.OrdinalIgnoreCase)
                && !approach.ApproachId.StartsWith(normalizedPartial, StringComparison.OrdinalIgnoreCase)
            )
            {
                continue;
            }

            (string? insertText, int caret) = CommandInputController.BuildTokenReplacement(slot.FullText, slot.Start, slot.End, approach.ApproachId);
            suggestions.Add(
                new SuggestionItem
                {
                    Kind = SuggestionKind.Command,
                    Text = approach.ApproachId,
                    Description = approach.ApproachTypeName,
                    InsertText = insertText,
                    CaretAfterInsert = caret,
                }
            );
        }

        if (includeVisual)
        {
            AddVisualApproachSuggestions(slot, targetAircraft.Destination, suggestions, maxSuggestions);
        }
    }

    /// <summary>
    /// The <c>VIS{rwy}</c> ids of every runway end at the airport, offered after the published approaches: <c>EAPP VIS28R</c>
    /// expects a visual approach, an id no CIFP approach carries. A single-ended runway is offered once.
    /// </summary>
    private static void AddVisualApproachSuggestions(
        TokenSlot slot,
        string destination,
        ObservableCollection<SuggestionItem> suggestions,
        int maxSuggestions
    )
    {
        string normalizedPartial = NavigationDatabase.NormalizeApproachShorthand(slot.Partial);
        foreach (RunwayInfo runway in NavigationDatabase.Instance.GetRunways(destination))
        {
            foreach (string designator in RunwayDesignators(runway))
            {
                if (suggestions.Count >= maxSuggestions)
                {
                    return;
                }

                string approachId = ApproachIds.Visual(designator);
                if (
                    slot.Partial.Length > 0
                    && !approachId.StartsWith(slot.Partial, StringComparison.OrdinalIgnoreCase)
                    && !approachId.StartsWith(normalizedPartial, StringComparison.OrdinalIgnoreCase)
                )
                {
                    continue;
                }

                (string? insertText, int caret) = CommandInputController.BuildTokenReplacement(slot.FullText, slot.Start, slot.End, approachId);
                suggestions.Add(
                    new SuggestionItem
                    {
                        Kind = SuggestionKind.Command,
                        Text = approachId,
                        Description = "Visual approach",
                        InsertText = insertText,
                        CaretAfterInsert = caret,
                    }
                );
            }
        }
    }

    private static string[] RunwayDesignators(RunwayInfo runway) =>
        runway.Id.End1.Equals(runway.Id.End2, StringComparison.OrdinalIgnoreCase) ? [runway.Id.End1] : [runway.Id.End1, runway.Id.End2];

    private static void AddOption(
        string fullText,
        int activeTokenStart,
        int activeTokenEnd,
        string value,
        string description,
        string partial,
        ObservableCollection<SuggestionItem> suggestions,
        int maxSuggestions
    )
    {
        if (suggestions.Count >= maxSuggestions)
        {
            return;
        }

        if (partial.Length > 0 && !value.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        (string? insertText, int caret) = CommandInputController.BuildTokenReplacement(fullText, activeTokenStart, activeTokenEnd, value);
        suggestions.Add(
            new SuggestionItem
            {
                Kind = SuggestionKind.Command,
                Text = value,
                Description = description,
                InsertText = insertText,
                CaretAfterInsert = caret,
            }
        );
    }
}
