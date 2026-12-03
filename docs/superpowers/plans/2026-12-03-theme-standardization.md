# Theme Standardization Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A live-switchable Dark / Light / Match Windows theme for YAAT's application chrome, a restyled aircraft
context menu on one type ramp driven by the Interface font size, and a tidied bottom area, with the radar scope,
ground view and map-like canvases pinned to a single dark theme.

**Architecture:** One palette of semantic brush keys lives in `ResourceDictionary.ThemeDictionaries` (Dark/Light) in
`Yaat.Client.Strips` so every client project and both web hosts can include it. The app sets
`Application.RequestedThemeVariant` from a new preference. Code-built controls bind brushes and font sizes through
dynamic resources (a small `ThemeBind` helper plus style classes), never cached brushes or literal sizes. Single-theme
surfaces pin `RequestedThemeVariant=Dark` on their root; the aircraft menu re-pins itself to the app's variant so it
escapes the scope's pin.

**Tech Stack:** .NET 10, Avalonia 11 (FluentTheme, Compact), CommunityToolkit.Mvvm, xUnit v3 on Microsoft.Testing
Platform, Avalonia.Headless.XUnit for UI tests.

**Spec:** `docs/superpowers/specs/2026-12-03-theme-standardization-design.md` (read it before starting any task).

## Global Constraints

- Theme options: Dark / Light / Match Windows; default **Dark**; applies live, no restart.
- Palette (dark / light): window `#1C1D20`/`#F4F5F7`, surface `#252629`/`#FFFFFF`, raised (menu header) `#2D2F33`/`#F4F5F7`, border `#3A3C41`/`#D9DBDF`, divider `#34363B`/`#E6E8EB`, text `#ECEDEF`/`#1B1C1E`, subtle text `#9DA3AD`/`#626770`, accent (section titles, links) `#8EB8FF`/`#1D5FD1`, hover `#2F4A6E`/`#DCE8FB`. Tune only for contrast.
- Menu type ramp from `InterfaceFontSize` (clamped 8–24): body = size; section title, command code, detail line = size − 1; header title = size + 2; nothing below 8. Rows 26 px at size 12, scaled with the font. 12 px horizontal item padding.
- Single-theme, untouched: radar scope drawing and toolbars (`Views/Scope/**` rendering), radar field menus (`FieldMenus/Crc/*`, `ScopeFieldMenus`, `ViewSettingsMenu`, `RundownEntryMenu`, `RightClickPicker`, EuroScope flyouts), ground view drawing (`Views/Ground/**`), map-like canvases (`Views/Authoring/*Canvas*`, `Views/Map`), strip paper palette, vTDLS content palette.
- The aircraft menu's contents and order do not change; only the two new titles ("Quick commands", "Commands") are added. No item is renamed.
- Web hosts (`tools/Yaat.VStrips.Web` Dark, `tools/Yaat.VTdls.Web` where the vTDLS toggle drives the web app theme) keep their behaviour exactly.
- Project-reference direction `Yaat.Client` → `Client.Core` → `Client.Tdls` → `Client.Strips` → `Sim`; nothing depends upward.
- Build gates: `TreatWarningsAsErrors`; before each commit run `dotnet format style --severity info` (twice), `dotnet format analyzers`, `dotnet csharpier format .`, `dotnet build yaat.slnx`. Never bare `dotnet format`. No newlines inside text strings (`.claude/rules/client-ui.md`).
- UI tests create `UserPreferences` in the test body (per-test preferences file); see `tests/CLAUDE.md`.
- Commit messages: type prefix (`feat:`, `fix:`, `test:`, `docs:`, `ref:`), imperative, ≤ 72-char subject, ending with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.

## Review Focus

1. **Switching theme while a context menu, flyout or pop-out window is open.** Open surfaces must recolor or close cleanly, never keep a mixed palette. Test in Task 3 (open window recolors) and Task 6 (open menu recolors).
2. **A radar or ground menu opened while the app is Light.** It must stay dark. Test in Task 4.
3. **The aircraft menu opened from the scope while the app is Light.** It must be light even though the scope is pinned dark. Test in Task 6.
4. **A user with customized terminal colors switching to Light.** Their colors are kept and the rest swap to light defaults. Test in Task 9.
5. **Interface font size at the extremes (8 and 24).** The menu ramp floors at 8, and header/section/body stay ordered. Test in Task 7.

---

### Task 1: Theme preference

**Files:**
- Create: `src/Yaat.Client.Core/Models/AppThemeMode.cs`
- Modify: `src/Yaat.Client.Core/Services/UserPreferences.cs` (data field next to `ShowQuickCommandIcons` ~line 3757; JSON load ~3276; getter ~968; setter ~1944)
- Modify: `src/Yaat.Client.Core/Services/UserPreferences.Bundle.cs` (key list ~line 39)
- Test: `tests/Yaat.Client.Tests/SettingsBundlePreferencesTests.cs`

**Interfaces:**
- Produces: `public enum AppThemeMode { Dark, Light, System }` (namespace `Yaat.Client.Models`); `UserPreferences.AppTheme` (`AppThemeMode`, default `Dark`); `UserPreferences.SetAppTheme(AppThemeMode mode)`; bundle key `"appTheme"` (string `"Dark"`/`"Light"`/`"System"`).

- [ ] **Step 1: Write the failing test** `AppTheme_DefaultsDark_AndRoundTripsThroughTheBundle`, modelled on `ShowQuickCommandIcons_DefaultsOn_AndRoundTripsThroughTheBundle`: asserts `new UserPreferences().AppTheme == AppThemeMode.Dark`; `"appTheme"` is in `UserPreferences.BundledPreferenceKeys`; export gives `"Dark"`; importing `{ "appTheme": "Light" }` applies `["appTheme"]`, and a fresh `UserPreferences` reads `Light`; importing `"Bogus"` is rejected and leaves the value unchanged.
- [ ] **Step 2: Run it and confirm it fails**: `dotnet test --project tests/Yaat.Client.Tests --filter-method "*AppTheme_DefaultsDark*"`. Expected: compile failure (`AppThemeMode` not defined).
- [ ] **Step 3: Implement.** Store the value as a string in `_data` (`AppTheme { get; set; } = "Dark"`), parse with `Enum.TryParse(ignoreCase: true)`, and fall back to `Dark` on an unknown value. Add the bundle key the way `showQuickCommandIcons` is wired, with string validation.
- [ ] **Step 4: Run the test and `EverySettingsSectionPreference_IsAllowlistedOrNamedExcluded`**: same command with `--filter-class "*SettingsBundlePreferencesTests*"`. Expected: PASS.
- [ ] **Step 5: Format, build, commit** `feat: add app theme preference`.

### Task 2: Palette resources and theme helpers

**Files:**
- Create: `src/Yaat.Client.Strips/Theming/ThemeKeys.cs`. Constants for every key below, plus the existing app keys moved here (`SubtleTextBrush`, `DataGridAlternateRowBrush`, `DataGridSelectedRowBrush`, `DataGridSelectedRowHoverBrush`).
- Create: `src/Yaat.Client.Strips/Theming/Palette.axaml`. A `ResourceDictionary` with `ThemeDictionaries` `Dark` and `Light`.
- Create: `src/Yaat.Client.Strips/Theming/ThemeBind.cs`
- Modify: `src/Yaat.Client/App.axaml`. Merge `avares://Yaat.Client.Strips/Theming/Palette.axaml` and remove the moved brushes from `Application.Resources`.
- Modify: `tools/Yaat.VStrips.Web/App.axaml`, `tools/Yaat.VTdls.Web/App.axaml`. Merge the same palette. VTdls.Web keeps its own `SubtleTextBrush` overrides (it defines them per variant already). Neither changes `RequestedThemeVariant`.
- Test: `tests/Yaat.Client.UI.Tests/Theming/PaletteTests.cs`

**Interfaces:**
- Produces: `ThemeKeys` string constants: `WindowBackground`, `Surface`, `SurfaceRaised`, `ConsoleBackground`, `Border`, `Divider`, `Text`, `TextSubtle` (value `"SubtleTextBrush"`, keeping the old key), `Accent`, `Hover`, `Selection`, `SelectionHover`, `AlternateRow`, `Danger`, `Warning`, `Success`, `ChipFill`, `ToggleOnFill`, `NowFill`, `NowEdge`, `Link`, `LinkHover`. Values are `"Yaat" + name + "Brush"` except the kept legacy names.
- Produces: `public static class ThemeBind { public static void Brush(AvaloniaObject target, AvaloniaProperty property, string key); public static void Double(AvaloniaObject target, AvaloniaProperty property, string key); }`. Each binds `target[property]` to `Application.Current` / the target's `GetResourceObservable(key)` so it updates live.
- Light values for keys not in Global Constraints: console `#FFFFFF`, selection `#C7DBF7`, selection hover `#B5CFF3`, alternate row `#0A000000`, danger `#C62828`, warning `#B35C00`, success `#1E7B34`, chip `#F4F5F7`, toggle-on `#DCE8FB`, now-fill `#DCE8FB`, now-edge `#1D5FD1`, link `#1D5FD1`, link hover `#174EA6`. Dark values: console `#16171A`, selection `#2D5B86`, selection hover `#356CA5`, alternate row `#1AFFFFFF`, danger `#E08A8A`, warning `#FFC062`, success `#9FE0C0`, chip `#2D2F33`, toggle-on `#24406A`, now-fill `#2F4A6E`, now-edge `#5B8DEF`, link `#60A5FA`, link hover `#93C5FD`.

- [ ] **Step 1: Write the failing tests.**
  - `EveryKey_ResolvesInBothVariants`: for each `ThemeKeys` constant (by reflection over the const fields) and each of `ThemeVariant.Dark` and `ThemeVariant.Light`, `Application.Current.TryGetResource(key, variant, out var v)` is true and `v is ISolidColorBrush`.
  - `TextOnSurface_MeetsContrast`: WCAG contrast ratio ≥ 4.5 for `Text` on `Surface`, `Text` on `SurfaceRaised`, and `TextSubtle` on `Surface` in both variants. ≥ 3.0 for `Accent` on `Surface`.
- [ ] **Step 2: Run and confirm they fail**: `dotnet test --project tests/Yaat.Client.UI.Tests --filter-class "*PaletteTests*"`. Expected: compile failure.
- [ ] **Step 3: Implement** `ThemeKeys`, `Palette.axaml` (values above and in Global Constraints) and `ThemeBind`. Merge the palette into `App.axaml` and both web `App.axaml` files.
- [ ] **Step 4: Run** `PaletteTests`, then build both web projects (`dotnet build tools/Yaat.VStrips.Web` and `dotnet build tools/Yaat.VTdls.Web`). Expected: PASS, build succeeds.
- [ ] **Step 5: Format, build, commit** `feat: add light and dark palette resources`.

### Task 3: Apply the theme in the app and Settings → Appearance

**Files:**
- Modify: `src/Yaat.Client/App.axaml` (remove the hard `RequestedThemeVariant="Dark"`; startup applies the pref)
- Modify: `src/Yaat.Client/App.axaml.cs`. Add `public static void ApplyTheme(AppThemeMode mode)` next to `ApplyInterfaceFontSize`: Dark → `ThemeVariant.Dark`, Light → `ThemeVariant.Light`, System → `ThemeVariant.Default`.
- Modify: `src/Yaat.Client/Views/MainWindow.axaml.cs`
  - Call `ApplyTheme` wherever `ApplyInterfaceFontSize` is called: startup ~line 79, `OnPreview` ~3425, `ApplyCommittedSettings` ~3445, `RestoreSettingsPreview` ~3481.
  - Add `AppThemeMode Theme` to `SettingsPreviewSnapshot`.
- Modify: `src/Yaat.Client/ViewModels/SettingsViewModel.cs`
  - Add `SelectedAppThemeIndex` (`[ObservableProperty]`, order of `AppThemeMode`) and `public static IReadOnlyList<string> AppThemeOptions { get; } = ["Dark", "Light", "Match Windows"];`.
  - Load, save, reset to defaults and raise `VisualSettingsChanged` on change, like `SelectedRendererModeIndex`.
- Modify: `src/Yaat.Client/ViewModels/SettingsViewModel.Bundle.cs` (field `"appTheme"`), `src/Yaat.Client/Views/Settings/AppearanceSection.axaml` (new first card "Theme" with a `ComboBox` bound to these), `src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs` (entry "Theme (dark / light)" in Appearance).
- Test: `tests/Yaat.Client.UI.Tests/Theming/AppThemeTests.cs`

- [ ] **Step 1: Write the failing tests.**
  - `ApplyTheme_SetsRequestedVariant`: Light → `Application.Current.RequestedThemeVariant == ThemeVariant.Light`; System → `ThemeVariant.Default`; Dark → `Dark`. Restore Dark in `finally`.
  - `OpenWindow_RecolorsOnSwitch`: show a `Window` whose `Background` is `{DynamicResource YaatWindowBackgroundBrush}`, apply Light, and assert the brush color is `#F4F5F7`. Apply Dark and assert `#1C1D20`.
  - `SettingsThemeChange_PreviewsAndReverts`: build `SettingsViewModel` on fresh preferences, set `SelectedAppThemeIndex = 1`, and assert the preview hook applied Light. Cancel/restore and assert Dark.
- [ ] **Step 2: Run and confirm they fail**: `dotnet test --project tests/Yaat.Client.UI.Tests --filter-class "*AppThemeTests*"`.
- [ ] **Step 3: Implement** as listed under Files.
- [ ] **Step 4: Run** `AppThemeTests` and `SettingsBundlePreferencesTests`. Expected: PASS.
- [ ] **Step 5: Format, build, commit** `feat: add theme setting to Appearance`.

### Task 4: Pin single-theme surfaces dark

**Files:**
- Create: `src/Yaat.Client.Strips/Theming/ThemePin.cs`: `public static class ThemePin { public static void Dark(StyledElement element); public static void FollowApp(StyledElement element); }`. `Dark` sets `ThemeVariantScope.RequestedThemeVariantProperty` to `ThemeVariant.Dark` (the trick `VTdlsView.ApplyTheme` uses). `FollowApp` sets it to `Application.Current.ActualThemeVariant` and re-applies on `Application.ActualThemeVariantChanged` while the element is attached.
- Modify: roots of the scope (`Views/Scope/ScopeHost` and `ScopeView`), ground (`Views/Ground/GroundView`), map canvases (`Views/Map/*`, `Views/Authoring/AirportEditorCanvas`, `RouteComposerCanvas`): `ThemePin.Dark(this)` in the constructor.
- Modify: each radar field menu and flyout listed in Global Constraints: call `ThemePin.Dark(menu)` where the `ContextMenu`/`MenuFlyout` presenter is created, and add the style class `radar-menu`.
- Test: `tests/Yaat.Client.UI.Tests/Theming/ThemePinTests.cs`

**Interfaces:**
- Produces: `ThemePin.Dark`, `ThemePin.FollowApp`, style class name `ThemeKeys.RadarMenuClass = "radar-menu"` (add to `ThemeKeys`).

- [ ] **Step 1: Write the failing tests** (app set to Light in each, restored in `finally`):
  - `ScopeAndGround_StayDarkInLightApp`: a constructed `ScopeView` and `GroundView` report `ActualThemeVariant == ThemeVariant.Dark`.
  - `RadarFieldMenu_StaysDarkInLightApp`: build a CRC FDB menu the way `CrcFdbMenuTests` (or the nearest existing test) does, open it on a headless window, and assert `ActualThemeVariant == Dark` and `Classes.Contains("radar-menu")`.
  - `AuthoringCanvas_StaysDark_HostWindowFollows`: the airport editor window is Light and its canvas is Dark.
- [ ] **Step 2: Run and confirm they fail**: `--filter-class "*ThemePinTests*"`.
- [ ] **Step 3: Implement** `ThemePin` and the pins.
- [ ] **Step 4: Run** `ThemePinTests` plus the existing scope/ground UI test classes (`--filter-class "*Scope*"`, `--filter-class "*Ground*"`). Expected: all PASS, no rendering change.
- [ ] **Step 5: Format, build, commit** `feat: pin radar, ground and map surfaces to dark`.

### Task 5: Global menu styles and type ramp resources

**Files:**
- Create: `src/Yaat.Client.Strips/Theming/Menus.axaml` (a `Styles` file), included from `src/Yaat.Client/App.axaml` after FluentTheme. Styles target `ContextMenu:not(.radar-menu)`, `MenuFlyoutPresenter:not(.radar-menu)` and the main menu bar's submenu popups
  (`Menu MenuItem`; check Fluent's `MenuItem` template for the popup's presenter part), and their `MenuItem`s:
  - presenter background `Surface`, border `Border`, corner radius 8, padding `0,4`;
  - `MenuItem` font size `UiFontSize`, min height `UiMenuRowHeight`, padding `12,0`;
  - hover/pointerover background `Hover` with corner radius 4 and margin `4,0`;
  - `Separator` background `Divider` with margin `0,4`.
- Same file, classes for text inside menus:
  - `.menu-section`: bold, uppercase via a converter or literal-uppercased text (implementer's choice), letter spacing 0.6, `Accent`, `UiFontSizeSmall`;
  - `.menu-header-title`: bold, `UiFontSizeMenuHeader`, `Text`;
  - `.menu-detail`: `UiFontSizeSmall`, `TextSubtle`;
  - `.menu-code`: `MonoFont`, `UiFontSizeSmall`, `TextSubtle`, right-aligned.
- Modify: `src/Yaat.Client/App.axaml.cs` `ApplyInterfaceFontSize`. Also set `UiFontSizeSmall` = max(8, size − 1) (alias of today's `UiFontSizeSubtle`; keep both keys), `UiFontSizeMenuHeader` = size + 2, and `UiMenuRowHeight` = round(26 × size / 12).
- Modify: `src/Yaat.Client/App.axaml`: initial values 11 / 14 / 26 for the new keys.
- Test: `tests/Yaat.Client.UI.Tests/Theming/MenuStyleTests.cs`

- [ ] **Step 1: Write the failing tests.**
  - `ThemedMenuItem_FollowsInterfaceFontSize`: `ApplyInterfaceFontSize(16)`; open a plain `ContextMenu` with one `MenuItem` on a headless window; assert `FontSize == 16` and `MinHeight == 35`.
  - `RadarMenu_IgnoresThemedStyle`: same with class `radar-menu`; `FontSize` is not 16 (Fluent default or `FlyoutAppearance.FontSize`).
  - `TypeRamp_AtExtremes`: at 8 the keys are body 8, small 8, header 10; at 24 they are 24, 23, 26.
- [ ] **Step 2: Run and confirm they fail**: `--filter-class "*MenuStyleTests*"`.
- [ ] **Step 3: Implement** as listed.
- [ ] **Step 4: Run** `MenuStyleTests` and `RadarFlyoutFontSizeTests`. Expected: PASS.
- [ ] **Step 5: Format, build, commit** `feat: add themed menu styles and type ramp`.

### Task 6: Aircraft menu header block, section titles and app variant

**Files:**
- Modify: `src/Yaat.Client.Core/ContextMenus/SharedMenuGroups.cs`
  - `AddHeader` (~line 251) and `AddPointHeader` (~283): replace the disabled bold `MenuItem` with a non-interactive header block. It's a `MenuItem` whose `Header` is a `StackPanel` in a `Border` of class `menu-header` (background `SurfaceRaised`, bottom border `Divider`), holding the title `TextBlock` (`menu-header-title`) and the existing state/route/hold lines as `menu-detail` `TextBlock`s.
  - Keep `IsEnabled = false` only if it does not dim the text. Otherwise use `IsHitTestVisible = false` and `Focusable = false`.
  - `SectionLabel` (~1066) uses class `menu-section`.
- Modify: `src/Yaat.Client.Core/ContextMenus/AircraftMenuBuilder.cs` `Build` (~line 45): after the header, add `SectionLabel("Quick commands")` before the quick-command strip/rows only when `AddQuickCommands` adds any, and `SectionLabel("Commands")` before Command…/Note…/All Commands/Favorites. Call `ThemePin.FollowApp(menu)` on every menu built here, the point menu included. Delayed-spawn and surface-shadow menus get no new titles.
- Modify: `src/Yaat.Client.Core/ContextMenus/MenuCommandRow.cs` and `MenuTwoLineRow.cs`: command codes use `menu-code`.
- Regenerate: `tests/Yaat.Client.UI.Tests/Goldens/menu/**` with `YAAT_MENU_GOLDEN_REGENERATE=1`, then review the diff. Only the two titles may appear; header text is unchanged.
- Test: `tests/Yaat.Client.UI.Tests/Views/AircraftMenuThemeTests.cs`

- [ ] **Step 1: Write the failing tests.**
  - `Header_IsFullContrast_NotDisabled`: build a scope menu through `MenuHostHarness`; the first item's title `TextBlock` has class `menu-header-title` and its effective `Foreground` equals the `Text` brush.
  - `Titles_MarkQuickCommandsAndCommands`: the root items contain section labels "Quick commands" and "Commands", in that order, before "All Commands".
  - `DelayedSpawnMenu_HasNoNewTitles`.
  - `ScopeMenu_FollowsLightApp`: with the app Light, the menu opened from a `ScopeView` has `ActualThemeVariant == Light`. Switching to Dark while it is open recolors it, by asserting the presenter background brush color.
- [ ] **Step 2: Run and confirm they fail**: `--filter-class "*AircraftMenuThemeTests*"`.
- [ ] **Step 3: Implement**, then fix existing tests that index root items by position (`AircraftMenuBuilderTests`, `ClientMenuHostTests`, `CanvasMenuSectionTests`). Make them find items by header text, never by shifting indexes blindly.
- [ ] **Step 4: Regenerate goldens and run** `dotnet test --project tests/Yaat.Client.UI.Tests`, the whole project. Expected: PASS, and a golden diff limited to the new titles.
- [ ] **Step 5: Format, build, commit** `feat: restyle aircraft menu header and section titles`.

### Task 7: One type ramp across the context-menu builders

**Files:**
- Modify: every `FontSize = <literal>` / `.FontSize = <literal>` in `src/Yaat.Client.Core/ContextMenus/**` (about 50 files; `AdvisoryBuilderParts.cs`, `AltitudeFlyout.cs`, `ApproachFlyout.cs`, `FlyoutPanelParts.cs` and `QuickCommandStrip.cs` are the densest).
- Mapping: 12–13 → body (`UiFontSize`); 8–11.5 → small (`UiFontSizeSmall`); 14 → header (`UiFontSizeMenuHeader`). Set through `ThemeBind.Double(x, TextBlock.FontSizeProperty, key)` or the matching class.
- Exceptions: glyph-internal sizes that scale an icon, not text (for example `AdvisoryBuilderParts.cs:108`'s 8/11 runway-label glyph and `AdvisoryBuilderView`'s `11 / UnknownScale`). Express them relative to the body size.
- Test: `tests/Yaat.Client.UI.Tests/Theming/ContextMenuSourceGuardTests.cs`

- [ ] **Step 1: Write the failing test** `ContextMenus_HaveNoLiteralFontSizes`. It reads every `.cs` under `src/Yaat.Client.Core/ContextMenus` (path from the repo root, found by walking up to `yaat.slnx`), matches `FontSize\s*=\s*[0-9]`, and asserts no matches outside an explicit allowlist naming the glyph exceptions (file + reason).
- [ ] **Step 2: Run and confirm it fails**, listing the current offenders.
- [ ] **Step 3: Replace the literals** per the mapping, file by file.
- [ ] **Step 4: Run** the guard plus the whole `Yaat.Client.UI.Tests` project. Expected: PASS. Goldens are text-only, so they are unchanged.
- [ ] **Step 5: Format, build, commit** `ref: drive context-menu text sizes from the Interface size`.

### Task 8: Theme the context-menu panels' colors

**Files:**
- Modify: `src/Yaat.Client.Core/ContextMenus/FlyoutPanelParts.cs`. Replace the `ImmutableSolidColorBrush` statics (lines ~22–51) with `ThemeBind.Brush` lookups: `SeparatorBrush`→`Divider`, `ToggleOnFill`→`ToggleOnFill`, `ChipLine`/`ToggleLine`→`Border`, `CodeBrush`/`TitleBrush`→`TextSubtle`, `ChoiceEdge`→`Accent`, `ChoiceText`→`Text`, `ToggleFill`→`ChipFill`, `RefusalBrush`→`Danger`, `KeptBrush`→`Warning`, `ReadingBrush`→`Success`, `NowFill`/`NowEdge`→same-named keys. Public members become `public static void Apply<Name>(AvaloniaObject target, AvaloniaProperty property)` helpers, or return keys. Callers change accordingly.
- Modify: every other `Color.Parse`/`new SolidColorBrush(`/hex literal in `src/Yaat.Client.Core/ContextMenus/**`, mapped to the nearest key.
- Modify: `src/Yaat.Client/Views/CommandFlyout.cs` and `NoteFlyout`, `FavoritesContextMenu`, `LiveTrafficDvrFlyout` (themed per spec): same treatment.
- Test: extend `ContextMenuSourceGuardTests` with `ContextMenus_HaveNoColorLiterals` (`#[0-9A-Fa-f]{6}`, `Color.Parse`, `Colors.` and `Brushes.` in those files; allowlist only map-semantics colors such as runway-diagram strokes, each with a reason).

- [ ] **Step 1: Write the failing guard test** and run it to see the offenders.
- [ ] **Step 2: Replace** the literals per the mapping.
- [ ] **Step 3: Run** the guard, `PaletteTests` and the whole `Yaat.Client.UI.Tests`. Expected: PASS.
- [ ] **Step 4: Visual check.** Run the client (`dotnet run --project src/Yaat.Client`, File → Connect → YAAT1, or `.\start.ps1 -Sync https://yaat1.leftos.dev`), open the aircraft menu and its Altitude/Approach/Advisory flyouts in Dark and in Light, and look for unreadable text.
- [ ] **Step 5: Format, build, commit** `feat: theme context-menu panels`.

### Task 9: Terminal follows the theme

**Files:**
- Modify: `src/Yaat.Client.Core/Models/TerminalColorScheme.cs`
  - Add `public static TerminalColorScheme LightDefault { get; }` with Command `#1B1C1E`, Response `#3A3D42`, System `#6B7078`, Say `#1E7B34`, PilotSpeech `#1E7B34`, Warning `#B35C00`, Error `#C62828`, Chat `#00838F`, Tdls `#8A6100`, Strip `#8E3B8A`.
  - Add `public TerminalColorScheme ForTheme(bool isDark)`. Dark returns `this`. Light replaces each field that equals its dark default (case-insensitive) with the light default and keeps the rest.
- Modify: `src/Yaat.Client/Views/TerminalPanelView.axaml.cs` line ~44. The colorizer reads `prefs.TerminalColors.ForTheme(isDark)`, where `isDark` comes from `ActualThemeVariant`. Re-colorize on `ActualThemeVariantChanged`.
- Modify: `src/Yaat.Client/Views/TerminalPanelView.axaml`
  - Editor `Background` → `ConsoleBackground`, `Foreground` → `Text`.
  - Filter-toggle `Foreground`s → the matching terminal kind color via a converter over the themed scheme (no fixed `White`/`Cyan`/…).
- Test: `tests/Yaat.Client.Tests/TerminalColorSchemeThemeTests.cs`

- [ ] **Step 1: Write the failing tests.**
  - `Dark_ReturnsSameScheme`.
  - `Light_SwapsUncustomizedDefaults`: `Default.ForTheme(false) == LightDefault`.
  - `Light_KeepsCustomizedColors`: `Default with { Chat = "#FF00FF" }` → `ForTheme(false).Chat == "#FF00FF"` and `.Command == "#1B1C1E"`.
  - `Light_DefaultMatching_IsCaseInsensitive`: `"#ffffff"` command → swapped.
- [ ] **Step 2: Run and confirm they fail**: `dotnet test --project tests/Yaat.Client.Tests --filter-class "*TerminalColorSchemeThemeTests*"`.
- [ ] **Step 3: Implement** the scheme methods and view wiring.
- [ ] **Step 4: Run** these tests plus `TerminalPanelFormatTests` in UI tests. Expected: PASS.
- [ ] **Step 5: Format, build, commit** `feat: switch terminal colors with the theme`.

### Task 10: Bottom-area layout

**Files:**
- Modify: `src/Yaat.Client/Views/MainWindow.axaml`
  - Status bar (~line 585): `BorderBrush` → `Divider`, `Padding="8,6"`, font sizes → `UiFontSizeSmall`.
  - Wrap the bottom stack (favorites bar, command input, status bar) so the region has 8 px outer padding.
  - Splitter `Background` (~724) → `Divider`.
- Modify: `src/Yaat.Client/Views/CommandInputView.axaml`
  - Root grid `Margin="0,8,0,8"`.
  - Popup colors (`#1E1E1E`, `#2D2D30`, `#3F3F46`, `#CCCCCC`, `#888888`, `#B0B0B0`, `#8FBF7F`, signature `#D4D4D4`/`#569CD6`/`#9CDCFE`) → `Surface`/`SurfaceRaised`/`Border`/`Text`/`TextSubtle`/`Success`/`Accent` keys.
  - Literal `FontSize`s → `UiFontSize*` keys.
- Modify: `src/Yaat.Client/Views/TerminalPanelView.axaml`
  - Wrap in a `Border` (1 px `Border`, `CornerRadius="6"`, `ClipToBounds`).
  - Header grid gets background `SurfaceRaised`, padding `8,6` and a bottom `Divider` line.
  - Filter toggles get a shared style class `terminal-chip`: corner radius 10, padding `8,2`, font `UiFontSizeSmall`, fill `ChipFill`, border `Border`, checked fill `ToggleOnFill`. Define it in the view's `UserControl.Styles`.
  - Filter box: height 22, corner radius 4.
- Test: `tests/Yaat.Client.UI.Tests/Views/BottomAreaLayoutTests.cs`

- [ ] **Step 1: Write the failing tests.**
  - `CommandRow_HasBottomGap`: in a headless `MainWindow`, the command input's bounds bottom is ≥ 8 px above the status bar's top.
  - `TerminalChips_ShareOneSize`: every filter `ToggleButton` has class `terminal-chip` and an equal `Bounds.Height`.
  - `TerminalPanel_IsFramed`: the root is a `Border` with `CornerRadius 6`.
- [ ] **Step 2: Run and confirm they fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** these tests plus `CommandInputViewTests` and `SmokeTests`. Expected: PASS.
- [ ] **Step 5: Format, build, commit** `feat: tidy terminal, command input and status bar spacing`.

### Task 11: vTDLS follows the app; vStrips chrome themed

**Files:**
- Modify: `src/Yaat.Client/ViewModels/MainViewModel.Tdls.cs`
  - Add `public void ApplyAppTheme(bool isDark)`, which sets `IsDarkMode` on every entry.
  - `OnTdlsDarkModeChanged` stops calling `_preferences.SetVTdlsDarkMode` but keeps the fan-out to other tabs.
  - New entries take the current app variant instead of `_preferences.IsVTdlsDarkMode` (line ~46 and `MainViewModel.cs` ~2023, via a `bool CurrentAppIsDark` field the view sets).
- Modify: `src/Yaat.Client/Views/MainWindow.axaml.cs`: subscribe to `Application.Current.ActualThemeVariantChanged` and call `vm.ApplyAppTheme(Application.Current.ActualThemeVariant == ThemeVariant.Dark)`; call it once at startup.
- Modify: `src/Yaat.Client.Core/Services/UserPreferences.cs` / `UserPreferences.Bundle.cs`: mark `IsVTdlsDarkMode` unused (keep the JSON field for back-compat; leave the bundle exclusion note accurate).
- Modify: `src/Yaat.Client.Strips/Views/VStrips/VStripsView.axaml`, `Views/Find/FindBarView.axaml`, `InlineTextEditPopup.axaml`: chrome colors (bay backgrounds, panel, request/print controls, find bar) → palette keys. `FlightStripControl.axaml` and every `Strip*Brush` stay as they are.
- Test: `tests/Yaat.Client.UI.Tests/Theming/TdlsAndStripsThemeTests.cs`

- [ ] **Step 1: Write the failing tests.**
  - `Tdls_FollowsAppTheme_OnSwitch`: with a `MainViewModel` holding two vTDLS entries, `ApplyAppTheme(true)` → both `IsDarkMode`; `false` → both light.
  - `Tdls_FacilityToggle_IsNotSaved`: flipping one entry's `IsDarkMode` fans out, but a fresh `UserPreferences` still reads the old `IsVTdlsDarkMode`.
  - `Tdls_NewEntry_TakesAppTheme`.
  - `Strips_PaperUnchanged_ChromeFollows`: with the app Light, a `VStripsView` panel background resolves to the light `Surface`, and a strip cell still uses `StripCellBrush #EEEBE0`.
- [ ] **Step 2: Run and confirm they fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** these tests and the existing vTDLS/vStrips UI tests (`--filter-class "*Tdls*"`, `--filter-class "*Strip*"`). Then build both web projects. Expected: PASS.
- [ ] **Step 5: Format, build, commit** `feat: drive vTDLS and vStrips chrome from the app theme`.

### Task 12: Sweep windows and dialogs onto the palette

**Files:**
- Modify: every `.axaml` and code-behind under `src/Yaat.Client/Views/**` outside the single-theme set (`Views/Scope/**`, `Views/Ground/**`, `Views/Map/**`, `Views/Authoring/*Canvas*`, `*Renderer*.cs`) that has hex literals or named colors (`LightGray`, `White`, …) as `Foreground`/`Background`/`BorderBrush`/`Fill`/`Stroke`. Map each to the nearest palette key. Semantic status colors (error red, warning amber, success green) map to `Danger`/`Warning`/`Success`.
- `.section-link` style in `App.axaml` → `Link`/`LinkHover`.
- Literal `FontSize="10|11"` on subtle captions → `UiFontSizeSmall`. `FontSize="13|14"` on card titles → `UiFontSizeHeader`.
- Test: `tests/Yaat.Client.UI.Tests/Theming/WindowSourceGuardTests.cs`

- [ ] **Step 1: Write the failing guard test** `ThemedViews_HaveNoColorLiterals`. It scans the themed `.axaml` set for `="#[0-9A-Fa-f]{6,8}"` and for named colors in brush properties. An explicit allowlist (file, line text, reason) covers colors that are data, not chrome (for example a color-picker swatch default). Run it to list offenders (about 60 files).
- [ ] **Step 2: Convert** the files in batches by folder: `Settings/`, `MainWindow` and docked views, dialogs, `Authoring/` windows (not canvases), the rest. Run the guard after each batch.
- [ ] **Step 3: Run** the guard and the whole `Yaat.Client.UI.Tests` and `Yaat.Client.UI.Render.Tests` suites. Expected: PASS. If a render golden shifts because of a palette change, review the image and re-baseline only chrome-only diffs.
- [ ] **Step 4: Visual check** in both themes: Settings (every section), session setup, scenario browser/editor, airport editor window, rundowns, METAR, controllers, about/update dialogs. Nothing should be unreadable.
- [ ] **Step 5: Format, build, commit** `feat: move application windows onto the theme palette`. Split into one commit per batch if the diff is large.

### Task 13: Docs, changelog and final gate

**Files:**
- Modify: `docs/client-context-menus.md` (header block, section titles, type ramp, theming rules, radar-menu opt-out), `docs/client-settings-and-menus.md` (Theme setting), the owning `## File map`s and `docs/architecture.md` Task Index entry "Theme / palette" pointing at `src/Yaat.Client.Strips/Theming/`.
- Modify: `USER_GUIDE.md` (Appearance → Theme; terminal colors in Light; the vTDLS Facility Menu toggle is now temporary).
- Modify: `CHANGELOG.md` (Unreleased: theme setting, menu restyle, bottom-area spacing, vTDLS follows theme).
- Note in the PR/commit body: `USER_GUIDE.md` screenshots are stale for the menu and Appearance page and can't be regenerated here (GuideCapture is in the private yaat-server).

- [ ] **Step 1: Update the docs.** Run the `architecture-updater` agent to confirm the File maps cover the new files.
- [ ] **Step 2: Full gate.**
  - `dotnet csharpier check .`
  - `dotnet format style yaat.slnx --verify-no-changes --severity info`
  - `dotnet format analyzers yaat.slnx --verify-no-changes --severity warn --no-restore`
  - `dotnet build yaat.slnx`
  - `dotnet test --project tests/Yaat.Client.Tests`
  - `dotnet test --project tests/Yaat.Client.UI.Tests`
  - `dotnet test --project tests/Yaat.Client.UI.Render.Tests`
  - Expected: all clean and passing.
- [ ] **Step 3: Commit** `docs: document theme setting and menu styling`, then push to `origin theme-standardization`.
