using Yaat.Client.ContextMenus;
using Yaat.Client.Services;
using Yaat.Sim.Commands;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>The one place the UI tests build a <see cref="MenuContext"/>: a canvas click with no multi-selection.</summary>
internal static class TestMenuContext
{
    /// <summary>A context for a right-click on <paramref name="callsign"/>, with an empty <see cref="MenuClick.Selection"/>.</summary>
    public static MenuContext Create(
        string callsign,
        string initials,
        IMenuAircraft? previousSelection,
        bool soloTrainingMode,
        VfrCommandsForIfr vfrCommandsForIfr
    ) =>
        new(
            new MenuClick(callsign, previousSelection, null, []),
            new MenuSession(
                initials,
                soloTrainingMode,
                vfrCommandsForIfr,
                QuickCommandDefaults.For,
                SoloAdvisoryPrefill.TrueValues,
                false,
                CommandScheme.Default(),
                ShowQuickCommandIcons: true,
                ActiveTcp: null,
                ActivePositionCallsign: null,
                ActiveTrackFacilityId: null,
                PrimaryAirportId: null,
                Student: null
            )
        );

    /// <summary><paramref name="context"/> in a room whose student position is OAK_APP, 3Y.</summary>
    public static MenuContext WithStudent(MenuContext context) =>
        context with
        {
            Session = context.Session with { Student = new("OAK_APP", "NCT", "3Y") },
        };
}
