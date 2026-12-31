# Command Input UX

> Read this before touching `CommandInputController`, `ArgumentSuggester`, `AddCommandSuggester`, `FixSuggester`, `SignatureHelpState`, `CommandInputParseResult`, `CallsignArgumentResolver`, `CommandInputView.axaml.cs`, or `MainViewModel.OnCommandText/CaretIndexChanged`.
>
> This is the **client-side, keystroke-to-dropdown** journey that runs *before* a command is sent. The server-bound journey (parse → dispatch → queue) is [command-pipeline.md](command-pipeline.md); per-domain handler effects are [command-handlers.md](command-handlers.md).

## Scope

Everything here lives in `src/Yaat.Client/Services/` (plus one `Yaat.Sim` record, the view code-behind and the pick list's `MainViewModel` partial). It produces two things as the instructor types:

- **Autocomplete** — a dropdown of `SuggestionItem`s (callsigns, command verbs, runways, fixes, literals, modifiers, macros).
- **Inline signature help** — a one-line parameter hint with the active parameter highlighted.

It also performs **one** server-bound mutation: `CallsignArgumentResolver.TryRewrite` rewrites partial callsign arguments to canonical form in the send path. That is the single point where this subsystem touches the server-bound flow described in [command-pipeline.md](command-pipeline.md).

**Not in scope (do not document here):** `ShownRouteBuilder.cs` shares the `Services/` folder but is the route builder behind the Scope's pilot-lens intent path (consumed by `ScopeIntentPaths`). It has nothing to do with input UX — it belongs to a radar/route-overlay doc.

## File map

| File | Role |
|---|---|
| `CommandInputController.cs` | The parse pass (`ParseCommandInput`, the one parse that drives both the suggestion and signature pipelines), the autocomplete dispatch chain (`UpdateSuggestions`), signature-help entry (`UpdateSignatureHelp`), history nav, accept flow, condition-prefix peel, the inline macro/callsign/verb/condition suggesters, the FixDb binary search. |
| `CommandInputParseResult.cs` | The immutable 16-field positional record consumed by both autocomplete and signature help. |
| `ArgumentSuggester.cs` | Registry-driven argument suggestions from `CommandRegistry` metadata (overload literals, runway/fix/approach/callsign/pattern-leg by `TypeHint`, compound modifiers). |
| `AddCommandSuggester.cs` | The `ADD` positional state machine (a hard-coded custom path): rules/weight/engine options, position (`@spot` parking names, runways, arrival routes), type/airline overrides. |
| `FixSuggester.cs` | Two-tier fix name suggestions from FixDb (route fixes, then a prefix-gated navdata scan). |
| `SignatureHelpState.cs` | Observable state for the signature-help tooltip: overload set, `FindBestOverload` scoring, part rendering, overload cycling and navigation, the active parameter, dedup. |
| `CallsignArgumentResolver.cs` | Send-path partial-callsign rewrite of argument tokens. |
| `CommandFields.cs` | The favorite-field state of the command box (pure): the field names favorites declared and the field selected now; `NamesIn`, `Unfilled`, `NextUnfilled`, `LeaveCurrent`. |
| `CallsignMatcher.cs` | Shared exact-then-substring matching with ambiguity detection. |
| `AmbiguousCallsign.cs` | A word that matches several aircraft: the word, its span in the text it was read from, and the candidates. |
| `CommandInputController.CallsignPick.cs` | The suggestion list as the callsign pick list: `OpenCallsignPick`, the rows, `IsPickingCallsign`, `HighlightedPick`, `PickNumbered`. |
| `CallsignPickItem.cs` | A pick row: a `SuggestionItem` with its digit and the aircraft's whereabouts. |
| `ViewModels/MainViewModel.CallsignPick.cs` | `ICallsignPickSink`, `SendFromCommandBox`, `TryKeepPick`, `RefuseAmbiguousCallsign`. |
| `Views/CommandInputView.CallsignPick.cs` | The pick list's keys and clicks (`TryHandlePickKey`, `OnPickTapped`) and the held-key guard round `OnCommandKeyDown` (`AttachCommandKeys`). |
| `CommandSignature.cs` (Yaat.Client.Services) | `SignaturePart` record (one rendered token of the hint; an AXAML `DataType` dependency). |
| `Commands/CommandSignature.cs` (Yaat.Sim) | `CommandSignature` / `CommandSignatureSet` / `CommandParameter` records; the `CommandSignatureSet.FromDefinition` factory expands a `CommandDefinition`'s overloads. |
| `Views/Authoring/CommandSuggestBox.axaml(.cs)` | The same autocomplete hosted in the Scenario Editor's preset-command and initialization-trigger boxes (see Scenario Editor command box). |
| `CommandInputView.axaml.cs` | Key handling (Tab/Enter accept, Up/Down select-or-history, Escape, Alt+arrows) for suggestions and history, popup visibility gating. |
| `SuggestionItem.cs` | Suggestion display model (text, kind, description) |

## The parse-once contract

Both autocomplete and signature help consume the **same** `CommandInputParseResult`, produced once per keystroke or caret move by `CommandInputController.ParseCommandInput(text, caretIndex, scheme)`.

There is no second parse for signature help — `UpdateSignatureHelp` calls `ParseCommandInput` again, but it is the same static method over the same inputs, so the contract is "parse describes the token at the caret, both consumers read from it."

The result is an immutable record (`CommandInputParseResult.cs`). It is **positional with no per-field XML docs** — read this table before constructing or destructuring it:

| # | Field | Meaning |
|---|---|---|
| 0 | `CurrentFragment` | The fragment (between `;`/`,`) containing the caret, leading whitespace stripped. |
| 1 | `ConditionVerb` | The detected condition keyword (`LV`/`AT`/`AS`/`ATFN`/`ONHO`/`GIVEWAY`/`BEHIND`), normalized; `GW` reports as `GIVEWAY`. Null if no prefix. |
| 2 | `StrippedFragment` | The fragment with its condition prefix removed. Empty while still typing the condition argument. |
| 3 | `Tokens` | Whitespace-split tokens of the stripped fragment. If a leading callsign was peeled (see below), it is synthetically prepended so the verb lands at index 1. |
| 4 | `VerbIndex` | Index of the verb token in `Tokens` (0 = direct verb, 1 = after callsign), or -1 if no known verb. |
| 5 | `Verb` | The matched alias text, or null. |
| 6 | `CommandType` | Resolved `CanonicalCommandType?`. |
| 7 | `Definition` | `CommandRegistry.Get(CommandType)`, or null. |
| 8 | `Aliases` | The scheme's aliases for the command (falls back to `Definition.DefaultAliases`). |
| 9 | `ParameterIndex` | Caret position **relative to the verb**: `ActiveTokenIndex - VerbIndex - 1`. Clamped to >= -1. |
| 10 | `TypedArgs` | All tokens after the verb regardless of caret, so signature help can score overloads with full info. |
| 11 | `HasTrailingSpace` | Whether the active position is an empty insertion slot at the end. See the footgun on the un-parenthesized expression. |
| 12 | `CaretIndex` | The (clamped) caret index in full-text coordinates. |
| 13 | `ActiveTokenStart` | Full-text start offset of the active token (= caret when on an insertion point). |
| 14 | `ActiveTokenEnd` | Full-text end offset of the active token (= caret when on an insertion point). |
| 15 | `ActiveTokenIndex` | Index of the active token in `Tokens`, or `Tokens.Length` for a trailing insertion slot. |

**"Active token" means the token at the caret, not the trailing token of the text.** Editing mid-string suggests for the token under the cursor (`ParseCommandInput` scans `tokenBounds` for the one straddling `caretIndex`). A test that assumes trailing-token behavior is wrong.

`ParseCommandInput` returns null for empty text, an all-whitespace fragment, or a zero-token stripped fragment. Both consumers treat null as "dismiss."

## Caret / offset model

All bounds in the parse result are **full-text coordinates**, not fragment-relative, so a suggester can splice directly into the original string.

- **Fragment location.** Walk backward from the caret to the nearest `;`/`,` for `fragmentStart`, forward for `fragmentEnd`. `contentStart` skips leading spaces.
- **Override prefix.** A leading `** ` (optional whitespace, two stars, at least one space; `CommandInputController.OverridePrefixLength`) is not command syntax. In the first fragment `contentStart` moves past it, so `** UAL1 FH 270` parses exactly like `UAL1 FH 270`; every bound stays a full-text offset, so accepting a suggestion splices into the original line and keeps the prefix. A caret still inside the prefix makes `ParseCommandInput` return null (nothing to suggest). `MainViewModel.StripOverridePrefix` strips the send side through the same `OverridePrefixLength`, so the two cannot drift. `**` with no following space is not a prefix.
- **Tokenization.** `TokenizeWithBounds` (in `CommandInputController`) produces tokens plus `(Start, End)` spans offset by `strippedStartInText`, so every span is already in full-text coordinates.
- **Active token vs insertion point.** If the caret sits inside a token's `[Start, End]`, that token is active and `HasTrailingSpace` is false locally. If the caret is in whitespace, `ActiveTokenStart == ActiveTokenEnd == caret`, `ActiveTokenIndex` is the next-token slot, and the local trailing-space flag is true (`ParseCommandInput`). Autocomplete reads `isInsertionPoint = ActiveTokenStart == ActiveTokenEnd` to decide whether to flood callsign/verb options.
- **ParameterIndex math.** `paramIndex = ActiveTokenIndex - VerbIndex - 1` (`ParseCommandInput`). So `paramIndex == 0` is "the first argument" whether the verb is at token 0 (`FH 270`) or token 1 (`UAL1 FH 270`). Off-by-one here silently shifts every suggestion.
- **Leading-callsign peel.** `CommandInputController.FindLeadingCallsignEnd` detects `<callsign> <CONDITION> ...` and returns the offset past the callsign so `StripConditionPrefix` sees the bare condition. After tokenizing the post-condition portion, the callsign is **synthetically prepended** at index 0 (`ParseCommandInput`) so the verb-finder picks the post-condition verb at index 1.

## Condition prefixes

A fragment may begin with a condition prefix: `LV <alt>`, `AT <fix/FRD>`, `AS <tcp>`, `ATFN <dist>`, `ONHO`, `GIVEWAY <cs>`, `BEHIND <cs>`, or `GW <cs>`. `CommandInputController.StripConditionPrefix` removes it and reports three things via `out` parameters:

- `conditionVerb` — the normalized keyword (`GW` → `GIVEWAY`).
- `conditionPrefixLen` — characters consumed by the prefix.
- `strippedStartInFragment` — where the post-condition body starts in the fragment, so cursor positions map correctly.

`ONHO` is the **zero-arg** special case (`keywordHasArg = false` in `StripConditionPrefix`): the body starts right after the keyword + space, not after an argument.

When the caret is still inside the condition argument (or the prefix itself), `ParseCommandInput` returns a **partial** result: `StrippedFragment` empty, `Verb`/`Definition` null, `VerbIndex == -1`, and `ActiveToken*` describing the contiguous non-space run under the caret (`FindActiveTokenBounds`).

`UpdateSuggestions` then branches on `ConditionVerb`: `AT` → fix suggestions for the active token; `GIVEWAY`/`BEHIND` → callsign suggestions (`UpdateSuggestions`).

> **Three keyword tables must stay in sync.** `IsConditionKeyword`, `HasConditionPrefix`, and the `StripConditionPrefix` switch each enumerate the condition keywords independently. Adding a new condition keyword means editing all three.

## Autocomplete dispatch chain

`CommandInputController.UpdateSuggestions` clears the list, parses, and runs an **ordered** branch chain. The first branch that produces suggestions wins:

1. **Suppression gate.** If `_pendingSuppressions > 0`, decrement, clear, hide, return. (See accept flow.)
2. **History reset.** If navigating history, reset.
3. **Chat-prefix gate.** `StartsWithChatPrefix` on the text after any `** ` override prefix → clear, hide, return. A line whose first non-whitespace character (after that prefix) is `'`, `/`, or `>` is broadcast chat, not a command (the same prefix set `MainViewModel.SendCommandAsync` routes to `SendChatAsync`).

   Without this gate a chat line containing a `,`/`;` — e.g. `/tell him, FH 270` — would have its trailing fragment parsed as a `FlyHeading` command and pop suggestions. `UpdateSignatureHelp` applies the same gate first.
4. **Condition-argument branch.** Empty `StrippedFragment` → fix/callsign suggestions for the condition arg (above).
5. **Flood-suppression setup.** `hasUserPartial = activePartial.Length > 0 || isInsertionPoint` (`UpdateSuggestions`, where `activePartial` is the text before the caret). This suppresses the "flood of all options" case where the caret is dropped at offset 0 of a non-empty token with no typed prefix. It gates the first-token, leading-callsign and verb branches (7–9), not the argument suggesters.
6. **Macro (`!`).** Active token starts with `!` → `AddMacroSuggestions` (matches `Macros` by base name).
7. **First-token flood** (`ActiveTokenIndex == 0`, `VerbIndex <= 0`, `hasUserPartial`) → callsign + command-verb + condition suggestions together (the single-token context could be any of the three).
8. **Callsign-at-index-0** (`ActiveTokenIndex == 0`, `VerbIndex == 1`) → callsign suggestions only.
9. **Verb position** (`ActiveTokenIndex == 1`, first token is not a verb) → command-verb suggestions.
10. **`AddCommandSuggester.TryAddAddArgumentSuggestions`** — the `ADD` positional state machine.
11. **`ArgumentSuggester.TryAddArgumentSuggestions`** — registry-driven argument suggestions.
12. **`FixSuggester.TryAddFixSuggestions`** — `DCT`-fix context.

`MaxSuggestions = 10` (`CommandInputController`) caps every autocomplete list. The callsign pick list is not capped (see Callsign pick list).

**Callsign lists filter by the whole word.** Every callsign list (the leading callsign, the `GIVEWAY`/`BEHIND` condition argument, `FOLLOW`, `CVA FOLLOW` and the other callsign arguments) keeps the aircraft whose callsign contains the whole word the caret is in, because accepting replaces all of it: `asa` typed in front of `1225` lists `ASA1225`, not every `ASA` flight. An exact callsign is listed first (`CallsignMatcher.Suggested`).

On the first word, where a callsign may stand, commands and conditions filter by the whole word too, so that none is highlighted over a callsign that matches nothing. Every other list filters by the text before the caret.

With the caret at the start of the leading callsign no list opens. At the start of a callsign argument the list opens, filtered by the whole word, with nothing highlighted.

**Auto-highlight.** After suggestions are (re)built, `AutoHighlightTopSuggestion` pre-selects index 0 — but **only when the user has typed a non-empty partial for the active token** (text before the caret). An empty insertion slot (`EXT ` with trailing space) stays unselected so Enter sends the bare command instead of auto-expanding to the first flooded option.

This is what makes Enter (with the auto-expand preference on) equivalent to Tab+Enter without arrow-keying first; both `UpdateSuggestions` exit points (the condition-argument branch and the main chain) apply it.

`AddCommandVerbSuggestions` ranks candidates: 0 = exact alias, 1 = alias-prefix or `SyntaxPatterns` prefix (e.g. typing `T` matches `T{n}L`), 2 = label substring (in `CommandInputController`). Delayed/deferred aircraft only see spawn commands (`DelayedOnlyCommands`). `IsCompleteSyntaxPattern` suppresses the syntax-pattern match once the token already looks like a complete `T{digits}L/R`.

## Registry-driven argument suggestions

`ArgumentSuggester` is **metadata-driven**. It reads `CommandDefinition.Overloads` and classifies the parameter at `ParameterIndex`:

- It first checks `ArgMode` and bails if `None` or `ParameterIndex < 0` (`TryAddArgumentSuggestions`). `ArgMode` is *derived* from the overloads + modifiers (`CommandDefinition.ArgMode`), not hand-set.
- `OverloadMatchesPrecedingArgs` (in `ArgumentSuggester`) ensures earlier **literal** parameters match what the user actually typed before an overload contributes a suggestion.
- The parameter's `TypeHint` is matched by **substring**: `runway`, `fix name`, `approach ID`, `callsign`, `pattern leg` (`IsRunwayHint`/`IsFixHint`/`IsApproachHint`/`IsCallsignHint`/`IsPatternLegHint`; each is a private method in `ArgumentSuggester.cs`). Literals come from `param.IsLiteral`.
- `CompoundModifiers` keywords are offered (`AddCompoundModifierSuggestions`, skipping non-repeatable modifiers already typed) once the modifier gate opens: from slot 0 for a command with any parameterless overload (`CROSS `, `CTO `, `CLAND `, `EL `), otherwise once every overload has `ParameterIndex >= RequiredBeforeModifiers` — its fixed parameter count, and at least 1, so a command whose only overload is a trailing repeatable (`TAXI`'s `route…`) keeps its first slot for the route, plus any `CompoundModifier` flagged `StandsAlone` (a complete form at the first slot by itself: `TAXI`/`RTAXI`'s `RWY`, `@` and `$`). At that slot `OfferableModifiers` returns only the stand-alone ones, listed after the taxiway names with dropdown room reserved for them at the row cap; `HS`, `CROSS`, `NODEL` and `EXP` wait for a route token, and every later slot is unchanged.

  A trailing repeatable parameter keeps offering its own values past its declared index (`TAXI C D ` offers taxiways and the keywords; `CROSS 28R ` offers runways and `HS`). `OfferableModifiers` drops a `LeadingTokenOnly` modifier from the keyword list past parameter 0.

**Because this is metadata-driven, adding a normal command needs ZERO suggester code** — declare its `Overloads`, `CompoundModifiers`, `SyntaxPatterns`, and `TypeHint` strings in `CommandRegistry`, and the suggestions follow.

**The self-contained sigils.** `TAXI`, `PUSH`, `TAXIAUTO` and `TAXIALL` declare `@` (parking/helipad stand) and `$` (taxi spot) as `CompoundModifier`s whose keyword and value are one token (`@NEW1`, `$S7`), so `FindActiveModifier` never opens an argument region for them.

Before the overload hints, `TryAddSigilSuggestions` looks the partial's first character up in the definition's modifiers (`FindSigilModifier`): `@` offers `CommandInputController.StandNamesProvider` (Parking + Helipad nodes — exactly what the server's `@name` lookup `FindHelipadByName ?? FindParkingByName` accepts), `$` offers `SpotNamesProvider`, and the path claims the slot so `FixSuggester` never fills a sigil token with navdata fixes.

Two guards: a sigil inside another modifier's argument region (`TAXI A HS @` is a hold-short target the server rejects) gets nothing, and a modifier marked `LeadingTokenOnly` (the sigils of `PUSH`, `TAXIAUTO` and `TAXIALL` — their parsers read a sigil off the first argument token only, and `ParsePushback` refuses one anywhere later) is offered at parameter 0 alone, by this path and by the keyword list.

This set is deliberately narrower than ADD's `ParkingNamesProvider` (Parking + Helipad + Spot), because ADD's `@` resolves `FindParkingByName ?? FindSpotByName`.

**The one custom path inside `ArgumentSuggester`:** `CVA FOLLOW <callsign>`. The `ClearedVisualApproach` definition declares only a `runway` overload (in `CommandRegistry`); its `LEFT|RIGHT|FOLLOW <cs>` modifiers are a custom server-side parser, not registry metadata. So `ArgumentSuggester` special-cases it: if `ParameterIndex >= 1` and the previous typed arg is `FOLLOW`, it offers callsign suggestions and returns (`AddRegistrySuggestions`).

Runway, approach, and fix suggestions are sourced per-context: runways from `NavigationDatabase.Instance.GetRunways(primaryAirportId)` (both ends unless they're equal); approaches from `GetApproaches(targetAircraft.Destination)` (`EAPP` also offers `VIS{rwy}` per runway end of the destination, after the published approaches, described "Visual approach"); fixes via `FixSuggester` (below).

## The ADD command grammar

`AddCommandSuggester` is a **hard-coded positional state machine** driven by `parsed.ParameterIndex` (called `completedArgs`). `ADD` always lives at token index 0. The positional grammar:

| `completedArgs` | Suggestions |
|---|---|
| 0 | `I` (IFR) / `V` (VFR). |
| 1 | `S` (Small) / `L` (Large) / `H` (Heavy). |
| 2 | Engine, gated by the weight token: Small → `P`/`T`, Large → `T`/`J`, Heavy → `J` (`AddEngineOptions`). |
| 3 | Position: `@spot` (primary-airport parking/helipad/spot names via `CommandInputController.ParkingNamesProvider` if partial starts with `@`; the `@fix alt` variant has no autocomplete), `-bearing` hint, or runway designators (`AddPositionSuggestions`). |
| >= 4 | Variant-dependent: bearing variant (`-`) needs >= 6; fix variant (`@`) needs >= 5; runway variant offers a distance hint at 4, then type/`*`airline overrides (`AddTypeAndAirlineOverrides`). |

Type and airline names come from `AircraftGenerator.GetTypesForCombo` / `GetAirlines`, scoped to the parsed weight + engine. **Changing the `ADD` grammar requires touching this file** — it is not metadata-driven.

## Fix suggestions and the no-global-pickers rule

`FixSuggester` is **two-tier and per-aircraft scoped**:

- **Tier 1 — route fixes.** `CollectRouteFixNames` gathers the selected aircraft's `NavigationRoute`, its expanded filed `Route`, departure, and destination. These render as `SuggestionKind.RouteFix` ("Route").
- **Tier 2 — navdata prefix scan.** `AddNavdataFixSuggestions` binary-searches the sorted `AllFixNames` for the prefix and walks forward while names match.

> **`AddNavdataFixSuggestions` early-returns when no prefix is typed** (in `FixSuggester`) — it never floods the ~40k navdata fixes. This is the enforcement point of the project's **no global navdata/CIFP pickers** rule: suggestions are per-aircraft scoped (Tier 1) plus a prefix-gated scan (Tier 2). Do not "helpfully" show all fixes.


## Signature help

`UpdateSignatureHelp` dismisses unless there's a verb + definition, and waits until the user has typed past the verb (a space after it). It then builds `CommandSignatureSet.FromDefinition(Definition, Aliases)` (`Commands/CommandSignature.cs`), which turns each `CommandOverload` into a `CommandSignature`, and calls `SignatureHelp.Show(set, ParameterIndex, TypedArgs)`.

`SignatureHelpState.FindBestOverload` is a **hand-tuned additive scoring heuristic**:

1. **Eliminate by literal.** For finished args (`j < paramIndex`) a literal parameter must match exactly; for the in-progress arg (`j == paramIndex`) the literal must *start with* the typed prefix (so `CTO R` keeps `RH`/`RT` eligible). Failing this eliminates the overload.
2. **Score the survivors:**
   - `+30` if the overload still has a parameter slot at the cursor (stops `ELB 28L ` from showing the 1-arg overload after the cursor moved past it).
   - `+10` if args are typed and the overload has parameters.
   - `+5` if the parameter count equals the typed-arg count; else `+2` if it has more.
   - `+20` per typed arg that matches a literal parameter name.
   - `+8` for the bare overload when no args are typed.

`BuildParts` (`SignatureHelpState`) renders the hint: the first alias as the verb, then each parameter as plain text (literal), `[name]` (required), or `[name?]` (optional), with the active parameter flagged. The result is `IReadOnlyList<SignaturePart>` (`Text`, `IsParameter`, `IsActive` — `Yaat.Client.Services` `CommandSignature.cs`). `NextOverload`/`PreviousOverload` cycle when more than one overload exists (Alt+Down/Alt+Up — see view).

> **Don't eyeball the weights.** Changing a single weight can flip which overload shows for ambiguous commands like `CTO`/`ELB`. Adjust against `SignatureHelpStateTests` / `CommandSignatureRegistryTests`, not by inspection.

## Token replacement and accept flow

`CommandInputController.BuildTokenReplacement` splices a chosen value into the active token's span (the whole word, text after the caret included), preserving the suffix, guaranteeing exactly one space before the next token, and appending a trailing space at end-of-text. Every suggester calls it so insertion is uniform; the returned caret lands one space past the inserted value.

`AcceptSuggestion` returns `(Text, Caret)` from the selected item and **sets `_pendingSuppressions = 2`** — the accept mutates `CommandText` then the caret, firing two change events; both must be swallowed or the dropdown immediately re-pops on the freshly-inserted token. `NavigateHistory` sets `_pendingSuppressions = 1` for its single text-replacement event.

> **A new accept path must set the suppression counter** to match the number of `Text`/`Caret` change events it triggers, or suggestions re-pop after acceptance.

## Send-path callsign rewrite — the one server-facing touchpoint

`CallsignArgumentResolver.TryRewrite` runs in `MainViewModel.TryResolveCallsigns` (`MainViewModel.TextSend.cs`) **after** macro expansion (`TypedCommandText.TryExpandMacros`, which calls `MacroExpander.TryExpand`) and `CallsignPrefixResolver.Resolve`, **before** the command is sent. It is the only place this subsystem mutates the server-bound string; everything after it is [command-pipeline.md](command-pipeline.md).

What it does:

- **Block-by-block.** `SplitBlocks` preserves `;`/`,` separators verbatim so structure round-trips.
- **Allowlist.** Only `Follow`, `FollowGround`, `ReportTrafficInSight`, `ReportTrafficInSightForced` (`GenericCallsignArgCommands`), plus the `CVA FOLLOW` custom scan and `GIVEWAY`/`BEHIND` condition arguments, get partial-callsign resolution. For the generic commands it inspects the overloads that can take the typed number of arguments and rewrites an argument slot whose `TypeHint` contains `callsign` in one of them, so the clock position of `RTIS 3 5 N C172` is left alone.
- **`CallsignMatcher.Match`** resolves each token: exact → leave (already canonical); unique substring → rewrite; none → leave untouched (the server rejects at exec time, matching typo behavior); ambiguous → abort with an `AmbiguousCallsign` (see Callsign pick list). Of several substring matches, delayed aircraft are set aside: one remaining active aircraft is the unique match, anything else is ambiguous. The leading-callsign resolver (`CallsignPrefixResolver`) matches through the same method.

> A command whose parameter merely has a `callsign` `TypeHint` (e.g. `ACCEPT`) is **intentionally not** partial-resolved. The server's `FindAircraft` stays exact-match-only; partial resolution is a client convenience reserved for the allowlist.

## Callsign pick list

A send refused for an ambiguous callsign, leading or argument, reports the message and, from the command box, opens the suggestion list with one `CallsignPickItem` per candidate, the first highlighted. It is the ordinary list, so whatever rebuilds or closes that list ends the question.

- **Who asks.** `RefuseAmbiguousCallsign` offers the candidates to a sink that implements `ICallsignPickSink`, which only `CommandLineSink` does. The list opens only while `SendFromCommandBox` runs, so a favorite button or the automation, which send through the same sink, get the message alone.
- **What a row completes.** Each row's `InsertText` is the typed line, `** ` prefix included, with the callsign in place of the word. A word that stands inside or behind a macro completes the expanded command instead.
- **Keys.** `TryHandlePickKey` runs before the ordinary key switch: Enter picks the highlighted row and sends, Tab picks without sending, and an unmodified 1 to 9 (top row or number pad) picks that row and sends, unless the key is the push-to-talk binding. A click on a row sends too. Up/Down and Escape are the ordinary list's.
- **Held keys.** The key whose press opened the list or made a pick is ignored until it is released (Avalonia has no repeat flag), so auto-repeat neither picks from a list the user has not read nor types into the line. Losing focus or deactivating the window forgets it.
- **Selection.** A line with no leading callsign of its own is for the aircraft selected when it was refused; a change of selection closes its list and sends nothing. A rebuild of the aircraft list (a spawn or deletion), which clears the selection and puts it back, is no change. A line that begins with a callsign keeps its list, and a pick sends nothing once that aircraft has left.
- **After a pick.** `PickCallsign` sets the text and caret, then calls `DismissSuggestions` rather than setting `_pendingSuppressions`. A pick goes through only while the picked callsign still names its aircraft exactly (`TryKeepPick`); otherwise nothing is sent, the line stays as typed and the status says no aircraft matched.

## Favorite fields

A favorite whose text holds macro placeholders (`&1`, `&name`, the `MacroDefinition.ParamSlotRegex` pattern, shared with `MacroExpander`) loads into the box instead of sending. A route-fix alias (`RouteFixAliasNames.IsAlias` in `Yaat.Sim/Commands`: `&rte` or `&nav`, alone or with digits) is no field, so `CommandFields.NamesIn` leaves it out and a favorite holding only aliases sends at once. `CommandFields` (`Services/CommandFields.cs`) is the pure state: the names favorites declared and the field selected now with the text before and after it. `MainViewModel.Favorites.cs` keeps one (`_favoriteFields`, reset when the box empties).

The view model asks the view to select a span through `RequestCommandInputSelection`, routed to the docked or popped-out box as `RequestCommandInputFocus` is.

A field is unfilled while its `&name` stands in the box. On Tab and Enter, `CommandInputView` first checks `HasUnfilledFavoriteField`: `TryLeaveFavoriteField` applies the value (one value replaces every field of that name, a blank one restores `&name`, text edited around the field is left alone) and selects the next unfilled field after the caret, wrapping to the first.

A press that begins with a field left to fill never accepts a suggestion: Tab stops after leaving the field, and Enter sends the text as typed once none is left. A press that begins with no field left takes its usual path.

The send is the typed one (`TypedCommandText.TryExpandMacros` and the rest), so an `&` typed by hand is sent as it stands.

## Scenario Editor command box

`CommandSuggestBox` (`Views/Authoring/`) is the command box of a Scenario Editor preset row and of an initialization trigger row: a `TextBox` with its own `CommandInputController` and a popup under the box, the signature line above the suggestion list. It is a second host of the console's pipeline, not a second suggester.

- **No callsign prefix.** The controller is built with `AllowsCallsignPrefix = false`: the first token offers verbs and conditions only, never callsigns, a second token after an unknown first token gets no verb suggestions, and every suggestion reads the `selectedAircraft` argument as its aircraft. The `aircraft` list passed to `UpdateSuggestions` is empty.
- **The preset's aircraft is the context.** `SuggestionAircraft` is built from the detail panel's fields (`ScenarioPresetRowViewModel.SuggestionAircraft`: callsign, type, departure, destination, route), so fix, procedure and approach suggestions come from that flight plan; `PrimaryAirportId` is the scenario's primary airport, for runways. A trigger row sets no aircraft.
- **Keys** (a tunnel handler, before the views' own Enter commit): Tab accepts the highlighted suggestion and keeps the focus, and with nothing highlighted it is not handled, so focus moves on; Up/Down move the selection; Escape closes the popup; Enter closes the list and commits the typed text, never the suggestion. A click on an item accepts it and the box keeps the focus (the list and its items are not focusable). Loss of focus closes the popup.
- **Accept suppression.** `Apply` sets the accepted text and caret under a guard, then calls `UpdateSuggestions` twice, which satisfies the two-event suppression of `AcceptSuggestion` however many events Avalonia raises.
- **Commit.** The commit command rides in the box's `Tag`, so the views' existing Enter and focus-loss commit handlers treat it as any text field.

## Integration and threading

- **Triggers.** `MainViewModel.OnCommandTextChanged` and `OnCommandCaretIndexChanged` call `UpdateSuggestions` + `UpdateSignatureHelp`. `OnCommandTextChanged` clamps the caret to the new length first; `OnCommandCaretIndexChanged` skips updates while history navigation is active.
- **Injection points.** `_commandInput.Macros` is set from preferences; `NavDbReady` flips true when the nav database loads; `PrimaryAirportId` is set on scenario/timeline bootstrap and cleared on disconnect (`ApplyScenarioBootstrap` and `ApplyRecordingResult` set it, `ClearScenarioState` clears it).
- **Key handling** (`CommandInputView.OnCommandKeyDown`): Tab accepts (auto-selecting index 0 if none selected); Enter auto-expands the highlighted suggestion (gated on `Preferences.AutoExpandSuggestionOnEnter` and `SelectedSuggestionIndex >= 0` — usually satisfied by the auto-highlight above) then sends; Up/Down select within the dropdown or navigate history when it's closed; Escape dismisses popups or clears the input; Alt+Up/Down cycles signature-help overloads.

  While the callsign pick list is open, its own Enter, Tab and digit keys come first (see Callsign pick list).

  With a favorite field left to fill, Tab and Enter act on the field first (see Favorite fields).
- **History recall is aircraft-filtered.** Each `CommandHistory` entry is a `CommandHistoryEntry(Callsign, Command)` — the callsign-less command text plus the aircraft it was sent to (empty for global/untargeted commands). `MainViewModel.AddHistory` also records chat messages (the `'` `/` `>` prefixes) and client-only dot commands, aliases and `*T` input with an empty callsign, so they recall like any global command. The view passes `vm.GetRecallHistory()` (not the raw `CommandHistory`) to `NavigateHistory`: with an aircraft selected it returns only that aircraft's commands plus untargeted ones; with none selected it returns all.

  The controller's typed-prefix filter composes on top. `OnSelectedAircraftChanged` calls `ResetHistoryNavigation()` so a selection change doesn't leave the recall index pointing into the previously-filtered list. Persisted per scenario as `Dictionary<string, List<CommandHistoryEntry>>` in `UserPreferences`.
- **Popup gating.** Two `CommandInputView` instances share one `MainViewModel`. The popup `IsOpen` is driven from code-behind, gated on `IsVisible` (`CommandInputView.OnCommandInputPropertyChanged`), so the hidden embedded instance never pops a dropdown at screen (0,0).

## How to add suggestions for a new command

1. **Declare metadata in `CommandRegistry`** — `Overloads` (with `TypeHint` strings `runway` / `fix name` / `approach ID` / `callsign` / `pattern leg` where you want contextual suggestions), `CompoundModifiers`, and `SyntaxPatterns`. The suggesters are metadata-driven, so this usually needs **no suggester code**.
2. **Only touch suggester code for the custom paths** — `ADD` (`AddCommandSuggester`) and `CVA FOLLOW` (special-cased in `ArgumentSuggester` and `CallsignArgumentResolver`).
3. **If an argument is a partial-resolvable callsign**, add the command to `GenericCallsignArgCommands` in `CallsignArgumentResolver` (a `callsign` `TypeHint` alone does not opt in).
4. **The completeness guard** in `CommandSignatureRegistryTests` enforces that every `CanonicalCommandType` has registry coverage — run it after registry changes.

## Footguns

- **`CommandInputParseResult` is a 16-field positional record with no per-field docs.** Use the table above; don't reconstruct field order from memory. Its `HasTrailingSpace` argument is computed with an **un-parenthesized mixed `&&`/`||`** expression — `hasTrailingSpaceAtCursor || fragmentHasTrailingSpace && activeTokenIndex >= tokens.Length` (in `CommandInputController.ParseCommandInput`). C# precedence binds the `&&` first; read it as `A || (B && C)`. Touch with care.
- **`ParameterIndex` is verb-relative** (`ActiveTokenIndex - VerbIndex - 1`). The same `paramIndex == 0` means "first arg" whether the verb is at token 0 or 1. Off-by-one silently shifts every suggestion.
- **Active token = token at the caret, not the trailing token.** Mid-string edits suggest for the token under the cursor.
- **`_pendingSuppressions`.** `AcceptSuggestion` sets it to 2 (Text + Caret events); `NavigateHistory` sets it to 1. A new accept path that forgets this re-pops the dropdown after acceptance.
- **Suggesters are metadata-driven, except `ADD` and `CVA FOLLOW`.** Adding a normal command needs no suggester code; changing `ADD` or `CVA` does.
- **`TypeHint` matching is fragile substring matching** (`param.TypeHint.Contains("callsign")`). Renaming a `TypeHint` string in the registry silently breaks the corresponding suggestion path with no compile error.
- **`CallsignArgumentResolver` uses an explicit allowlist.** A `callsign` `TypeHint` alone does not opt a command into partial resolution; the server's `FindAircraft` stays exact-match by design.
- **`FixSuggester` returns nothing with no prefix typed.** This is the enforcement point of the no-global-pickers rule. Don't show all fixes.
- **Three condition-keyword tables must stay in sync** — `IsConditionKeyword`, `HasConditionPrefix`, and the `StripConditionPrefix` switch.
- **`FindBestOverload` is hand-tuned scoring** (`+30`/`+20`/`+10`/`+8`/`+5`/`+2`). Adjust against the signature-help and registry tests, not by eyeballing.
- **Two `CommandInputView` instances share one VM.** Popup `IsOpen` is gated on `IsVisible` in code-behind so the hidden instance never pops at (0,0).
- **`ShownRouteBuilder.cs` is not input UX.** It lives in `Services/` but builds the Radar's pilot-lens intent path (consumed by `ScopeIntentPaths`). Do not document or wire it here.
