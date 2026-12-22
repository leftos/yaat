# What's new

## Command bubbles in a replay

Replaying a scenario from the Timeline Bar now shows each command where it went. A blue callout above and to the right of the aircraft's datablock carries a dim RPO or CRC prefix and the command text, stays up for 4 seconds of playing time, and stacks up to 3 per aircraft with the newest on top. They follow the replay at any speed, freeze on pause, and clear on a seek, skip or rewind. The Command bubbles toggle on the Timeline Bar turns them off.

## ERAM GeoMaps

On a center position, the Radar under the ERAM profile now draws your center's ERAM GeoMaps from the ARTCC config instead of the STARS video maps, one GeoMap at a time. Type `MR` to list them and `MR <name>` to switch. The GEOMAP button shows the current GeoMap, and its menu holds that GeoMap's filter buttons, which choose the lines it draws.

BRIGHT › MAP BRIGHT sets the brightness of each of the GeoMap's brightness groups (BCGs), as does `.scope brite bcgN <0-100>`. Lines open dim, as in CRC, and a group at 0 is hidden. Hold Alt for filters and groups 21 to 40.

![The ERAM Radar at 200 NM drawing ZOA's ZOAHI GeoMap, with BRIGHT › MAP BRIGHT open on its brightness groups](img/whats-new-eram-geomaps.png)
