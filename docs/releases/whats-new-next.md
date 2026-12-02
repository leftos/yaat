# What's new

## Scenario Editor

Tools › Scenario Editor brings scenario authoring into YAAT. It lists the scenarios of every ARTCC you may edit, keeps your edits as working copies saved in the background with undo, and checks each field as you type: unknown aircraft types, airline-fleet mismatches, missing ARWY triggers, parking spots that are not on the airport's map and more, counted by severity in the status bar. Click the count to jump to any finding.

Settings only YAAT understands (active runways per airport, the student's lowest position, the live-session flag) carry a YAAT-only badge and live in a sidecar beside the working copy. The status bar says whether the scenario stays ATCTrainer-compatible, Export JSON writes the scenario and its sidecar together, and Test in Room loads the working copy into your room with its sidecar's settings.

The Tools menu adds Search and replace, Procedure fixup, an RPO sheet export, scenario metrics and an N-number finder.

![The Scenario Editor on its General tab, with YAAT-only badges on the generator settings and the status bar showing the live-check counts and the ATCTrainer-compatibility status](img/whats-new-scenario-editor.png)

## Airport Editor

Tools › Airport Editor opens an airport's ground map from the vNAS cache, a file or a folder, over its vNAS satellite image or USGS aerial tiles. Click a feature to see its properties, mark taxiways as movement or non-movement area, and tag gate areas with airlines and a largest design group.

The Graph toggle draws the ground graph YAAT builds from the map, with its issues and disconnected stands; Probe mode draws the route a large jet would taxi between two clicked nodes; Fillet mode shows every taxiway corner's curve and lets you remove, resize or pin it. Ctrl+S exports the map as GeoJSON, and Write sidecar saves the movement marks and fillet overrides into the airport's sidecar.

![The Airport Editor with the KOAK ground map and its Graph overlay drawn](img/whats-new-airport-editor.png)

## Flight Strip Editor

The Scenario Editor's Flight Strip Editor shows an aircraft's strip or half-strip as it will print, sets its bay, boxes and moves, and shows where each printed box comes from. Strip commands from other presets appear as locked rows linked to their preset.

![The Flight Strip Editor for SWA1822, with its strip, its bay and its preset steps](img/whats-new-strip-editor.png)

## Find video maps from the STARS DCB

The STARS DCB has a MAP LIST tile, and the classic MAPS tray a SEARCH button. Each opens a list of the position's video maps that you can filter by STARS number or name, turning any map on or off from the list.

![The STARS DCB's MAP LIST open with the search "oak" filtering the video maps](img/whats-new-map-list.png)
