using Yaat.Client.Views.Scope.Toolbar.Eram;

namespace Yaat.Client.Views.Scope.Toolbar;

/// <summary>
/// The tooltips of YAAT's own Scope toolbar buttons, the ones a real STARS or ERAM does not have: one short sentence each,
/// shared by the STARS DCB's YAAT pages, the MIXED toolbar and the ERAM toolbar's YAAT menu. A standard button has none.
/// </summary>
public static class ScopeButtonTips
{
    /// <summary>The tooltip of the YAAT button that opens YAAT's own controls, on the STARS DCB and the ERAM toolbar.</summary>
    public const string YaatOpener = "Opens YAAT-only controls that are not on a real STARS or ERAM scope.";

    /// <summary>The tooltip of the ERAM YAAT menu's BRITE, which holds the YAAT-only brightness controls.</summary>
    private const string YaatBrite = "Opens brightness controls for YAAT's alerts, tools and pilot lens.";

    private static readonly Dictionary<ScopeButtonId, string> TextsById = new()
    {
        [ScopeButtonId.Profile] = "Opens the profile choice: STARS, ERAM or MIXED.",
        [ScopeButtonId.ProfileStars] = "Switches the Radar to the STARS profile.",
        [ScopeButtonId.ProfileEram] = "Switches the Radar to the ERAM profile.",
        [ScopeButtonId.ProfileMixed] = "Switches the Radar to the MIXED profile: each track drawn in its owner's style.",
        [ScopeButtonId.Datablock] = "Opens the datablock style choice: DEFAULT or EUROSCOPE.",
        [ScopeButtonId.DatablockDefault] = "Uses the profile's own datablock on every track.",
        [ScopeButtonId.DatablockEuroScope] = "Uses the EuroScope-style datablock on every track.",
        [ScopeButtonId.Others] = "Switches other controllers' datablocks between FULL and PARTIAL; lit while you have pinned one.",
        [ScopeButtonId.Auto] =
            "Unpins your OTHERS level, vector length, history count and ring sizes "
            + "so the Radar picks them by range again; lit while any is pinned.",
        [ScopeButtonId.Tools] = "Opens the ring tools and arms one, so clicking a track places a J-ring, cone or DRI halo.",
        [ScopeButtonId.ToolJRing] = "Arms the ring tool to place a J-ring on the track you click; lit while armed.",
        [ScopeButtonId.ToolCone] = "Arms the ring tool to place a cone on the track you click; lit while armed.",
        [ScopeButtonId.ToolDri5] = "Arms the ring tool to place a 5 nm DRI halo on the track you click; lit while armed.",
        [ScopeButtonId.ToolDri3] = "Arms the ring tool to place a 3 nm DRI halo on the track you click; lit while armed.",
        [ScopeButtonId.ToolSize] = "Sets the J-ring radius and cone length the next placement takes.",
        [ScopeButtonId.Tdm] = "Turns top-down mode, which shows ground targets, on or off.",
        [ScopeButtonId.MapSearch] = "Opens the video-map list: search the maps by STARS id or name and turn them on or off.",
        [ScopeButtonId.Mva] = "Shows or hides the minimum vectoring altitude map.",
        [ScopeButtonId.Display] = "Opens YAAT's display controls, such as fixes, the view lock and datablock deconfliction.",
        [ScopeButtonId.DisplayFix] = "Shows or hides navaids and fixes.",
        [ScopeButtonId.DisplayWx] = "Shows or hides weather.",
        [ScopeButtonId.DisplayLock] = "Locks the Radar against panning and zooming.",
        [ScopeButtonId.DisplayDcnf] = "Steps datablock deconfliction through off, snap and free-form.",
        [ScopeButtonId.DisplayOffCntr] = "Pans the Radar back to the facility's home center; lit while the view is off it.",
        [ScopeButtonId.Rr] = "Opens the range ring controls.",
        [ScopeButtonId.RrShow] = "Shows or hides the range ring.",
        [ScopeButtonId.RrPlace] = "Places the range ring where you next click.",
        [ScopeButtonId.RrSize] = "Sets the spacing between range rings.",
        [ScopeButtonId.RrCenter] = "Moves the range ring back to the facility's home centre.",
        [ScopeButtonId.Db] = "Opens YAAT's datablock controls, such as dwell and the ATPA cones.",
        [ScopeButtonId.Db4thLine] = "Shows or hides the fourth line of every datablock.",
        [ScopeButtonId.DbDwell] = "Shows a track's full datablock while you hover over it.",
        [ScopeButtonId.DbAtpa] = "Shows the ATPA in-trail distance in datablocks.",
        [ScopeButtonId.DbAtpaAlertCones] = "Draws the ATPA cone for pairs in the Warning or Alert state.",
        [ScopeButtonId.DbAtpaMonitorCones] = "Draws the ATPA cone for pairs in the Monitor state.",
        [ScopeButtonId.DbCaRing] = "Draws a ring around each ERAM conflict alert pair.",
        [ScopeButtonId.DbSatComm] = "Shows the SatComm star after a satcom-equipped flight's callsign in ERAM datablocks.",
        [ScopeButtonId.DbChar] = "Sets the datablock character size.",
        [ScopeButtonId.Views] = "Opens YAAT's list views, such as SSA and the RPO queue.",
        [ScopeButtonId.ViewSsa] = "Shows or hides the SSA: the time, the primary airport's altimeter and the range.",
        [ScopeButtonId.ViewCa] = "Shows or hides the LA/CA/MCI list.",
        [ScopeButtonId.ViewRpoQueue] = "Shows or hides the RPO queue.",
        [ScopeButtonId.ViewCrr] = "Shows or hides the CRR groups: each aircraft's live distance to its group's point.",
        [ScopeButtonId.ViewWxReport] = "Shows or hides the ERAM weather report list (WR).",
        [ScopeButtonId.ViewAltimSet] = "Shows or hides the ERAM altimeter settings list (AR).",
        [ScopeButtonId.ViewCode] = "Shows or hides the ERAM beacon code list (QB).",
        [ScopeButtonId.ViewPosCheck] = "Shows or hides the ERAM position relief check list.",
        [ScopeButtonId.ViewEmergCheck] = "Shows or hides the ERAM emergency check list.",
        [ScopeButtonId.Lens] = "Opens the pilot lens controls; the lens shows each aircraft's intent path, queued commands and check-in tag.",
        [ScopeButtonId.LensOn] = "Turns the pilot lens on or off.",
        [ScopeButtonId.LensPath] = "Shows or hides each aircraft's intent path.",
        [ScopeButtonId.LensQueue] = "Shows or hides each aircraft's queued-commands badge.",
        [ScopeButtonId.LensCheckIn] = "Shows or hides each aircraft's check-in tag.",
        [ScopeButtonId.BriteAlerts] = "Sets the brightness of alerts.",
        [ScopeButtonId.BriteLine4] = "Sets the brightness of the datablock fourth line.",
        [ScopeButtonId.BriteDwell] = "Sets the brightness of the dwell datablock.",
        [ScopeButtonId.BriteRings] = "Sets the brightness of the range ring and placed rings.",
        [ScopeButtonId.BriteLens] = "Sets the brightness of the pilot lens.",
        [ScopeButtonId.BarHide] = "Hides the toolbar down to a small SHOW BAR tile.",
        [ScopeButtonId.BarShow] = "Shows the hidden toolbar again.",
    };

    /// <summary>The tooltip of the YAAT button with <paramref name="id"/>, or null for a standard button.</summary>
    public static string? Of(ScopeButtonId id) => TextsById.GetValueOrDefault(id);

    /// <summary>The tooltip of the ERAM toolbar button of <paramref name="type"/>, or null for one ERAM has of its own.</summary>
    public static string? Of(EramButtonType type) =>
        type switch
        {
            EramButtonType.YaatMenu => YaatOpener,
            EramButtonType.YaatBriteMenu => YaatBrite,
            _ when type.IsYaat() && (EramBar.ClassicIdOf(type) is { } id) => Of(id),
            _ => null,
        };
}
