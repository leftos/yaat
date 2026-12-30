# 16 — Shared words: `src/Yaat.Phraseology`

Part of [Controller AI + Soak Harness](README.md). Everything a controller or a pilot says, as a written text and a spoken one, made by a C# project that references nothing of Yaat.Sim. yaat's terminal and voices use it, and so does airport-life.

Terms: an **utterance** is one transmission, built from **items** (one instruction, report or request each). The **written** text is read on a screen ("runway 28R, taxi via A, B"), the **spoken** one goes to a voice ("runway two eight right, taxi via alpha, bravo"). The **host** is the game that runs it.

## Rulings this rests on

- airport-life gets a written and a spoken text for every controller command and for everything pilots say, read-backs and their own calls included.
- airport-life references the shared projects at a pinned commit.
- The words follow the instruction: nothing is said that it does not hold.

## 1. One project beside the core

`Yaat.Phraseology` stands beside `Yaat.ControllerAi`, and neither references the other. The host maps an instruction of the core to an utterance.

The two have different users: pilots, speech recognition and the clients need words and no controller, and a game with a controller of its own needs words and no core.

It carries the core's rules for determinism (the banned-symbols analyzer: no clock, no random, no platform trigonometry) and formats in the invariant culture only.

**Rejected: one library.** Each change to a read-back would rebuild and re-pin the controller, and the web front-ends would carry it.

## 2. What goes in

```csharp
namespace Yaat.Phraseology;

/// Both texts, made together from the same values, never one from the other.
public sealed record Said(string Written, string Spoken)
{
    public string? WrittenForInstructor { get; init; }      // adds what a student must not see; null = the same
}

public sealed record Utterance(CallsignForms Callsign, Framing Framing, IReadOnlyList<Part> Parts);
public sealed record Part(Condition? When, IReadOnlyList<Item> Items);     // parts join with ", then "

/// The host makes these: an invented airline has its own telephony. Key is what the variant draw hashes ("SWA919").
public sealed record CallsignForms(string Key, Said Full, Said? Short, WakeWord Wake);
public enum WakeWord { None, Heavy, Super }

/// Who is named, and whether the written text says it: yaat's terminal has a column for the callsign, a history has none.
public sealed record Framing(Name? Station, CallsignPlace Spoken, CallsignPlace Written);
public enum CallsignPlace { Left, First, Last }              // Left = left out

/// A name that no rule spells: a fix, an airport, a radio name. How it is spelled otherwise is the slot's to say.
public sealed record Name(string Written, string Spoken);
public sealed record Traffic(Name? Name, WakeWord Wake, string? Tag);      // Tag: in the instructor's text only

public sealed record SpeechStyle(
    bool Varied, LoadBand Band, int Seed, int Second, bool ShortCallsign, bool GroupedFrequency, double? AirspeedKts);

public abstract record Item { private protected Item() { } }
```

- **Items are closed records of plain values**, one per thing said: a taxi with its runway, its path and its hold-short bars; a crossing; an altitude to climb to; a request to push. No `ParsedCommand`, no `AircraftState`, no layout.
- **A condition belongs to a part**: at a fix, at an altitude, behind traffic. "Behind the United, taxi to runway 1R via A, A1" is one part with a condition.
- There are three families: `ControllerItem`, `ReadBackItem` and `PilotCallItem`. A read-back repeats the values of what it answers, so both sides share the value records (`TaxiWords`, `AltitudeWords`, `FrequencyWords`, `ApproachWords` with type, letter and runway apart).
- **Families, not one record per sentence.** The own calls are about a dozen records with a reason or a place as a value, since one per builder would be more than a hundred.
- **Each piece of a path says what it is**, a runway or a taxiway. Today the text is guessed from its letters, which fails once players choose the names.
- **A reason to refuse is a kind with its values.** Texts of the host reach the air today, so one marked kind, `HostReason(Said)`, carries what is not converted yet; yaat uses it and airport-life never does. Converting a reason changes its words, so that is a commit of its own.
- **The library never decides whether something is said**, by whom or when. Triggers, queues, frequencies, airtime, voices and speech rate stay in the host.
- Every output is a `Said`. SAY answers, which are one string today, become one too.

**A written text is complete without its sound.** airport-life speaks at real time only and keeps a text history at other speeds, so its framing writes the callsign. A detail that only one text holds today ("250 ft off centerline") becomes a value of the item, and the instructor's text shows it.

**Nothing is timed from a text of another version.** yaat counts spoken words for airtime, so a reworded sentence moves later calls in a replay. airport-life takes its times from its own rules.

## 3. Names and data stay with the host

| The library holds | The host gives |
|---|---|
| The spellers: letters, digits, runways, taxiways, altitudes, headings, speeds, frequencies, times | Airline telephony, as `CallsignForms` |
| The sentences and their variants | Aircraft type and maker names, as `Name` |
| "heavy", "super", facility functions ("Tower"), stand nouns | Fix, airport, procedure and radio names, as `Name` |
| The model names an airline crew uses ("seven thirty-seven") | Whether a registration may be shortened |

**No data file ships with the library.** `airlines.tsv` comes from OpenFlights under the ODbL, and `aircraft-types.tsv` comes from vNAS with no stated licence. airport-life may be sold, so both stay in Yaat.Sim.

**A taxiway is spelled unless it has a name of its own.** Players name taxiways with a letter and taxilanes with a letter and a number, which the speller says right. A word is spelled letter by letter today; `Name.Spoken` is the way out, which no built item takes yet: each holds a taxiway as its plain name.

## 4. The sentences move, the rule table stays

`PhraseologyRules` serves recognition and read-backs at once. A row holds a sentence and yaat's command for it, about 130 rows exist only to recover recognition errors, and row order decides ties in matching, in read-backs and in the word list for recognition.

So the table stays in Yaat.Sim, with its order, those rows and `CanonicalCommandType`. The library holds each sentence with its variants, and a row refers to it: `new(Phrases.TurnLeftHeading, "TL {hdg}", TurnLeft)`. A test compares the flattened table before and after.

These sentences are the controller's own words as well: "turn left heading two seven zero". Moving them is what gives a game the words for every controller command.

With them go the variant sets, the test that guards what a variant may drop, `VariantPick`, the load bands and the pilot's personality. `DeterministicHash` moves too, and Yaat.Sim uses it from there. The canonical text is part of the hashed text, so a step that only moves words must change no text.

**Rejected: moving the table whole.** It would put yaat's whole command list, strips and radar tags included, into a library another game pins, and every new strip command would edit it.

## 5. The way there

The old classes keep their names in Yaat.Sim as thin shells that fill items and call the library, as the core's steps do. Existing tests stay unedited.

**Built so far:** parts 1, 2 and 3, and from part 5 the clearance, release, taxi-in and closed-traffic requests, the calls on final (by approach or by miles), the approach-assignment request, "how do you hear me?", the two say-again replies, the IFR and VFR airborne check-ins, the position and altitude reports, the follow and spacing calls and the runway-exit unables; all of group A is done.

The built types have no `Key` (on `CallsignForms`) and no `Part` yet: an `Utterance` holds its items directly, so the types of section 2 are the design, not the code.

`ControllerWords.Say` words controllers' items and `PilotWords.Say` the call-ups (`RequestItem`, `StillWaitingOnPushbackItem`, `HoldingShortReadyItem`, `LinedUpReadyItem`) and the requests of part 5 (`ClearanceRequestItem`, `ReleaseRequestItem`, `TaxiInRequestItem`, `ClosedTrafficRequestItem`, `InitialContactRecallItem`, `OnFinalApproachItem`, `OnFinalMilesItem`, `ApproachAssignmentRequestItem`, `NothingToRepeatItem`, `CallsignOnlyItem`, `TowerCheckInItem`, `RadarCheckInItem`, `VfrCheckInItem`) and the position and altitude reports (`MidfieldDownwindReminderItem`, `ShortFinalReminderItem`, `TurningLegItem`, `MidfieldDownwindItem`, `MileFinalItem`, `PassingFixItem`, `LevelItem`, `PassingAltitudeItem`, `LeavingAltitudeItem`) and the follow and spacing calls (`FollowItem`, whose instructor's text is `Said.WrittenForInstructor`) and the runway-exit unables (`ExitUnableItem`, holding an `ExitCall`), and a `CallPlace` at or off a stand holds a `StandName`.

`PilotWords.Say` takes one framing per item kind and refuses any other. Neither `Say` prepares its spoken text for a voice: the host passes it through `SpokenText.Normalize`.

**What proves it:** before a family moves, a temporary test writes every text of that family (written, spoken, instructor's) for its test inputs and for three recorded sessions. After the move the two lists are equal.

| Part | Moves | Lands on |
|---|---|---|
| **0. Types on paper** (YAAT-4503) | Eleven utterances written out as records before any type is built: the eight of the review and three of airport-life's (a taxi clearance, its read-back, a request to push) | the design |
| **1. Base** (YAAT-4504), built | The project, `Said`, the frame, the spellers without data; the two `COPY` lines in yaat-server's `Dockerfile`, which names each project | `main`, then merged into `feat/controller-ai` the same day |
| **2. Controllers on the ground** (YAAT-4504), built | `ControllerSpeech`, standby reasons, `TrafficName`'s sentences, model names | `feat/controller-ai`: they exist only there |
| **3. Pilots' call-ups** (YAAT-4506), built | Request to push, ready to taxi, holding short, lined up: no variants, no traffic names | `main`, merged the same day; may run beside part 2 |
| **4. Sentences and read-backs** (YAAT-4505) | `Phrases` with every controller sentence, the verbalizer, the read-back builders, handler-made read-backs, SAY answers | `main`, after the feature branch has merged |
| **5. The other own calls** (YAAT-4506) | One family a landing: the clearance, release, taxi-in and closed-traffic requests (built), the calls on final, the approach-assignment request, the re-call and the say-again replies (built), the airborne check-ins (built), the position and altitude reports (built), the follow and spacing calls (built), the runway-exit unables (built), then the remaining groups in the comment on YAAT-4506 | `main`, one builder on one branch at a time |

**Why read-backs wait for the merge.** The feature branch changed the assembly of a read-back itself, and `main` changes the same code nearly every day. The own calls differ between the branches in one place, so they need not wait.

**Tower and radar instructions for airport-life before part 4** can be added to the library one at a time, as their rules enter the core.

## 6. Tests in the library

`tests/Yaat.Phraseology.Tests` references the library alone: no navdata, no layout.

- A table per speller, with its edges (runway 1, FL045, 127.2, 10,500).
- A test on a sentence checks its parts: the runway, the taxiways in order, the hold short, both forms. One written-out example per item kind.
- Every item kind has words: a test walks the closed families.
- Every variant holds the same values as the first one.

## 7. Risks

| Risk | Answer |
|---|---|
| A moved text differs by a comma and changes a recorded session's variants | The text lists of section 5, before and after |
| Recognition gets worse | The table and its order stay; its flattened form is compared, and the mapper and biasing tests stay unedited |
| Words drift between the branches | Each family lives on one branch at a time |
| The item types are shaped by yaat's commands | Eleven utterances are written out as records first, three of them airport-life's |

## 8. Eleven utterances as records

Written before the types are built, to show that they hold what is said. The callsign and style are left out.

| Said | Record |
|---|---|
| "Southwest 919, Oakland Ground, runway 30, taxi via T, U, W" | `Framing(Station: Oakland Ground, First, First)`, `Taxi(ToRunway("30"), [Twy T, Twy U, Twy W], Bars: [])` |
| "stand by, traffic Southwest taxiing southeast on W" | `Standby(TrafficMoving(Traffic(Southwest), Southeast, Twy W))` |
| "left heading 270" | `TurnHeading(Left, 270)` |
| "behind the United, taxi to runway 1R via A, A1" | `Part(When: BehindTraffic(Traffic(United, Tag: "UAL456")), [Taxi(ToRunway("1R"), [Twy A, Twy A1], [])])` |
| "cleared direct SUNOL, cross SUNOL at or above 3400, cleared ILS runway 28R approach" | `Direct(SUNOL)`, `Cross(SUNOL, 3400, AtOrAbove)`, `ApproachClearance(Ils, Letter: null, "28R")` |
| "at gate B22, with information Alpha, ready to taxi" | `Request(ReadyToTaxi, At: Stand(Gate, B22), Atis: 'A')` |
| "negative contact, clouds between us, looking" | `TrafficReport(NotInSight, Traffic(null, Tag: "UAL456"), Why: CloudBetween)` |
| "going around, not lined up with runway 28R" | `GoAround(NotAligned("28R", OffCentrelineFt: 250))` |
| airport-life: "Runway 28R, taxi via A, B, W, hold short of runway 28L" | `Taxi(ToRunway("28R"), [Twy A, Twy B, Twy W], Bars: [HoldShort("28L")])` |
| airport-life: its read-back | the same `TaxiWords` in a `ReadBackItem`, `Framing(null, Last, Last)` |
| airport-life: "at stand 14, request pushback" | `Request(Pushback, At: Stand(Stand, 14), Atis: null)` |
