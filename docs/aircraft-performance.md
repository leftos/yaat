# Aircraft Performance & Contributor Corrections

How YAAT resolves per-type aircraft performance, and how to submit a correction when a type
flies wrong (climbs too fast, approaches too fast, wrong ceiling, etc.).

## Where performance comes from

`AircraftPerformance` (`src/Yaat.Sim/AircraftPerformance.cs`) is the single entry point for every
performance value the simulation needs (climb/descent speeds and rates, approach/pattern speeds,
accel/decel, turn rate, ceiling). It resolves each value through four layers, in order:

1. **`AircraftProfiles.json`** (`src/Yaat.Sim/Data/`) — ~160 per-type profiles derived from
   Eurocontrol **BADA** data. This is the bulk source. `AircraftProfileDatabase.Get(type)` returns
   one, stripping prefixes (`H/`) and falling back to a **sibling** type
   (`AircraftProfileSiblings.json`, e.g. `B789 → B788`) when there is no direct entry.
2. **FAA ACD** (Aircraft Characteristics Database, fetched + cached per-AIRAC) — authoritative
   certification **Vref** (approach speed), engine class, and engine count.
3. **`EurocontrolProfileCorrectionAdapter`** — corrects six profile fields at runtime using the ACD
   Vref as ground truth, because the BADA approach speeds run ~20% high. Corrected fields:
   `FinalApproachSpeed`, `PatternSpeed`, `BaseSpeed`, `InitialApproachSpeed`, `ClimbSpeedInitial`,
   `ClimbRateInitial`. `FinalApproachSpeed` for a fixed-wing type with no ACD Vref is the profile
   landing speed (APD Vat); helicopters and vehicles keep the raw profile figure.
4. **`CategoryPerformance`** — generic per-category (Jet / Turboprop / Piston / Helicopter) constants,
   used when a type has no profile and no sibling.

The problem this leaves: a type with **no profile and no sibling** falls all the way to the generic
category default. The **Cirrus SF50 Vision Jet** is the canonical example — with no profile it climbed
at the generic jet default of **250 KIAS** instead of its real ~170 KIAS.

## The override layer

`AircraftProfileOverrides.json` (`src/Yaat.Sim/Data/`) is a committed, hand-curated layer of
**partial, authoritative** corrections that sit on top of everything above.

- **Partial** — every field is optional. Specify only what you want to correct; everything else is
  left to the layers above (or, for a no-profile type, to a category baseline). A `null`/absent field
  is *not* an explicit `0`.
- **Authoritative** — a field you set wins over the Eurocontrol/ACD rescaling. This is essential:
  the SF50's real 170 kt climb would otherwise be capped to ~122 kt (ACD Vref 87 × the jet climb-speed
  multiplier). `OverrideAwareProfileCorrectionAdapter` returns overridden fields verbatim and only
  delegates the rest to the Eurocontrol adapter.

At startup `AircraftProfileDatabase.Initialize(baseProfiles, overrides)` merges each override onto a
base profile and stores the effective result, so `Get(type)` and all of `AircraftPerformance` work
unchanged (one exception: a takeoff-only entry, below). The base it merges onto is:

- the type's **own profile** if it has one, else
- its **sibling's** profile (stamped with this type code), else
- a **category baseline** synthesized by `CategoryPerformance.BaselineProfile(cat)` — sane
  category-typical values for every field, so an override on a no-profile type (SF50) still produces
  a complete profile.

Only types that appear in the override file are affected; every other type behaves exactly as before.

**Takeoff-only entries.** An entry on a type with no profile and no sibling that sets nothing but `groundAccelRate` and/or `rotateSpeed` (plus `vmo`/`mmo`/`note`; the A388) is not merged: merging would fabricate a category-baseline profile for it and `Get(type)` would stop being null. `AircraftProfileDatabase.IsTakeoffOnly` picks these out and `Initialize` keeps them in a separate table, read through `AircraftProfileDatabase.TakeoffOverride(type)` (exact type, no sibling fallback). `AircraftPerformance.GroundAccelRate` and `RotationSpeed` resolve profile, then this table, then `CategoryPerformance`.

**Init order matters.** `AircraftProfileDatabase.Initialize` must run *after* `AircraftSiblingMap.Initialize` and
`AircraftCategorization.Initialize` — sibling resolution and the no-profile category-baseline merge both depend on them.
`VnasDataService.InitializeAircraftProfiles` and `TestVnasData.EnsureInitialized` both init siblings/categorization before
profiles for this reason; a caller that initializes `AircraftProfileDatabase` standalone gets silent sibling/category fallback
misses instead of a clear error.

## Submitting a correction

1. Find the ICAO type designator (e.g. `SF50`, `C172`, `B738`).
2. Add or edit an entry in `src/Yaat.Sim/Data/AircraftProfileOverrides.json`:

   ```jsonc
   {
     "typeCode": "SF50",
     "note": "Cirrus Vision Jet — climbs ~170 KIAS, not the 250 generic-jet default. Source: ...",
     "climbSpeedInitial": 170,
     "climbRateInitial": 1500,
     "ceiling": 31000
   }
   ```

   - `typeCode` is required; `note` documents the correction and its source.
   - Speeds are **KIAS**, except a value `< 1.0` is treated as a **Mach** number (high-altitude
     climb/descent), matching `AircraftProfiles.json`.
   - `cruiseSpeed` is **TAS in knots** measured at `cruiseAltitude` (ft MSL).
   - Climb/descent are altitude-banded: `climbSpeedInitial` (below ~10k), `climbSpeedFl150`,
     `climbSpeedFl240`, `climbSpeedFinal`; rates mirror this. `0` in a banded field means "can't reach
     that altitude".
   - Don't override what the pipeline already gets right. Approach speed usually comes correctly from
     the FAA ACD Vref — only override `finalApproachSpeed` if the ACD value is wrong or missing. A `finalApproachSpeed` override also moves the type's final-approach and RFAS speeds, and its minimum speed (`MinOperatingIasKts`).
3. Run the validation + behavior tests:

   ```bash
   pwsh tools/gate.ps1 -Log .tmp/test.log -TimeoutSeconds 30 -Slot heavy -- dotnet test tests/Yaat.Sim.Tests/Yaat.Sim.Tests.csproj -- --filter-method "*AircraftProfileOverrideTests*"
   ```

   `OverridesJson_LoadsAndIsSane` guards every entry (type resolvable, values in plausible ranges).
4. Aviation-validate your numbers (the `aviation-sim-expert` agent, or POH/AFM data). Performance
   numbers should be realistic for the type, not guessed.

### Fields

All fields are nullable. The full set mirrors `AircraftProfile`:

`isProp`, `isHelo`, `isHeavy`, `isSpeedLimitWaived`, `airborneAccelRate`, `airborneDecelRate`, `groundAccelRate`, `takeoffDistance`, `rotateSpeed`.

Two more fields are not profile fields: `vmo` (KCAS) and `mmo` (Mach) give the type's maximum operating speeds ([Speed limits](#speed-limits-vmo-and-mmo)). `ApplyTo` ignores them.

One field corrects the FAA aircraft characteristics record instead of the profile: `mainGearWidthFt` replaces the record's main-gear width (BT36's 12.8 ft is the BE36's 9.6). `AircraftProfileDatabase.Initialize` hands the overrides to `FaaAircraftDatabase.ApplyOverrides`, which keeps the corrections and applies them again on every `FaaAircraftDatabase.Initialize`, so either load order keeps them. An override with a blank type, a width of zero or less, or a type with no FAA record of its own is logged and not applied. `ApplyTo` ignores the field, and an override that sets nothing else adds no profile entry (the type keeps its sibling fallback).

The climb and cruise fields are `climbSpeedInitial`, `climbSpeedFl150`, `climbSpeedFl240`, `climbSpeedFinal`, `climbRateInitial`, `climbRateFl150`, `climbRateFl240`, `climbRateFinal`, `cruiseSpeed`, `cruiseAltitude`, `ceiling`.

The descent, landing and remaining fields are `descentSpeedInitial`, `descentSpeedFl100`, `initialApproachSpeed`, `descentRateInitial`, `descentRateFl100`, `descentRateApproach`, `finalApproachSpeed`, `landingSpeed`, `landingDistance`, `patternSpeed`, `holdingSpeed`, `length`, `standardTurnRateOverride`.

`groundAccelRate` is also optional in the *bulk* profile: BADA has no such field, so the category value applies unless a type was hand-checked — only F15/F16/F18/F22 and P3 carry one, and the A388 has one through a takeoff-only override entry (with its `rotateSpeed`). Note the spool ramp's idle rate and spool time are per *category* (`GroundRollProfile.For`), so a per-type steady rate alone cannot express a brakes-held static takeoff; F15, F16, F18 and F22 therefore also carry `staticRunUpSeconds` (hold on the centreline at 0 kt before brake release), `staticReleaseAccelRate` (kt/s at release, replacing the category idle rate) and `staticSpoolSeconds` (release rate → steady rate), read by `GroundRollProfile.For` and `GroundRollProfile.StaticRunUpSeconds`. A type with `staticRunUpSeconds` is never eligible for a rolling takeoff. The figures are judgement values; F18H and F18S fall back to airliner siblings and carry none.

**Descent-ladder orientation.** In these Eurocontrol-derived profiles `descentRateInitial` is the *initial descent from
cruise* — the cruise-end rate (a gentle pushover, ~800 fpm for a B738) — exactly as `descentSpeedInitial` is a Mach number,
whereas `climbRateInitial` is ground level. `AircraftPerformance.DescentRate` interpolates `descentRateApproach` at 0 ft →
`descentRateFl100` at 10,000 ft → `descentRateInitial` at `ceiling`. Anchoring "Initial" at 0 ft (a copy of the climb
ladder) inverts both tails of every jet baseline.

## Climb rate to the ceiling

`AircraftPerformance.ClimbRate` interpolates the corrected `climbRateInitial` at 0 ft, `climbRateFl150` at FL150 and `climbRateFl240` at FL240 for most types; a zero upper band means "can't reach that altitude", so the last non-zero band holds and a type with `climbRateFinal` 0 used to keep that last rate up to the ceiling and stop nowhere.

A type whose profile has `climbRateFinal` 0 (the pistons, the turboprops and the H60) is a *decaying* type (`AircraftPerformance.DecaysToCeiling`; `DecayingCeilingFt` is its service ceiling, null for any other type). Its rate falls linearly from the corrected initial rate at 0 ft, through each of the FL150 and FL240 bands that is set and below the ceiling, to a floor rate at the ceiling, and is 0 above it. The floor is 100 fpm for a piston and a helicopter and `max(300, half the last band's rate)` for the Turboprop category. Jets and any type whose `climbRateFinal` is not 0 keep the plain interpolation.

The aircraft does not fly the floor rate through its ceiling: a climb goal above it is clamped to the ceiling, the aircraft levels there with a vertical speed of 0, and a higher clearance stays assigned. One already above its ceiling holds its altitude ([flight-physics.md](flight-physics.md), Vertical integration). A phase's commanded rate (takeoff, go-around), the instructor's and the crossing planner's are capped for these types at `AircraftPerformance.DecayingClimbRateHeadroom` (1.15) times the rate the type makes at its present altitude, and the ODP climb predictor flies the same cap.

**Constant-CAS/constant-Mach schedule.** With no assigned speed, a profile whose `climbSpeedFinal` is a Mach number holds its `climbSpeedFl240` CAS up to the crossover and then flies that Mach (`AircraftPerformance.ClimbSpeed`), never exceeding it, even where the crossover sits below FL240. A profile whose `descentSpeedInitial` is a Mach number flies it above 10,000 ft down to the crossover, then holds its `descentSpeedFl100` CAS to 10,000 ft (`AircraftPerformance.DescentSpeed`); below 10,000 ft the descent ladder is unchanged. A profile with a CAS final or initial speed keeps the altitude interpolation.

## Speed limits (Vmo and Mmo)

`AircraftPerformance.MaxOperatingIasKts(type, altitude)` is the fastest the type may be flown: the lower of Vmo and Mmo's IAS equivalent at that altitude, or Vmo alone where the type has no Mmo (a helicopter). It is null for a type with neither figure, and then nothing is refused or capped for it. `MaxOperatingSpeedKts(type)` is Vmo alone (Vne for a helicopter), the redline (the band maximum for a banded type), not lowered by Mmo; `VmoAtKts(type, altitudeFt)` is the Vmo at an altitude, the type's band there where it has `vmoBands` (below), else the redline; `MaxOperatingMach(type)` is Mmo alone (SMAX derives the figure it holds a margin under these two, `FlightPhysics.SpeedMaxKts` and `HoldMaximumForwardSpeed`: Vmo - 10 kt, Mmo - 0.02, 0.9 × Vne for a helicopter), and `MinOperatingIasKts(type, category)` is the type's minimum speed at every altitude (a helicopter has no minimum). The speed unable and the client's speed picker judge by the same helpers: `MaxAcceptedIasKts(type, altitude, otherAltitude)` is the higher of the maximum at the two altitudes (the present one and the one the speed will be flown at), `MinAcceptedIasKts(type, maxAccepted)` is the minimum, 0 for a helicopter or a type whose minimum sits above that maximum, and `IsMachFlyableAt(type, mach, altitude)` is true when the Mach's IAS there lies between them. It resolves as the FAA approach speed (ACD) when the record has one, else a `finalApproachSpeed` override, else for a fixed-wing type the profile's landing speed (Eurocontrol APD Vat, the same figure `ApproachSpeed` returns), else for a helicopter or ground vehicle the profile's final approach speed divided by 1.2 (`ProfileFinalApproachSpeedHighFactor`, since the raw Eurocontrol figure sits about 20% above Vref), else the category default.

`MinimumDepartureSpeedKts(type, category)` is the V2+10 departure floor an obstacle departure's speed limit is judged against: the lower of the initial climb speed and Vref + 15 (not `MinimumSafeSpeedKts`).

The physics cap and the unable refusal both read these ([flight-physics.md](flight-physics.md), COMMANDS.md).

Vmo and Mmo come from two sources, an override figure first:

1. **An override entry's `vmo` (KCAS) and `mmo`** in `AircraftProfileOverrides.json`, from the type certificate data sheet (TCDS) or OpenAP. Where there is no primary source (a TCDS that defers to the flight manual or gives the limit only as a chart, a military type with no public TCDS) the best secondary source stands (a crew limitations card, an operating manual, a manufacturer specification table), and the entry's `note` names it and marks the figure "Secondary"; a type with no sourced figure flies its class's. A banded type's profile speeds are set under SMAX (Vmo - 10 kt) in the same entry, as the F50's climb, descent, approach and holding speeds are. They are per exact type with no sibling fallback, and an entry carrying only `vmo`/`mmo` creates or alters no profile, and nor does a takeoff-only entry on a type with no profile and no sibling. Where the TCDS gives Vmo or Mmo in altitude bands, the entry's scalar `vmo` is the band maximum (the redline) and its `vmoBands` list carries the bands. A helicopter's `vmo` is its own Vne, so it flies that figure rather than the DUMH class's 150 kt.
   A piston airplane has no Vmo, so its `vmo` is its Vno (maximum structural cruising speed, the top of the green arc), never Vne. Any profile speed the speed-envelope floor reads (climb, cruise, `descentSpeedFl100`, `descentSpeedInitial` at the ceiling) is set at or under the limit less SMAX's margin in the same entry, so the floor never raises the sourced figure; a type that borrows a sibling's profile gets those fields in its own entry.
   `vmoBands` is a list of `{ "altitudeFt": n, "kias": n }` points joined by straight lines; two points at one altitude are a step, the lower value holding at that altitude, and below the first point and above the last the end value holds. `mmo` stays one scalar. A bad list stops the load ("Aircraft profile override <TYPE>: vmoBands <problem>"). A banded type's `MaxOperatingIasKts`, unable refusal, SMAX and Mach hand-over all follow the band at the aircraft's altitude, so a `SPD` above the band there is refused.
2. **The type's speed envelope class** from `Data/AircraftSpeedEnvelopeClasses.json`, a flat `{ "A320": "J2M" }` table over the profile types (a type with no entry takes its sibling's class).

   The class figures live in `AircraftSpeedEnvelope` and are the dummy aircraft models shipped with EUROCONTROL's pybada: BZJT 292 kt / M0.755, J2M 340 / M0.82, J2H 335 / M0.82, J4H 365 / M0.92, TP2M 250 / M0.55, GA 126 kt and no Mmo (a piston has no Mach limit), DUMH (helicopters) 150 kt and no Mmo. A class code that names no class fails the load.

Either figure is then raised to the highest IAS and Mach the type's own profile schedule flies (`ProfileScheduleFloor`), sampled every 100 ft from the ground to the ceiling and at the schedule's band altitudes (10,000 ft, FL150, FL240, cruise altitude, ceiling), so the limit never falls below a speed the profile itself uses. A banded type's Vmo is not raised this way (its profile is held under the bands instead); its Mmo still is. A Mach-final or Mach-initial profile's schedule never exceeds its own Mach (see above), so the floor raises a class Mmo only to a Mach the profile really flies. The result is cached per type and cleared whenever the profiles, the envelope classes, the categorization or the correction adapter is replaced.

## File map

| File | Role |
|------|------|
| `Data/AircraftProfiles.json` | BADA-derived base profiles (bulk), in ATCTrainer's per-type format: altitude-banded climb/descent, Mach speeds. |
| `Data/AircraftSpeedEnvelopeClasses.json` | Flat type → speed envelope class code table over the profile types (Vmo/Mmo source); the codes are those of `AircraftSpeedEnvelope`. |
| `AircraftSpeedEnvelope.cs` | The Vmo/Mmo class figures per category class (pybada dummy OPF figures) and `ClassFor`, the per-type class lookup (own entry, else sibling's). |
| `Data/AircraftProfileSiblings.json` | Type → nearest-sibling fallback map. |
| `Data/AircraftProfileOverrides.json` | **Authoritative partial corrections (edit this to fix a type)**: the contributor corrections layer of per-type field fixes and optional vmo/mmo figures. |
| `Data/AircraftProfileOverride.cs` | Nullable partial-override DTO + `ApplyTo` partial-merge. |
| `Data/AircraftProfileDatabase.cs` | Static lookup that loads/merges profiles + overrides: `Initialize(base, overrides)`, `Get` → the merged `AircraftProfile?`, `IsOverridden`; `TakeoffOverride(type)` → the takeoff-only table's ground acceleration and rotation speed for a type with no profile and no sibling (`IsTakeoffOnly` decides which entries go there). |
| `Data/EurocontrolProfileCorrectionAdapter.cs` | Runtime ACD-anchored correction of six profile fields (BADA speeds run high). |
| `Data/OverrideAwareProfileCorrectionAdapter.cs` | Wraps the above; overridden fields bypass it (overrides win). |
| `AircraftCategory.cs` | The category enum + `AircraftCategorization` (static `Init` from `AircraftSpecs.json`); `CategoryPerformance` fallback constants (taxi, pattern geometry, flare, etc.) + `BaselineProfile(cat)`; `CornerSpeedForAngle`, the piecewise taxi speed curve (0-30° max, 30-90° corner, 90-150° tight corner). |
| `AircraftPerformance.cs` | The unified lookup used by the simulation: profile-first with category fallback (`GroundAccelRate` and `RotationSpeed` try the takeoff-only table between the two). Altitude-banded climb/descent rates, Mach-aware speeds, 91.117 waiver support; `MaxOperatingIasKts` / `MaxOperatingSpeedKts` / `MaxOperatingMach` / `MinOperatingIasKts` (Vmo/Mmo raised to the profile schedule; the minimum is the FAA approach speed, else a `finalApproachSpeed` override, else a fixed-wing type's profile landing speed, else a helicopter's or vehicle's profile FAS / 1.2). |
| `Data/AircraftProfile.cs` | Per-type performance profile record (from AircraftProfiles.json). GroundAccelRate is nullable — the bulk BADA-derived data has no such field, so it's set for only a handful of hand-checked types (fighters, P3); null falls back to the category rate (AircraftPerformance.GroundAccelRate) |
| `Data/Faa/FaaAircraftRecord.cs` | Full FAA ACD row: wingspan, length, tail height, gear geometry, MTOW, classifications |
| `Data/Faa/LahsoGroupMinima.cs` | JO 7110.118C Table 1 LAHSO group distance minima by field elevation band; Judge(type, available landing distance, elevation) → LahsoEligibility (declines a helicopter, a type not in the ACD, no group, or over 8,000 ft) |
| `Data/Faa/FaaAircraftDatabase.cs` | Static lookup: Get(aircraftType) → FaaAircraftRecord?; used for physical dimensions; ApplyOverrides(overrides) applies the `mainGearWidthFt` row corrections from AircraftProfileOverrides.json |
| `Data/Faa/AircraftLength.cs` | ResolveFt(type): the one aircraft-length resolver — FAA length, else CwtFallbackLengthFt (the CWT-bucket table) for types the database lacks |
| `Data/Faa/FaaAircraftDataService.cs` | Downloads FAA ACD xlsx, parses all columns, caches per AIRAC cycle |
