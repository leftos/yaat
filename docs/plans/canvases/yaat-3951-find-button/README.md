# YAAT-3951: a Find button in the vStrips header

Touch users (an iPad without a hardware keyboard) had no way to open vStrips' find bar, which only Ctrl+F opened. `index.html` shows the placement options as lanes over `header-today.png`, the header as it rendered before the change.

The owner picked lane A: a magnifier-glyph button immediately left of the zoom minus button, styled as the zoom buttons and part of their group; a tap runs the Ctrl+F action.

The mock loads JetBrains Mono from a sibling `JetBrainsMono-Regular.ttf`, which is not committed; without it the page falls back to the browser's monospace font.
