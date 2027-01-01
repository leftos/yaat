using Yaat.Sim.Data.Airport;

namespace Yaat.Client.ContextMenus;

/// <summary>
/// The host's answer for the points behind a stopped aircraft a tug can push it back past
/// (<see cref="IMenuHost.GetPushPastAsync"/>, <see cref="IMenuHost.GetPushPastAt"/>).
/// </summary>
/// <param name="Taxiway">The taxiway the aircraft stands on and is pushed back along, empty for <see cref="Empty"/>.</param>
/// <param name="FacingWord">The facing it keeps, as a compass word (<c>south</c>), empty for <see cref="Empty"/>.</param>
/// <param name="Rows">The points, nearest first.</param>
public sealed record PushPastMenu(string Taxiway, string FacingWord, IReadOnlyList<PushPastRow> Rows)
{
    /// <summary>No taxiway and no point: the aircraft or the layout is unknown, or no push back starts from where it stands.</summary>
    public static PushPastMenu Empty { get; } = new("", "", []);
}

/// <summary>A point to push back past.</summary>
/// <param name="Name">The point as the simulation names it: <c>BC</c>, <c>spot 23</c>, <c>node 1926</c>.</param>
/// <param name="DistanceFt">How far the tow moves the aircraft along the taxiway, rounded to 10 ft.</param>
/// <param name="Command">The finished command: <c>PUSHP A BC S</c>.</param>
/// <param name="Goal">The tow's goal, for drawing the tow.</param>
/// <param name="EndFacingWord">The facing at the stop as a compass word, when it is not <see cref="PushPastMenu.FacingWord"/>; else null.</param>
/// <param name="InClearanceOf">The other taxiways whose clearance the aircraft stops in, as the command's answer names them.</param>
public sealed record PushPastRow(
    string Name,
    int DistanceFt,
    string Command,
    TugGoal Goal,
    string? EndFacingWord,
    IReadOnlyList<string> InClearanceOf
);
