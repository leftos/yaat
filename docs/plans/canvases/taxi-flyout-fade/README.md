# The menu gives way to a previewed taxi route

The record of the mock for YAAT-4573: how the Ground View's menu and its taxi flyout clear the route they preview.

- **A, chosen by the owner**: menu and flyout fade to 15 % while they cover the route, and the row under the mouse stays solid ([`lane-a.png`](lane-a.png)).
- A2: they fade for every route pointed at, covered or not, so that nothing blinks between rows.
- B: only the flyout stays and slides aside within its own width. 9 to 20 % of a long route stays hidden.
- C: the menu opens at the far edge of the view with a line to the point. Every right-click then takes about ten times the mouse travel.
