using System.Globalization;
using Yaat.Client.Models;
using Yaat.Client.Views.Scope.Profiles;

namespace Yaat.Client.Views.Scope.Toolbar;

/// <summary>Identity of one Scope toolbar button, top-level or in a menu.</summary>
public enum ScopeButtonId
{
    /// <summary>The PROFILE menu.</summary>
    Profile,

    /// <summary>The PROFILE menu's STARS pick.</summary>
    ProfileStars,

    /// <summary>The PROFILE menu's ERAM pick.</summary>
    ProfileEram,

    /// <summary>The PROFILE menu's MIXED pick.</summary>
    ProfileMixed,

    /// <summary>The DATABLOCK menu: the room's datablock setting.</summary>
    Datablock,

    /// <summary>The DATABLOCK menu's DEFAULT pick: the profile's own datablock.</summary>
    DatablockDefault,

    /// <summary>The DATABLOCK menu's EUROSCOPE pick: the EuroScope datablock on every track.</summary>
    DatablockEuroScope,

    /// <summary>The range spinner.</summary>
    Range,

    /// <summary>OTHERS: shows others' block level in effect and flips it, pinning it; lit while it is pinned.</summary>
    Others,

    /// <summary>VECTOR: the wheel steps the vector minutes in effect, pinning them; a click flips OWN and ALL.</summary>
    Vector,

    /// <summary>HIST: the wheel steps the history dot count in effect, pinning it.</summary>
    Hist,

    /// <summary>AUTO: clears every pinned band value; lit while any is pinned.</summary>
    Auto,

    /// <summary>The MAPS menu; its tray holds CLR ALL and the Scope's map toggles.</summary>
    Maps,

    /// <summary>TDM: turns top-down mode, which shows ground targets, on or off; lit while it is on.</summary>
    Tdm,

    /// <summary>The MAPS menu's CLR ALL.</summary>
    MapClear,

    /// <summary>A MAPS menu map toggle: one id shared by every map toggle, each told apart by its STARS id (the button's value).</summary>
    MapToggle,

    /// <summary>The MAPS menu's SEARCH (the STARS DCB's MAP LIST): opens the video-map search popup.</summary>
    MapSearch,

    /// <summary>The DB menu.</summary>
    Db,

    /// <summary>The DB menu's 4TH LINE toggle.</summary>
    Db4thLine,

    /// <summary>The DB menu's DWELL toggle.</summary>
    DbDwell,

    /// <summary>The DB menu's ATPA DIST toggle: blocks show the ATPA in-trail distance.</summary>
    DbAtpa,

    /// <summary>The DB menu's ALERT CONES toggle: an ATPA pair in the Warning or Alert state draws its cone.</summary>
    DbAtpaAlertCones,

    /// <summary>The DB menu's MONITOR CONES toggle: an ATPA pair in the Monitor state draws its cone.</summary>
    DbAtpaMonitorCones,

    /// <summary>The DB menu's CA RING toggle: an ERAM conflict pair draws its ring.</summary>
    DbCaRing,

    /// <summary>The DB menu's CHAR spinner.</summary>
    DbChar,

    /// <summary>The ERAM DB FIELDS menu's SAT COMM toggle: ERAM blocks draw the SatComm star. Tray-only: no classic menu shows it.</summary>
    DbSatComm,

    /// <summary>The Views menu.</summary>
    Views,

    /// <summary>The Views menu's SSA toggle.</summary>
    ViewSsa,

    /// <summary>The Views menu's LA/CA/MCI toggle.</summary>
    ViewCa,

    /// <summary>The Views menu's RPO QUEUE toggle.</summary>
    ViewRpoQueue,

    /// <summary>The Views menu's CRR toggle.</summary>
    ViewCrr,

    /// <summary>The Views menu's WX REPORT toggle: ERAM's Weather Station Report view.</summary>
    ViewWxReport,

    /// <summary>The Views menu's ALTIM SET toggle: ERAM's Altimeter Settings view.</summary>
    ViewAltimSet,

    /// <summary>The Views menu's CODE toggle: ERAM's Beacon Code view.</summary>
    ViewCode,

    /// <summary>The Views menu's POS CHECK toggle: ERAM's Check List view with the position relief check list.</summary>
    ViewPosCheck,

    /// <summary>The Views menu's EMERG CHECK toggle: ERAM's Check List view with the emergency check list.</summary>
    ViewEmergCheck,

    /// <summary>The TOOLS menu; its tray holds the Rings tool.</summary>
    Tools,

    /// <summary>The TOOLS menu's J-RING: arms the Rings tool to place J-rings; lit while armed.</summary>
    ToolJRing,

    /// <summary>The TOOLS menu's CONE: arms the Rings tool to place cones; lit while armed.</summary>
    ToolCone,

    /// <summary>The TOOLS menu's DRI 5: arms the Rings tool to place 5 NM DRI halos; lit while armed.</summary>
    ToolDri5,

    /// <summary>The TOOLS menu's DRI 3: arms the Rings tool to place 3 NM DRI halos; lit while armed.</summary>
    ToolDri3,

    /// <summary>The TOOLS menu's SIZE spinner: the J-ring radius and cone length a placement takes.</summary>
    ToolSize,

    /// <summary>The BRITE menu.</summary>
    Brite,

    /// <summary>The BRITE menu's MAP A spinner.</summary>
    BriteMapA,

    /// <summary>The BRITE menu's MAP B spinner.</summary>
    BriteMapB,

    /// <summary>The BRITE menu's TARGETS spinner.</summary>
    BriteTargets,

    /// <summary>The BRITE menu's FDB spinner.</summary>
    BriteFdb,

    /// <summary>The BRITE menu's LINE 4 spinner.</summary>
    BriteLine4,

    /// <summary>The BRITE menu's ALERTS spinner.</summary>
    BriteAlerts,

    /// <summary>The BRITE menu's DWELL spinner.</summary>
    BriteDwell,

    /// <summary>The BRITE menu's HIST spinner.</summary>
    BriteHist,

    /// <summary>The BRITE menu's VECTOR spinner.</summary>
    BriteVector,

    /// <summary>The BRITE menu's RINGS spinner.</summary>
    BriteRings,

    /// <summary>The BRITE menu's LENS spinner.</summary>
    BriteLens,

    /// <summary>The BRITE menu's LST spinner: CRC STARS's list group, which the STARS pinned markers draw at.</summary>
    BriteLst,

    /// <summary>The BRITE menu's TEXT spinner: CRC ERAM's text group, which the ERAM pinned markers' labels draw at.</summary>
    BriteText,

    /// <summary>The PILOT LENS menu; lit while the lens is on or its tray is open.</summary>
    Lens,

    /// <summary>The PILOT LENS menu's ON toggle: the lens's master switch.</summary>
    LensOn,

    /// <summary>The PILOT LENS menu's PATH toggle: the intent path overlay.</summary>
    LensPath,

    /// <summary>The PILOT LENS menu's QUEUE toggle: the queued-commands badge overlay.</summary>
    LensQueue,

    /// <summary>The PILOT LENS menu's CHECKIN toggle: the check-in tag overlay.</summary>
    LensCheckIn,

    /// <summary>The PREF menu; its tray holds the facility's pref sets and the pref-set actions.</summary>
    Pref,

    /// <summary>A PREF menu set button: one id shared by every set, each told apart by its name (the button's value).</summary>
    PrefSet,

    /// <summary>The PREF menu's SAVE.</summary>
    PrefSave,

    /// <summary>The PREF menu's SAVE AS, which types a new set's name into the command box.</summary>
    PrefSaveAs,

    /// <summary>The PREF menu's RENAME, which types the active set's new name into the command box.</summary>
    PrefRename,

    /// <summary>The PREF menu's DELETE of the active set.</summary>
    PrefDelete,

    /// <summary>MVA: turns the MVA altitude tint on or off; lit while it is on.</summary>
    Mva,

    /// <summary>The DISPLAY menu; its tray holds FIX, WX, LOCK, DCNF and OFF CNTR.</summary>
    Display,

    /// <summary>The DISPLAY menu's FIX: turns the overlay of the chart's fixes on or off; lit while it is on.</summary>
    DisplayFix,

    /// <summary>The DISPLAY menu's LOCK: turns wheel zoom and right-drag pan off; lit while locked.</summary>
    DisplayLock,

    /// <summary>The DISPLAY menu's OFF CNTR: pans back to the facility's home centre; lit while the scope is off it.</summary>
    DisplayOffCntr,

    /// <summary>The DISPLAY menu's WX: turns the weather overlay on or off; lit while it is on.</summary>
    DisplayWx,

    /// <summary>The RR menu, showing the range ring's size or OFF; its tray holds SHOW, PLACE RR, SIZE and RR CNTR.</summary>
    Rr,

    /// <summary>The RR menu's SHOW: turns the range ring on or off; lit while it is on.</summary>
    RrShow,

    /// <summary>The RR menu's PLACE RR: arms the placement, so the next map click places the ring's centre; lit while armed.</summary>
    RrPlace,

    /// <summary>The RR menu's SIZE: steps the ring's spacing along 2, 5, 10, 15 and 20 NM.</summary>
    RrSize,

    /// <summary>The RR menu's RR CNTR: returns the ring's centre to the facility's home centre.</summary>
    RrCenter,

    /// <summary>
    /// The DISPLAY menu's DCNF: steps datablock deconfliction through Off, Snap and Free-form, reading DCNF, DCNF S or
    /// DCNF F; lit while it is on.
    /// </summary>
    DisplayDcnf,

    /// <summary>HIDE: hides the Scope's bar to its SHOW tile.</summary>
    BarHide,

    /// <summary>The SHOW tile's SHOW BAR, standing in the hidden classic bar's place: shows the bar again.</summary>
    BarShow,
}

/// <summary>How a Scope toolbar button acts.</summary>
public enum ScopeButtonKind
{
    /// <summary>A click runs the button's command.</summary>
    Command,

    /// <summary>A click turns the button's setting on or off.</summary>
    Toggle,

    /// <summary>A click opens or closes the tray of the button's children.</summary>
    Menu,

    /// <summary>The wheel steps the button's value; it shows the value after its label.</summary>
    Spinner,
}

/// <summary>One Scope toolbar button.</summary>
/// <param name="Id">The button's identity.</param>
/// <param name="Label">The uppercase label the button shows.</param>
/// <param name="Kind">How the button acts.</param>
/// <param name="Children">A menu's buttons, in tray order; empty for any other kind.</param>
/// <param name="Value">
/// The value the button stands for: the profile name a profile pick picks, the datablock setting name a datablock pick picks, the view
/// name a view toggle opens, the group name
/// a BRITE spinner steps, the STARS id a map toggle turns on, the set name a PREF set button loads, the item a DB button
/// sets; else null.
/// </param>
/// <param name="Command">
/// A command button's full dot command; a toggle's command stem, to which a press appends <c> on</c> or <c> off</c>; null for
/// a menu or a spinner.
/// </param>
public sealed record ScopeButton(
    ScopeButtonId Id,
    string Label,
    ScopeButtonKind Kind,
    IReadOnlyList<ScopeButton> Children,
    string? Value,
    string? Command
);

/// <summary>The ERAM check list the Check List view shows: one at a time, as CRC's ActiveChecklist.</summary>
public enum EramCheckList
{
    /// <summary>The position relief check list (POS CHECK).</summary>
    Pos,

    /// <summary>The emergency check list (EMERG CHECK).</summary>
    Emerg,
}

/// <summary>The Scope toolbar's buttons, in bar order, and the <c>.scope</c> and <c>.view</c> commands they run.</summary>
public static class ScopeToolbarButtons
{
    /// <summary>
    /// The bar's top-level buttons, left to right, before a profile orders them (<c>ScopeViewModel.ToolbarButtons</c>).
    /// A button is listed only once its behaviour exists.
    /// </summary>
    public static readonly IReadOnlyList<ScopeButton> All =
    [
        new(
            ScopeButtonId.Profile,
            "PROFILE",
            ScopeButtonKind.Menu,
            [
                ProfilePick(ScopeButtonId.ProfileStars, "STARS", ScopeProfileKind.Stars),
                ProfilePick(ScopeButtonId.ProfileEram, "ERAM", ScopeProfileKind.Eram),
                ProfilePick(ScopeButtonId.ProfileMixed, "MIXED", ScopeProfileKind.Mixed),
            ],
            null,
            null
        ),
        new(
            ScopeButtonId.Datablock,
            "DATABLOCK",
            ScopeButtonKind.Menu,
            [
                DatablockPick(ScopeButtonId.DatablockDefault, "DEFAULT", ScopeDatablockKind.Default),
                DatablockPick(ScopeButtonId.DatablockEuroScope, "EUROSCOPE", ScopeDatablockKind.EuroScope),
            ],
            null,
            null
        ),
        new(ScopeButtonId.Range, "RANGE", ScopeButtonKind.Spinner, [], null, null),
        // A press runs .scope others with the level other than the one in effect: ScopeViewModel.Press builds it.
        new(ScopeButtonId.Others, "OTHERS", ScopeButtonKind.Command, [], null, null),
        // A click runs .scope vector with the other of OWN and ALL: ScopeViewModel.Press builds it.
        new(ScopeButtonId.Vector, "VECTOR", ScopeButtonKind.Spinner, [], null, null),
        new(ScopeButtonId.Hist, "HIST", ScopeButtonKind.Spinner, [], null, null),
        new(
            ScopeButtonId.Tools,
            "TOOLS",
            ScopeButtonKind.Menu,
            [
                RingTool(ScopeButtonId.ToolJRing, "J-RING", ScopeRingTool.JRing),
                RingTool(ScopeButtonId.ToolCone, "CONE", ScopeRingTool.Cone),
                RingTool(ScopeButtonId.ToolDri5, "DRI 5", ScopeRingTool.Dri5),
                RingTool(ScopeButtonId.ToolDri3, "DRI 3", ScopeRingTool.Dri3),
                new(ScopeButtonId.ToolSize, "SIZE", ScopeButtonKind.Spinner, [], null, null),
            ],
            null,
            null
        ),
        new(ScopeButtonId.Auto, "AUTO", ScopeButtonKind.Command, [], null, AutoCommand),
        // The Scope's map toggles are facility data: ScopeViewModel.TrayChildren builds this tray.
        new(ScopeButtonId.Maps, "MAPS", ScopeButtonKind.Menu, [], null, null),
        new(ScopeButtonId.Tdm, "TDM", ScopeButtonKind.Toggle, [], null, TdmCommandStem),
        new(ScopeButtonId.Mva, "MVA", ScopeButtonKind.Toggle, [], null, MvaCommandStem),
        new(
            ScopeButtonId.Display,
            "DISPLAY",
            ScopeButtonKind.Menu,
            [
                new(ScopeButtonId.DisplayFix, "FIX", ScopeButtonKind.Toggle, [], null, FixCommandStem),
                new(ScopeButtonId.DisplayWx, "WX", ScopeButtonKind.Toggle, [], null, WxCommandStem),
                new(ScopeButtonId.DisplayLock, "LOCK", ScopeButtonKind.Toggle, [], null, LockCommandStem),
                // A press runs .scope dcnf with the mode after the one in effect: ScopeViewModel.Press builds it.
                new(ScopeButtonId.DisplayDcnf, "DCNF", ScopeButtonKind.Command, [], null, null),
                new(ScopeButtonId.DisplayOffCntr, "OFF CNTR", ScopeButtonKind.Command, [], null, CenterCommand),
            ],
            null,
            null
        ),
        // RR shows the ring's size, or OFF, so it is a full tile: ScopeViewModel.SpinnerValue builds the value.
        new(
            ScopeButtonId.Rr,
            "RR",
            ScopeButtonKind.Menu,
            [
                new(ScopeButtonId.RrShow, "SHOW", ScopeButtonKind.Toggle, [], null, RrCommandStem),
                new(ScopeButtonId.RrPlace, "PLACE RR", ScopeButtonKind.Command, [], null, RrPlaceCommand),
                new(ScopeButtonId.RrSize, "SIZE", ScopeButtonKind.Spinner, [], null, null),
                new(ScopeButtonId.RrCenter, "RR CNTR", ScopeButtonKind.Command, [], null, RrCenterCommand),
            ],
            null,
            null
        ),
        new(
            ScopeButtonId.Db,
            "DB",
            ScopeButtonKind.Menu,
            [
                DbToggle(ScopeButtonId.Db4thLine, "4TH LINE", DbLine4Item),
                DbToggle(ScopeButtonId.DbDwell, "DWELL", DbDwellItem),
                DbToggle(ScopeButtonId.DbAtpa, "ATPA DIST", DbAtpaItem),
                DbToggle(ScopeButtonId.DbAtpaAlertCones, "ALERT CONES", DbAtpaAlertConesItem),
                DbToggle(ScopeButtonId.DbAtpaMonitorCones, "MONITOR CONES", DbAtpaMonitorConesItem),
                DbToggle(ScopeButtonId.DbCaRing, "CA RING", DbCaRingItem),
                new(ScopeButtonId.DbChar, "CHAR", ScopeButtonKind.Spinner, [], DbCharItem, null),
            ],
            null,
            null
        ),
        new(
            ScopeButtonId.Views,
            "VIEWS",
            ScopeButtonKind.Menu,
            [
                ViewToggle(ScopeButtonId.ViewSsa, "SSA", ViewSsaName),
                ViewToggle(ScopeButtonId.ViewCa, "LA/CA/MCI", ViewCaName),
                ViewToggle(ScopeButtonId.ViewRpoQueue, "RPO QUEUE", ViewRpoQueueName),
                ViewToggle(ScopeButtonId.ViewCrr, "CRR", ViewCrrName),
                ViewToggle(ScopeButtonId.ViewWxReport, "WX REPORT", ViewWxReportName),
                ViewToggle(ScopeButtonId.ViewAltimSet, "ALTIM SET", ViewAltimSetName),
                ViewToggle(ScopeButtonId.ViewCode, "CODE", ViewCodeName),
                CheckListToggle(ScopeButtonId.ViewPosCheck, "POS CHECK", EramCheckList.Pos),
                CheckListToggle(ScopeButtonId.ViewEmergCheck, "EMERG CHECK", EramCheckList.Emerg),
            ],
            null,
            null
        ),
        new(
            ScopeButtonId.Lens,
            "PILOT LENS",
            ScopeButtonKind.Menu,
            [
                new(ScopeButtonId.LensOn, "ON", ScopeButtonKind.Toggle, [], null, LensCommandStem),
                new(ScopeButtonId.LensPath, "PATH", ScopeButtonKind.Toggle, [], null, $"{LensCommandStem} {LensPathItem}"),
                new(ScopeButtonId.LensQueue, "QUEUE", ScopeButtonKind.Toggle, [], null, $"{LensCommandStem} {LensQueueItem}"),
                new(ScopeButtonId.LensCheckIn, "CHECKIN", ScopeButtonKind.Toggle, [], null, $"{LensCommandStem} {LensCheckInItem}"),
            ],
            null,
            null
        ),
        new(
            ScopeButtonId.Brite,
            "BRITE",
            ScopeButtonKind.Menu,
            [
                BriteSpinner(ScopeButtonId.BriteMapA, "MAP A", "mapa"),
                BriteSpinner(ScopeButtonId.BriteMapB, "MAP B", "mapb"),
                BriteSpinner(ScopeButtonId.BriteTargets, "TARGETS", "targets"),
                BriteSpinner(ScopeButtonId.BriteFdb, "FDB", "fdb"),
                BriteSpinner(ScopeButtonId.BriteLine4, "LINE 4", "line4"),
                BriteSpinner(ScopeButtonId.BriteAlerts, "ALERTS", "alerts"),
                BriteSpinner(ScopeButtonId.BriteDwell, "DWELL", "dwell"),
                BriteSpinner(ScopeButtonId.BriteHist, "HIST", "hist"),
                BriteSpinner(ScopeButtonId.BriteVector, "VECTOR", "vector"),
                BriteSpinner(ScopeButtonId.BriteRings, "RINGS", "rings"),
                BriteSpinner(ScopeButtonId.BriteLens, "LENS", "lens"),
                BriteSpinner(ScopeButtonId.BriteLst, "LST", "lst"),
                BriteSpinner(ScopeButtonId.BriteText, "TEXT", "text"),
            ],
            null,
            null
        ),
        // The PREF tray lists the facility's pref sets: ScopeViewModel.TrayChildren builds this tray.
        new(ScopeButtonId.Pref, "PREF", ScopeButtonKind.Menu, [], null, null),
        new(ScopeButtonId.BarHide, "HIDE", ScopeButtonKind.Command, [], null, BarHideCommand),
    ];

    /// <summary>The SSA's view name, as <c>.view</c> takes it.</summary>
    public const string ViewSsaName = "ssa";

    /// <summary>The LA/CA/MCI list's view name, as <c>.view</c> takes it.</summary>
    public const string ViewCaName = "ca";

    /// <summary>The pilot lens's RPO queue view name, as <c>.view</c> takes it.</summary>
    public const string ViewRpoQueueName = "rpoq";

    /// <summary>The ERAM Continuous Range Readout view's name, as <c>.view</c> takes it.</summary>
    public const string ViewCrrName = "crr";

    /// <summary>The ERAM Weather Station Report view's name, as <c>.view</c> takes it.</summary>
    public const string ViewWxReportName = "wxr";

    /// <summary>The ERAM Altimeter Settings view's name, as <c>.view</c> takes it.</summary>
    public const string ViewAltimSetName = "altim";

    /// <summary>The ERAM Beacon Code view's name, as <c>.view</c> takes it.</summary>
    public const string ViewCodeName = "code";

    /// <summary>The ERAM Check List view's name, as <c>.view</c> takes it.</summary>
    public const string ViewCheckName = "check";

    /// <summary>The DB 4TH LINE item, as <c>.scope db</c> takes it.</summary>
    public const string DbLine4Item = "4thline";

    /// <summary>The DB DWELL item, as <c>.scope db</c> takes it.</summary>
    public const string DbDwellItem = "dwell";

    /// <summary>The DB ATPA DIST item, as <c>.scope db</c> takes it.</summary>
    public const string DbAtpaItem = "atpa";

    /// <summary>The DB ALERT CONES item, as <c>.scope db</c> takes it.</summary>
    public const string DbAtpaAlertConesItem = "alertcones";

    /// <summary>The DB MONITOR CONES item, as <c>.scope db</c> takes it.</summary>
    public const string DbAtpaMonitorConesItem = "monitorcones";

    /// <summary>The DB CA RING item, as <c>.scope db</c> takes it.</summary>
    public const string DbCaRingItem = "caring";

    /// <summary>The DB SAT COMM item, as <c>.scope db</c> takes it.</summary>
    public const string DbSatCommItem = "satcomm";

    /// <summary>The DB CHAR item, as <c>.scope db</c> takes it.</summary>
    public const string DbCharItem = "char";

    /// <summary>The pilot lens's intent path overlay, as <c>.scope lens</c> takes it.</summary>
    public const string LensPathItem = "path";

    /// <summary>The pilot lens's queued-commands badge overlay, as <c>.scope lens</c> takes it.</summary>
    public const string LensQueueItem = "queue";

    /// <summary>The pilot lens's check-in tag overlay, as <c>.scope lens</c> takes it.</summary>
    public const string LensCheckInItem = "checkin";

    /// <summary>The verb that turns the pilot lens on or off, without its <c>on</c> or <c>off</c>.</summary>
    private const string LensCommandStem = ".scope lens";

    /// <summary>The command that turns every Scope map off (the MAPS tray's CLR ALL).</summary>
    public const string MapClearCommand = ".scope map clear";

    /// <summary>The MAPS tray's first button, CLR ALL.</summary>
    public static readonly ScopeButton MapClear = new(ScopeButtonId.MapClear, "CLR ALL", ScopeButtonKind.Command, [], null, MapClearCommand);

    /// <summary>The MAPS tray's toggle for the map with <paramref name="starsId"/>, labelled <c>{starsId} {shortName}</c>.</summary>
    public static ScopeButton MapToggle(int starsId, string shortName)
    {
        string id = starsId.ToString(CultureInfo.InvariantCulture);
        return new(ScopeButtonId.MapToggle, $"{id} {shortName}", ScopeButtonKind.Toggle, [], id, $".scope map {id}");
    }

    /// <summary>The MAPS tray's SEARCH, after CLR ALL, which opens the video-map search popup; the STARS DCB's MAP LIST runs it too.</summary>
    public static readonly ScopeButton MapSearch = new(ScopeButtonId.MapSearch, "SEARCH", ScopeButtonKind.Command, [], null, null);

    /// <summary>The command that turns the Scope map with <paramref name="starsId"/> on (<paramref name="on"/>) or off.</summary>
    public static string MapCommand(int starsId, bool on) => $".scope map {starsId.ToString(CultureInfo.InvariantCulture)} {(on ? "on" : "off")}";

    /// <summary>The command that saves the active pref set again (the PREF tray's SAVE).</summary>
    public const string PrefSaveCommand = ".scope pref save";

    /// <summary>The command that loads the pref set named <paramref name="name"/>.</summary>
    public static string PrefLoadCommand(string name) => $".scope pref load {name}";

    /// <summary>The typed prefix of SAVE AS: the command box takes the new set's name.</summary>
    public const string PrefSaveAsPrefix = ".scope pref saveas ";

    /// <summary>The typed prefix of the rename of the pref set <paramref name="name"/>: the command box takes its new name.</summary>
    public static string PrefRenamePrefix(string name) => $".scope pref rename {name} ";

    /// <summary>The command that deletes the pref set named <paramref name="name"/>.</summary>
    public static string PrefDeleteCommand(string name) => $".scope pref delete {name}";

    /// <summary>The PREF tray's SAVE, which saves the active set again; with none active, its verb says so.</summary>
    public static readonly ScopeButton PrefSave = new(ScopeButtonId.PrefSave, "SAVE", ScopeButtonKind.Command, [], null, PrefSaveCommand);

    /// <summary>The PREF tray's SAVE AS, which types a new set's name into the command box.</summary>
    public static readonly ScopeButton PrefSaveAs = new(ScopeButtonId.PrefSaveAs, "SAVE AS", ScopeButtonKind.Command, [], null, null);

    /// <summary>The PREF tray's RENAME, which types the active set's new name into the command box.</summary>
    public static readonly ScopeButton PrefRename = new(ScopeButtonId.PrefRename, "RENAME", ScopeButtonKind.Command, [], null, null);

    /// <summary>The PREF tray's DELETE, which deletes the active set.</summary>
    public static readonly ScopeButton PrefDelete = new(ScopeButtonId.PrefDelete, "DELETE", ScopeButtonKind.Command, [], null, null);

    /// <summary>
    /// The SHOW tile's SHOW BAR, which the host shows in the hidden classic bar's place as a half tile; it sits on no bar and
    /// in no tray.
    /// </summary>
    public static readonly ScopeButton BarShow = new(ScopeButtonId.BarShow, "SHOW BAR", ScopeButtonKind.Command, [], null, BarShowCommand);

    /// <summary>
    /// The buttons in no bar slot and in no classic menu's children, so <see cref="Find"/> reaches them here: those that sit in
    /// a tray alone, the SHOW tile's SHOW BAR, and the DB SAT COMM toggle, which only the ERAM DB FIELDS menu shows.
    /// </summary>
    private static readonly IReadOnlyList<ScopeButton> TrayOnly =
    [
        MapClear,
        MapSearch,
        PrefSave,
        PrefSaveAs,
        PrefRename,
        PrefDelete,
        BarShow,
        DbToggle(ScopeButtonId.DbSatComm, "SAT COMM", DbSatCommItem),
    ];

    /// <summary>The PREF tray's button for the pref set named <paramref name="name"/>, which loads it.</summary>
    public static ScopeButton PrefSetButton(string name) =>
        new(ScopeButtonId.PrefSet, name, ScopeButtonKind.Command, [], name, PrefLoadCommand(name));

    /// <summary>The command that turns the DB item <paramref name="item"/> on (<paramref name="on"/>) or off.</summary>
    public static string DbToggleCommand(string item, bool on) => $"{DbCommandStem(item)} {(on ? "on" : "off")}";

    /// <summary>The command that sets the datablock point size to <paramref name="size"/>.</summary>
    public static string DbCharCommand(int size) => $"{DbCommandStem(DbCharItem)} {size.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>The command that opens (<paramref name="open"/>) or closes the view named <paramref name="viewName"/>.</summary>
    public static string ViewCommand(string viewName, bool open) => $"{ViewCommandStem(viewName)} {(open ? "on" : "off")}";

    /// <summary>The command that floats the view named <paramref name="viewName"/> on the scope at <paramref name="place"/>.</summary>
    public static string ViewTearCommand(string viewName, ScopePlacement place) =>
        string.Create(CultureInfo.InvariantCulture, $"{ViewCommandStem(viewName)} tear {ScopePlacement.NameOf(place.Corner)} {place.Dx} {place.Dy}");

    /// <summary>The command that shows <paramref name="list"/> in the Check List view, opening the view if closed.</summary>
    public static string CheckListCommand(EramCheckList list) => $"{ViewCommandStem(ViewCheckName)} {CheckListWord(list)}";

    /// <summary>The word <c>.view check</c> takes for <paramref name="list"/>: <c>pos</c> or <c>emerg</c>.</summary>
    public static string CheckListWord(EramCheckList list) => (list == EramCheckList.Emerg) ? "emerg" : "pos";

    /// <summary>The check list <paramref name="word"/> names (<c>pos</c> or <c>emerg</c>, any case), or null for any other word.</summary>
    public static EramCheckList? ParseCheckList(string word) =>
        word.ToLowerInvariant() switch
        {
            "pos" => EramCheckList.Pos,
            "emerg" => EramCheckList.Emerg,
            _ => null,
        };

    /// <summary>The check list the VIEWS toggle with <paramref name="id"/> shows, or null for any other button.</summary>
    public static EramCheckList? CheckListOf(ScopeButtonId id) =>
        id switch
        {
            ScopeButtonId.ViewPosCheck => EramCheckList.Pos,
            ScopeButtonId.ViewEmergCheck => EramCheckList.Emerg,
            _ => null,
        };

    /// <summary>The command that returns the view named <paramref name="viewName"/> to the dock.</summary>
    public static string ViewDockCommand(string viewName) => $"{ViewCommandStem(viewName)} dock";

    /// <summary>The command that picks the profile <paramref name="kind"/> by hand.</summary>
    public static string ProfileCommand(ScopeProfileKind kind) => $".scope profile {ScopeProfilePicker.NameOf(kind)}";

    /// <summary>Whether the button with <paramref name="id"/> is a PROFILE menu pick.</summary>
    public static bool IsProfilePick(ScopeButtonId id) => id is ScopeButtonId.ProfileStars or ScopeButtonId.ProfileEram or ScopeButtonId.ProfileMixed;

    /// <summary>The command that picks the datablock setting <paramref name="kind"/> by hand.</summary>
    public static string DatablockCommand(ScopeDatablockKind kind) => $".scope datablock {ScopeProfilePicker.NameOf(kind)}";

    /// <summary>Whether the button with <paramref name="id"/> is a DATABLOCK menu pick.</summary>
    public static bool IsDatablockPick(ScopeButtonId id) => id is ScopeButtonId.DatablockDefault or ScopeButtonId.DatablockEuroScope;

    /// <summary>The command that clears every pinned band value (AUTO).</summary>
    public const string AutoCommand = ".scope auto";

    /// <summary>The command that hides the Scope's bar to its SHOW tile (HIDE).</summary>
    public const string BarHideCommand = ".scope bar hide";

    /// <summary>The command that shows the Scope's hidden bar again (the SHOW tile).</summary>
    public const string BarShowCommand = ".scope bar show";

    /// <summary>What <see cref="BarHideCommand"/> answers in the status line.</summary>
    public const string BarHiddenEcho = "Radar bar hidden";

    /// <summary>What <see cref="BarShowCommand"/> answers in the status line.</summary>
    public const string BarShownEcho = "Radar bar shown";

    /// <summary>The verb that turns top-down mode on or off, without its <c>on</c> or <c>off</c>.</summary>
    public const string TdmCommandStem = ".scope tdm";

    /// <summary>The verb that turns the MVA altitude tint on or off, without its <c>on</c> or <c>off</c>.</summary>
    public const string MvaCommandStem = ".scope mva";

    /// <summary>The verb that locks or unlocks pan and zoom, without its <c>on</c> or <c>off</c>.</summary>
    public const string LockCommandStem = ".scope lock";

    /// <summary>The command that pans the scope back to the facility's home centre (OFF CNTR).</summary>
    public const string CenterCommand = ".scope center";

    /// <summary>The verb that turns the weather overlay on or off, without its <c>on</c> or <c>off</c>.</summary>
    public const string WxCommandStem = ".scope wx";

    /// <summary>The verb that turns the FIX overlay on or off, without its <c>on</c> or <c>off</c>.</summary>
    public const string FixCommandStem = ".scope fix";

    /// <summary>The verb that turns the range ring on or off, without its <c>on</c> or <c>off</c>.</summary>
    public const string RrCommandStem = ".scope rr";

    /// <summary>The command that arms PLACE RR: the next map click places the range ring's centre.</summary>
    public const string RrPlaceCommand = ".scope rr place";

    /// <summary>The command that returns the range ring to the facility's home centre (RR CNTR).</summary>
    public const string RrCenterCommand = ".scope rr center";

    /// <summary>The command that sets the range ring's spacing to <paramref name="sizeNm"/> NM.</summary>
    public static string RrSizeCommand(int sizeNm) => $".scope rr size {sizeNm.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>The command that sets datablock deconfliction to <paramref name="mode"/>: <c>.scope dcnf snap</c>.</summary>
    public static string DcnfCommand(DatablockDeconflictMode mode) => $".scope dcnf {ScopeDeconfliction.NameOf(mode)}";

    /// <summary>The command that turns top-down mode on (<paramref name="on"/>) or off.</summary>
    public static string TdmCommand(bool on) => $"{TdmCommandStem} {(on ? "on" : "off")}";

    /// <summary>The command that pins others' block level to <paramref name="level"/> (<c>full</c> or <c>partial</c>).</summary>
    public static string OthersCommand(string level) => $".scope others {level}";

    /// <summary>The command that pins the vector length to <paramref name="minutes"/> minutes.</summary>
    public static string VectorCommand(double minutes) => $".scope vector {minutes.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>The command that unpins the vector length alone, so it follows the band again: <c>.scope vector auto</c>.</summary>
    public static string VectorAutoCommand() => ".scope vector auto";

    /// <summary>The command that draws vectors on the tracks <paramref name="ownership"/> names (<c>own</c> or <c>all</c>).</summary>
    public static string VectorOwnershipCommand(ScopeVectorOwnership ownership) => $".scope vector {ScopeVectorOwnerships.NameOf(ownership)}";

    /// <summary>The command that pins the history dot count to <paramref name="count"/>.</summary>
    public static string HistCommand(int count) => $".scope hist {count.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>The command that unpins the history dot count alone, so it follows the band again: <c>.scope hist auto</c>.</summary>
    public static string HistAutoCommand() => ".scope hist auto";

    /// <summary>
    /// The command that places, resizes or removes the ring <paramref name="tool"/> arms on the track with
    /// <paramref name="callsign"/>: <c>.scope rings jring 3.0 N123AB</c>, or <c>.scope rings dri5 N123AB</c> for a DRI.
    /// </summary>
    public static string RingsCommand(ScopeRingTool tool, double sizeNm, string callsign) =>
        (tool is ScopeRingTool.JRing or ScopeRingTool.Cone)
            ? $".scope rings {ScopeRingTools.NameOf(tool)} {ScopeRingGeometry.FormatSize(sizeNm)} {callsign}"
            : $".scope rings {ScopeRingTools.NameOf(tool)} {callsign}";

    /// <summary>The ring tool a TOOLS tray button arms, or <see cref="ScopeRingTool.None"/> for any other button.</summary>
    public static ScopeRingTool RingToolOf(ScopeButtonId id) =>
        id switch
        {
            ScopeButtonId.ToolJRing => ScopeRingTool.JRing,
            ScopeButtonId.ToolCone => ScopeRingTool.Cone,
            ScopeButtonId.ToolDri5 => ScopeRingTool.Dri5,
            ScopeButtonId.ToolDri3 => ScopeRingTool.Dri3,
            _ => ScopeRingTool.None,
        };

    /// <summary>The command that sets the scope's range to <paramref name="rangeNm"/> NM.</summary>
    public static string RangeCommand(double rangeNm) => $".scope range {rangeNm.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>The range as the RANGE readout and the SSA show it: no trailing zeros (<c>0.5</c>, <c>12.5</c>, <c>40</c>).</summary>
    public static string RangeLabel(double rangeNm) => rangeNm.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>The command that sets the BRITE group named <paramref name="group"/> to <paramref name="value"/>.</summary>
    public static string BriteCommand(string group, int value) =>
        $".scope brite {group.ToLowerInvariant()} {value.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>The button with <paramref name="id"/>, on the bar, in a menu or a tray-only button, or null.</summary>
    public static ScopeButton? Find(ScopeButtonId id) =>
        All.FirstOrDefault(b => b.Id == id)
        ?? All.SelectMany(b => b.Children).FirstOrDefault(c => c.Id == id)
        ?? TrayOnly.FirstOrDefault(b => b.Id == id);

    /// <summary>The BRITE group the spinner with <paramref name="id"/> steps, or null when it is no BRITE spinner.</summary>
    public static ScopeBrightnessGroup? BriteGroupOf(ScopeButtonId id) =>
        (Find(id) is { Kind: ScopeButtonKind.Spinner, Value: { } group }) ? ScopeBrightness.FindGroup(group) : null;

    /// <summary>
    /// The text name of <paramref name="button"/>, as a profile's or a pref set's toolbar order names it: the id's name in
    /// lowercase.
    /// </summary>
    public static string NameOf(ScopeButton button) => button.Id.ToString().ToLowerInvariant();

    // A ring tool arms locally on a press (ScopeViewModel.Press), so it carries no command; its value is the verb's kind word.
    private static ScopeButton RingTool(ScopeButtonId id, string label, ScopeRingTool tool) =>
        new(id, label, ScopeButtonKind.Toggle, [], ScopeRingTools.NameOf(tool), null);

    private static ScopeButton BriteSpinner(ScopeButtonId id, string label, string group) => new(id, label, ScopeButtonKind.Spinner, [], group, null);

    private static ScopeButton ProfilePick(ScopeButtonId id, string label, ScopeProfileKind kind) =>
        new(id, label, ScopeButtonKind.Command, [], ScopeProfilePicker.NameOf(kind), ProfileCommand(kind));

    private static ScopeButton DatablockPick(ScopeButtonId id, string label, ScopeDatablockKind kind) =>
        new(id, label, ScopeButtonKind.Command, [], ScopeProfilePicker.NameOf(kind), DatablockCommand(kind));

    private static ScopeButton ViewToggle(ScopeButtonId id, string label, string viewName) =>
        new(id, label, ScopeButtonKind.Toggle, [], viewName, ViewCommandStem(viewName));

    private static string ViewCommandStem(string viewName) => $".view {viewName}";

    // A check list toggle shows its list in the one Check List view (ScopeViewModel.Press), so it is lit only while its own list shows.
    private static ScopeButton CheckListToggle(ScopeButtonId id, string label, EramCheckList list) =>
        new(id, label, ScopeButtonKind.Toggle, [], ViewCheckName, CheckListCommand(list));

    private static ScopeButton DbToggle(ScopeButtonId id, string label, string item) =>
        new(id, label, ScopeButtonKind.Toggle, [], item, DbCommandStem(item));

    private static string DbCommandStem(string item) => $".scope db {item}";
}
