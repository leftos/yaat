# What's new

## Stops and clearances on taxi routes

A taxi route on the ground view now shows what will happen along it. An orange bar tagged `HS C` or `HS 28R` stands at each planned stop, a green bar with a tick at each approved runway crossing, and a stored line-up or takeoff clearance tags the departure runway `LUAW 28L` or `CTO 28L`. The marks are on the route you hover, on the routes kept on screen and on the routes a menu previews.

![Taxi routes on the ground view with orange stop bars, green approved crossings and a departure clearance tag](img/ground-route-marks.png)

## Command bubbles in a replay

Replaying a scenario from the Timeline Bar now shows each command where it went. A blue callout above and to the right of the aircraft's datablock carries a dim RPO or CRC prefix and the command text, stays up for 4 seconds of playing time, and stacks up to 3 per aircraft with the newest on top. They follow the replay at any speed, freeze on pause, and clear on a seek, skip or rewind. The Command bubbles toggle on the Timeline Bar turns them off.

## Local airport layout overrides

The Load Scenario window has a new Layout overrides section. Add your own airport map files (GeoJSON) and that load uses them in place of the vNAS maps, so you can try a map change in a room before it is published. The ground view shows a Local layout override badge, and recordings keep the maps they ran on. CRC's video maps stay the vNAS ones.

![The Load Scenario window with its Layout overrides section](../user-guide/img/load-scenario-dialog.png)

## ERAM GeoMaps

On a center position, the Radar under the ERAM profile now draws your center's ERAM GeoMaps from the ARTCC config instead of the STARS video maps, one GeoMap at a time. Type `MR` to list them and `MR <name>` to switch. The GEOMAP button shows the current GeoMap, and its menu holds that GeoMap's filter buttons, which choose the lines it draws.

BRIGHT › MAP BRIGHT sets the brightness of each of the GeoMap's brightness groups (BCGs), as does `.scope brite bcgN <0-100>`. Lines open dim, as in CRC, and a group at 0 is hidden. Hold Alt for filters and groups 21 to 40.

![The ERAM Radar at 200 NM drawing ZOA's ZOAHI GeoMap, with BRIGHT › MAP BRIGHT open on its brightness groups](img/whats-new-eram-geomaps.png)
