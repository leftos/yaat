using Avalonia.Controls;

namespace Yaat.Client.ContextMenus;

/// <summary>The catalog's handoff entries.</summary>
public static partial class MenuCatalog
{
    private static MenuCatalogEntry InitiateHandoffEntry =>
        FlyoutEntry(
            MenuIds.TrackInitiateHandoff,
            "Initiate handoff…",
            (ac, _) => AircraftCommandApplicability.IsOwned(ac),
            (label, ac, context, host) => CoordinationFlyout.Build(label, CoordinationVerb.Handoff, ac, context, host)
        );

    /// <summary>Bare <c>HO</c>, which hands the track to the student's position in its owner's name; the row names the position.</summary>
    private static MenuCatalogEntry HandoffToStudentEntry =>
        new(
            MenuIds.TrackHandoffToStudent,
            "Hand off to student",
            MenuFlightRules.Both,
            (ac, _) => AircraftCommandApplicability.IsOwned(ac),
            BuildHandoffToStudent
        );

    private static MenuItem? BuildHandoffToStudent(IMenuAircraft? aircraft, MenuContext context, IMenuHost host) =>
        context.Session.Student is { } student ? BuildSend($"Hand off to {student.Code}", "HO", context, host) : null;
}
