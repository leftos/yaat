namespace Yaat.Client.Views.Scope;

/// <summary>
/// CRC's ERAM RADAR FILTER toggles (<c>RadarFilters</c>, CRC's own values), each lit while set and kept in pref sets. Each only
/// re-admits what the altitude limits (ALT LIM) and the no-Mode-C rule leave out (<see cref="EramAltitudeFilter"/>); none hides
/// anything. NON MODE-C toggles and lights with no effect, as in CRC.
/// </summary>
[Flags]
public enum EramRadarFilters
{
    /// <summary>No filter set: CRC's default.</summary>
    None = 0,

    /// <summary>ALL LDBS: every limited data block shows, whatever its altitude.</summary>
    AllLdbs = 1,

    /// <summary>PR LDB: the LDB of a paired track whose beacon code SELECT BEACON's list holds shows.</summary>
    PairedLdbs = 2,

    /// <summary>UNP LDB: the LDB of an unpaired track whose beacon code SELECT BEACON's list holds shows.</summary>
    UnpairedLdbs = 4,

    /// <summary>ALL PRIM: every primary target and its history show.</summary>
    AllPrimary = 8,

    /// <summary>NON MODE-C: toggles and lights; CRC draws nothing differently for it, nor does YAAT.</summary>
    NonModeC = 16,

    /// <summary>SELECT BEACON: a target and its history show while the QB code list holds its beacon code.</summary>
    SelectBeacon = 32,
}
