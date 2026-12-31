# UI text

How the client's text is written: labels, buttons, menus, tooltips, descriptions, questions, errors and notices, in the desktop client, vStrips and vTDLS. What pilots say is in [pilot-phraseology.md](pilot-phraseology.md); the names of things are in [CONTEXT.md](CONTEXT.md).

The reader is an instructor running a session or a student working a position: they know air traffic control, and they are busy.

## Labels

- **Sentence case** for buttons, tabs, menu items, labels and column headers: "Save weather as…". Window titles are in title case. Product and system names keep their capitals, and text copied from STARS, ERAM, ASDE-X or CRC stays as the real display has it.
- A label has no colon and no full stop. It says what the user gets, never what the code checks.
- A measurement names its unit in the label or the header: "Wind (kt)". An abbreviation stands only where the column is too narrow for the word, with a tooltip.
- "…" is one character. It marks a command that asks for more before it acts, or work in progress.

## Names

- One thing has one name everywhere: button, tooltip, status line, Settings, menu and user guide. It is the name in the glossary; a field that several authoring tools show has the name the Aircraft or General tab gives it.
- The room's panel is "Session settings". A setting that stands both there and in Settings has the same label in both.
- No word of the code reaches the screen: no class, method, format or library name, no JSON key, id, index or node number, no payload, snapshot, seed or null. A key of a file the user edits by hand (an airport customization file) may stand beside the plain words for it. A log file may be named as the place for details.

## Descriptions and tooltips

- A description says what changes for the user, in 50 words at most. References and exceptions go to the user guide. A description that repeats its label is left out.
- A switch is described with "On, …" and "Off, …".
- No text states a default by hand: "Reset section" and the user guide show them.
- A tooltip says something the label does not. It opens with a verb ("Shows", "Sets") and ends with a full stop.
- A grayed control says what it needs, in a tooltip that shows while it is grayed (`ToolTip.ShowOnDisabled`) or in a line beside it.

## Questions and errors

- A question's buttons are its verbs: "Delete set" and "Cancel", never Yes and No. When a choice loses work or removes something from the room, the question says what goes and for whom.
- An error is "Could not {do what}: {cause}." and then what to do, when something can be done. The cause is in the user's words. An exception's own text may stand as the cause where it names something the user can act on (a file in use, no connection), never as the whole message; otherwise it goes to the log.
- An error about a field names the field when more than one is on screen.
- A text placed into a template does not repeat the template's lead.

## Small marks

- Distances in nm, heights in ft, speeds in kt, session times as m:ss.
- A path through menus or pages is "Settings › Speech". Spelling is American.
- A count has a singular: "1 scenario", "2 scenarios", never "(s)".
- A text that names a setting, a page, a command or a limit takes it from the code where it can. Otherwise search the texts for the old name whenever one is renamed.
