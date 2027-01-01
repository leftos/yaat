# The context-menu builder: one menu on every view

The design rules of `AircraftMenuBuilder` (`Yaat.Client.Core/ContextMenus`), which a change to any right-click menu must honour. What the menus offer, item by item, is in [client-context-menus.md](client-context-menus.md).

## No menu varies by view

The Scope, the ground view and the aircraft list offer the same actions for the same aircraft. What the builder is told is the aircraft, the click (`MenuClick`: the callsign, the previous selection, the clicked point, the list's selected rows), the host and the view's section. It is never told which view opened the menu.

The reason: what a controller can do to an aircraft depends on the aircraft, never on where it was clicked, so an action found on one view is there on the others.

Rejected: a builder per view, or one builder with view branches and host capability flags. Each lets the same aircraft offer different actions from view to view. It follows that:

- An item shows by its own predicate (`AircraftCommandApplicability`), from the aircraft, the click and the session.
- `IMenuHost` has no capability flags and every member works from every view. `ClientMenuHost` is the one client implementation (`PointMenuHostCache` wraps it for a point menu); a new member is also served by the test hosts.
- An action that needs one view's canvas is still offered everywhere, and the host brings that view up. Draw taxi route… and Push route… show the primary ground view (its tab, or its popped-out window) and start the draw there.
- Every view sends through `MainViewModel.SendCommandForViewAsync`, so a failed send shows in the status line.
- The aircraft list is single-select. It takes the relative items' sender by the canvases' rule: the row selected before the right-click, when that is another aircraft.

`MenuGoldenTests.EveryView_SharesTheMenuOutsideItsViewSection` holds the three views to one tree.

## The view section

A view adds only the canvas items it alone can serve, through the `viewSection` argument. The builder calls it once, never for a delayed spawn, and places what it returns last in All commands after a separator; in a point menu it sits at the root, after the point items. Delete and the RPO hand-off items therefore never come before it, so a pointer overshooting a display item does not land on them.

The Scope's section is its display items and Draw route, the ground's is Display, and the list's is empty. Section items are view-only: they have no catalog entry and no `MenuIds` constant, and no quick-command list can name them. `CanvasMenuItems` builds them from canvas state passed as arguments, so their labels are testable headlessly.

Rejected: quick commands supplied by a view section, which would make the quick lists differ by view. An action that belongs on a quick list is a catalog entry on every view.

## The point menu

A right-click on the Scope's map, or on a taxi node, runway threshold or runway surface on the ground, with an aircraft selected, goes through the same builder with `MenuClick.Point` set and the selected aircraft as `Callsign`. It opens the point menu only: the point header, the point items, then the view's point section. It has no command tree, Favorites, Delete or RPO items.

The point items are `point.*` catalog entries shown by predicates on the aircraft and the point, never by the view:

- Airborne and controllable: Fly heading, Direct to, Append direct to (while navigating to a fix), Hold at {point}… and the two 360s. Those naming the point by its fix-radial-distance need the host to give one.

  Hold at {point}… opens a flyout for the one clicked point (`PointHoldFlyout`) and sends `HOLDP`; the 360s send `HFIXL` / `HFIXR` at once.
- A taxi node, for an aircraft that can be given a taxi route: Taxi here and Custom taxi…. A named parking or spot node, for one that can push back: Push to. A taxi node behind an aircraft stopped on a taxiway, on that taxiway or the marker of one of its spots: Push back past here.
- A runway surface, for an aircraft that can be given a taxi route: Taxi to runway.
- Warp here: `WARPG #node` where the point has a node, else the warp flyout seeded with the fix-radial-distance.

Fly heading sends a magnetic heading: the true bearing to the point, converted at the aircraft's position and rounded to five degrees (`MenuCatalog.PointFlyHeading`). A threshold click routes Taxi here and seeds Custom taxi… to the clicked runway end (`MenuPoint.RunwayEnd`).

The view's point section holds what is about the point or the canvas, whatever the aircraft. With nothing selected it is the whole menu and the builder is not called: `Build` throws on a point click without an aircraft.

Rejected: the aircraft's full menu on a point click, which would push the canvas tools below a long menu on every map click. Also rejected: point menus built by each view, which would give the Scope and the ground different actions for one point.

The point menu's header, icon strip, taxi flyouts and armed-behind form are described in [client-context-menus.md](client-context-menus.md).

## Tests

`AircraftMenuBuilderTests` (order and branches), `PointMenuTests` (the point items), `PointHoldMenuTests` and `PointHoldFlyoutTests` (the hold among them and its flyout), `PointMenuViewTests` (each view's point menu and section), `ClientMenuHostTests` (the host) and `MenuGoldenTests`, all under `tests/Yaat.Client.UI.Tests/Views/`.
