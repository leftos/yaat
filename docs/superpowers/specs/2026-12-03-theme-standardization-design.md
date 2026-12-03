# Theme standardization: light/dark mode and context-menu cleanup

Date: 2026-12-03 · Branch: `theme-standardization` (fork `braukStauter/yaat`) · Status: draft for approval

## Intent

The aircraft right-click menu is hard to read: font sizes vary from 8 to 14 across about 50 builder files, section
structure is not visible, and the header (callsign) is drawn as a disabled item, so it renders greyed out. The owner
wants a production-quality, consistent look, with the menu as the main focus, sized from the existing Interface font
size in Settings → Appearance. Alongside it: a real light/dark mode for the application's windows and menus, chosen in
Appearance, and tidier spacing around the bottom of the main window (terminal, command input, status bar).

Success: every window, dialog and the aircraft menu look deliberate and consistent in both modes. Switching modes is
instant and nothing is left unreadable. The menu reads as clear sections at one size that follows the Interface
setting.

## Goals

1. **New Appearance setting: Theme** (Dark / Light / Match Windows). Default Dark, so existing users see no change.
   It applies live (no restart).
2. **Shared, named colors** with a Light and a Dark value for each, defined once (`App.axaml` theme dictionaries or a
   dedicated resource file it includes). Every application window, dialog, flyout and settings page uses them instead
   of hex literals. Full coverage, not a partial pass (owner's choice, "approach B / everything").
3. **Aircraft context menu restyle** (`src/Yaat.Client.Core/ContextMenus/**`, the menu built by
   `AircraftMenuBuilder`, which opens from the scope, the ground view and the aircraft list), matching the approved
   mockup "A":
   - **Header block:** shaded panel at the top. Callsign · type bold at Interface size +2, full-contrast (not a
     disabled item). State, route and hold lines underneath at −1 in the subtle text color.
   - **Section titles:** bold, uppercase, letter-spaced, accent color, at Interface size −1. Mapping onto the real
     menu (`AircraftMenuBuilder.Build`):
     - The existing `SectionLabel` rows ("For {callsign}", and the category labels in the text quick-command rows and
       inside All Commands) take the section-title style. No new rows are added for them.
     - A new "Quick commands" title goes above the icon strip or text rows, only when there are any.
     - A new "Commands" title goes above Command… / Note… / All Commands / Favorites.
     - The foot (Delete, Assume selected, RPO items) stays after its separator with no title.
     - The delayed-spawn, surface-shadow and point menus get the header block and the existing labels' new style,
       with no added titles.
     - Item names are unchanged ("All Commands" keeps its name). The mockup's "Aircraft" group was illustrative and is
       not added.
   - **Items:** Interface size, uniform 26 px rows (at size 12, scaling with the font), 12 px horizontal padding,
     rounded hover highlight. Command codes are right-aligned in the mono font at −1 in the subtle color, and submenu
     chevrons are right-aligned.
   - **One type ramp only.** Every hardcoded `FontSize` in the menu builders and their flyouts/panels maps to one of
     a few named sizes (body, small, title, header) derived from `InterfaceFontSize`. No literal sizes remain.
   - **Both quick-command modes are restyled:** the icon strip, and the text rows grouped by category. The existing
     setting Settings → Quick Commands → "Show quick command icons" (default on) stays as it is, where it is.
4. **Bottom of the main window** (`MainWindow.axaml` status bar, `CommandInputView.axaml`,
   `TerminalPanelView.axaml`):
   - 8 px padding around the whole region. The command row no longer runs edge to edge and gets a gap before the
     status bar.
   - The terminal is framed as one panel (1 px border, rounded corners, header strip with its own background).
   - The filter toggles (CMD, RSP, SYS, …) become one consistent pill size, readable at Interface size −1. The filter
     box gets a proper input look.
   - The status bar gets vertical padding (about 6 px) and themed separator and text colors.
5. **Terminal follows the theme.** The output background and default text switch with the app. Each message kind
   (`TerminalColorScheme`: Command, Response, System, Say, PilotSpeech, Warning, Error, Chat, Tdls, Strip) gets a
   light-mode default chosen for contrast on a light background. A color the user has customized in Terminal settings
   is kept as set, in both modes ("unless specified in the settings").
6. **vTDLS follows the app theme.** Its existing Light/Dark variant (`VTdlsView.ApplyTheme`, pref `IsVTdlsDarkMode`)
   is driven by the app theme. The Facility Menu "Dark Mode" toggle stays as a temporary override: it is not saved,
   and it resets to the app theme on launch and whenever the app theme changes. `IsVTdlsDarkMode` is retired from the
   desktop app (still read by nothing; kept in the JSON for back-compat, or removed with its bundle key, builder's
   choice). Its hardcoded palette is not otherwise changed. **Pending owner confirmation:** today vTDLS defaults to
   Light inside the Dark app, so following the app flips existing users' vTDLS to dark on update. Planned as
   "accept the flip" unless the owner picks "keep each user's vTDLS choice until they first change the app theme".
7. **vStrips follows the app theme for its chrome only:** bays, rack background, request/print controls and the find
   bar switch. The strips themselves (cream paper palette `Strip*Brush`) keep their look in both modes.

## What follows the theme and what doesn't

| Follows the theme | Single theme, untouched |
|---|---|
| All windows, dialogs, settings pages, tab chrome, the main menu bar | Radar scope rendering, DCB/toolbars (`Views/Scope/**` drawing) |
| Aircraft context menu (`Client.Core/ContextMenus/**`) and its flyouts/panels | Radar field menus: `CrcFdbMenu` and the other `FieldMenus/Crc/*`, `ScopeFieldMenus`, `ViewSettingsMenu`, `RundownEntryMenu`, `RightClickPicker`, EuroScope tag flyouts |
| `CommandFlyout`, `NoteFlyout`, `FavoritesContextMenu`, `LiveTrafficDvrFlyout`, data-grid and terminal menus | Ground view rendering (`Views/Ground/**` drawing) |
| Terminal, command input, status bar, timeline chrome (`TimelineMarkerCanvas` markers adapt) | Map-like canvases: airport editor and route composer canvases (`Views/Authoring/*Canvas*`), `Views/Map` |
| vStrips chrome; vTDLS (its own Light/Dark variant) | Strip paper palette; vTDLS content palette beyond its existing variant |

The windows that host the map-like canvases (the airport editor and the route composer's panels, toolbars and
lists) follow the theme; only the canvas drawing stays single-theme.

## Non-goals

- Everything in the right-hand column above: single theme, hardcoded colors untouched, look unchanged in both modes.
  The EuroScope flyouts keep their own "Radar Tag Flyouts" font size.
- No change to what the aircraft menu contains or to its order; this is presentation only.
- No restyle of strip paper, TDLS content palette or scope rendering.
- No new font-size settings beyond reusing `InterfaceFontSize`.

## Anti-goals (a failure even if it "works")

- Any text that becomes unreadable (low contrast) in either mode, anywhere in the application windows.
- Light mode leaking into the scope or ground view (for example, menus opened from the scope rendering their radar
  colors on a light background). The aircraft menu is application chrome and does follow the theme. The radar's own
  field menus do not.
- Dark ceasing to be the default. Dark mode *does* change look on purpose: the owner chose to move every window to
  the refined palette (below), not to preserve today's assorted greys.
- Breaking the web front-ends (`tools/Yaat.VStrips.Web`, `tools/Yaat.VTdls.Web`), which share Strips/Tdls code.
  Today `Yaat.VStrips.Web` runs Dark, and in `Yaat.VTdls.Web` the vTDLS toggle sets the whole web app's theme
  (`MainView.axaml.cs`). Both keep that behaviour exactly. The shared Strips/Tdls views take their theme from the host
  (resource keys and `ThemeVariant`) and never drive the desktop app's theme. Any new chrome keys the shared views use
  must also be defined in each web host's `App.axaml`.

## Constraints

- Avalonia 11 + FluentTheme (Compact density). Use `ThemeVariant` and `ResourceDictionary.ThemeDictionaries` with
  `DynamicResource` so a switch updates open windows live. Code-built controls (the menus) must resolve brushes
  through the resource system (for example `this[!Property] = this.GetResourceObservable(key).ToBinding()`, or style
  classes), not cache `ImmutableSolidColorBrush` statics.
- Project-reference direction (`Yaat.Client` → `Client.Core` → `Client.Tdls` → `Client.Strips` → `Sim`): theme keys
  used by Core/Strips/Tdls must be resolvable from those projects (string keys or a small shared constants class in
  the lowest project that needs them). Nothing may depend upward.
- Repo build gates: `TreatWarningsAsErrors`, `.editorconfig` style, CSharpier (`.axaml` too), `dotnet format`
  checks as in `CONTRIBUTING.md`. `.claude/rules/client-ui.md`: no newlines inside text strings.
- Preferences: a new field must be wired like its neighbours (`UserPreferences` data/getter/setter and JSON
  load/default, `UserPreferences.Bundle` export key, `SettingsViewModel` load/save/reset/bundle,
  `SettingsSearchCatalog` entry).
- Docs: `docs/client-context-menus.md`, `docs/client-settings-and-menus.md` and the owning File maps updated per
  `CLAUDE.md`. `USER_GUIDE.md` and `CHANGELOG.md` updated for user-facing changes.
- `yaat-server` is private and unavailable here, so GuideCapture screenshots cannot be regenerated. Note any guide
  images that go stale rather than hand-editing them.
- No aviation behaviour changes, so no `aviation-sim-expert` review is owed.

## Approaches considered

- **A. Shared named colors with Light/Dark values, switched live (chosen).** One set of semantic keys (surfaces, text,
  subtle text, borders, accent, hover/selection, menu header/section, terminal background) in theme dictionaries.
  Everything binds dynamically, so the switch is instant. The most up-front work, and the standard Avalonia pattern.
- **B. Same color sets, applied on restart.** Simpler for code-built menus (they could read colors once), but
  switching is clunky. Rejected by the owner.
- Swapping whole hand-written style files per theme was dropped. FluentTheme's `ThemeVariant` already does this, and
  duplicating control styles would drift.

Coverage: the owner chose "everything at once" (all windows and dialogs), not a menus-first partial pass.

## Decided with the owner

- Approach A, full coverage. Menu style "A" from the mockup (accent uppercase section titles, shaded header).
- Palette: move every window to the refined mockup palette in both modes; Dark's look changes on purpose. No
  near-duplicate keys kept to preserve today's greys.
- Theme options and default: Dark / Light / Match Windows, default Dark (proposed by Claude, not objected to).
- Radar and ground view: one theme only. vStrips and vTDLS switch with the app, keeping their hardcoded content
  colors.
- Terminal switches with the theme unless the user customized a color in settings.
- The quick-command icon/text toggle stays (icons by default).

## Calls made by Claude (open to correction)

- Menu type ramp: body = Interface size; section title and command code = −1; header title = +2; detail lines = −1.
  Sizes never go below 8.
- vTDLS Facility Menu toggle kept as a temporary override, not saved, reset on launch and on app-theme change.
- Menu style scope: the base menu look (themed colors, Interface-sized text, 26 px rows, rounded hover) is a global
  `ContextMenu`/`MenuItem`/`MenuFlyout` style for every menu that follows the theme, so the app's menus match. The
  header block and the section titles exist only where the aircraft menu builds them. The radar field menus in the
  right-hand column keep their own styling, scoped so the global style cannot reach them.
- The follows/untouched split in the table above (airport editor, route composer and map canvases single-theme;
  their host windows themed; `CommandFlyout`, `NoteFlyout`, `FavoritesContextMenu` and `LiveTrafficDvrFlyout` themed).
- Section-title mapping as listed under goal 3.
- Web front-ends keep their current theme behaviour exactly.
- Which terminal colors count as "customized": a stored value that differs from the dark default for that kind. To
  make this robust, implementation may store customization explicitly rather than infer it.
- Palette (approved by the owner as shown in the mockup; dark: surface `#252629`, header `#2D2F33`, border `#3A3C41`, text `#ECEDEF`, subtle
  `#9DA3AD`, section accent `#8EB8FF`, hover `#2F4A6E`; light: surface `#FFFFFF`, header `#F4F5F7`, border `#D9DBDF`,
  text `#1B1C1E`, subtle `#626770`, section accent `#1D5FD1`, hover `#DCE8FB`). Starting points, tuned for contrast.
  Mockup: `.superpowers/brainstorm/*/content/menu-and-bottom-bar.html` (local, not committed).

## Left to the builder

- Exact key names and file layout of the theme resources.
- The mechanism for live-updating code-built menus. The menus are rebuilt on each open, so mostly a fresh lookup
  suffices; long-lived panels need dynamic bindings.
- How to route "Match Windows" (Avalonia `ThemeVariant.Default` follows the OS).
- The light-mode default palette for terminal message kinds.
- Verification approach: existing UI tests (`tests/Yaat.Client.UI.Tests`, `Yaat.Client.UI.Render.Tests`) plus new
  tests where the code allows (for example, no literal `FontSize` in `ContextMenus`, and the preference round-trip).
