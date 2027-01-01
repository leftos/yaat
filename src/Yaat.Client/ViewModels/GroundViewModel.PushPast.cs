using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.ViewModels;

/// <summary>The tow of a pointed Push back past row, drawn with the aircraft where it ends.</summary>
/// <param name="Plan">The planned tow.</param>
/// <param name="AircraftType">The towed aircraft's type, which its outline at the end is sized by.</param>
public sealed record TowPreview(TugPlan Plan, string AircraftType);

/// <summary>
/// The points behind a stopped aircraft a tug can push it back past, as the simulation lists them, and the tow to one drawn while
/// its menu row is pointed at.
/// </summary>
public partial class GroundViewModel
{
    /// <summary>The distances shown are rounded to this, feet.</summary>
    private const double PushPastRoundingFt = 10.0;

    /// <summary>The search <see cref="GetPushPastAsync"/> runs off the UI thread; a test replaces it to see where it runs.</summary>
    internal Func<AirportGroundLayout, PushPastStance, PushPastOffers?> PushPastSearch { get; set; } = GroundCommandHandler.FindPushPastOffers;

    /// <summary>
    /// The tow drawn while a Push back past row is pointed at, or null when none is or its tow is refused. Apart from
    /// <see cref="PushRoutePreview"/>, so a closing menu never takes a drawn push route away.
    /// </summary>
    [ObservableProperty]
    private TowPreview? _towPreview;

    /// <summary>Counts the tow previews asked for and cleared: a background plan is drawn only while its own request is the latest.</summary>
    private int _towPreviewVersion;

    /// <summary>
    /// Whether <paramref name="ac"/> is in a phase and on a taxiway a push back could start from
    /// (<see cref="GroundCommandHandler.StandsOnPushTaxiway"/>); false without a layout.
    /// </summary>
    public bool StandsOnPushTaxiway(AircraftModel ac) =>
        (_domainLayout is { } layout) && (PushPastStanceOf(ac) is { } stance) && GroundCommandHandler.StandsOnPushTaxiway(layout, stance);

    /// <summary>
    /// The points behind <paramref name="ac"/> it can be pushed back past (<see cref="GroundCommandHandler.FindPushPastOffers"/>);
    /// <see cref="PushPastMenu.Empty"/> without a layout, or when no push back starts from where it stands or from its phase.
    /// Called on the UI thread, where the aircraft is read; the search runs off it.
    /// </summary>
    public Task<PushPastMenu> GetPushPastAsync(AircraftModel ac)
    {
        if ((_domainLayout is not { } layout) || (PushPastStanceOf(ac) is not { } stance))
        {
            return Task.FromResult(PushPastMenu.Empty);
        }

        Func<AirportGroundLayout, PushPastStance, PushPastOffers?> search = PushPastSearch;
        return Task.Run(() => PushPastMenuOf(search(layout, stance)));
    }

    /// <summary>The one row for node <paramref name="nodeId"/> (<see cref="GroundCommandHandler.FindPushPastOfferAt"/>), else empty.</summary>
    public PushPastMenu GetPushPastAt(AircraftModel ac, int nodeId) =>
        ((_domainLayout is { } layout) && (PushPastStanceOf(ac) is { } stance))
            ? PushPastMenuOf(GroundCommandHandler.FindPushPastOfferAt(layout, stance, nodeId))
            : PushPastMenu.Empty;

    /// <summary>How <paramref name="ac"/> stands; null in a phase <c>PUSHP</c> is refused in, wherever it stands.</summary>
    private static PushPastStance? PushPastStanceOf(AircraftModel ac)
    {
        bool holds = (ac.CurrentPhase == "Holding In Position") || HoldShortMenuHelper.IsNonRunwayBar(ac.CurrentPhase);

        // A taxi still rolling is refused only until it stops, so it keeps its rows.
        return (holds || (ac.CurrentPhase is "Taxiing" or "Holding After Pushback" or "At Parking"))
            ? new PushPastStance(ac.Position, ac.Heading, ac.AircraftType, holds)
            : null;
    }

    private static PushPastMenu PushPastMenuOf(PushPastOffers? offers) =>
        offers is null ? PushPastMenu.Empty : new PushPastMenu(offers.Taxiway, offers.FacingWord, [.. offers.Offers.Select(PushPastRowOf)]);

    private static PushPastRow PushPastRowOf(PushPastOffer offer) =>
        new(offer.Label, RoundedPushPastFt(offer.DistanceFt), offer.Command, offer.Goal, offer.EndFacingWord, offer.InClearanceOf);

    private static int RoundedPushPastFt(double distanceFt) =>
        (int)(Math.Round(distanceFt / PushPastRoundingFt, MidpointRounding.AwayFromZero) * PushPastRoundingFt);

    /// <summary>
    /// Plans the tow of <paramref name="row"/> for <paramref name="ac"/> and shows it as <see cref="TowPreview"/> once planned,
    /// unless a later call or <see cref="ClearTowPreview"/> came first. Called on the UI thread, where the aircraft and its
    /// neighbours are read; the plan runs off it.
    /// </summary>
    public void ShowTowPreview(AircraftModel ac, PushPastRow row)
    {
        ClearTowPreview();
        if (_domainLayout is not { } layout)
        {
            return;
        }

        int version = _towPreviewVersion;
        TowPreviewSettled = PlanTugInBackground(
            TowInputsOf(layout, ac, [row.Goal], ServerWorldCandidates()),
            answer =>
            {
                if ((version == _towPreviewVersion) && (answer.Plan is { } plan))
                {
                    TowPreview = new TowPreview(plan, ac.AircraftType);
                }
            }
        );
    }

    /// <summary>Takes the tow preview away, and drops one still being planned.</summary>
    public void ClearTowPreview()
    {
        _towPreviewVersion++;
        TowPreview = null;
    }

    /// <summary>
    /// Completes once the last tow preview asked for has landed on the UI thread, drawn or dropped; complete from the start when
    /// none has been.
    /// </summary>
    internal Task TowPreviewSettled { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// What <see cref="PlanPushPreview"/> plans a tow of <paramref name="aircraft"/> off any stand, to <paramref name="goals"/> and no
    /// facing to end on, from. Read on the UI thread; the result holds no aircraft model.
    /// </summary>
    private static PushMoveInputs TowInputsOf(
        AirportGroundLayout layout,
        AircraftModel aircraft,
        IReadOnlyList<TugGoal> goals,
        IReadOnlyList<NeighbourCandidate> others
    )
    {
        // The neighbours are chosen by the same body the simulation plans the executed move with, from the aircraft
        // the server's world holds, so a push the server would refuse for a neighbour shows that refusal here.
        NeighbourCandidate subject = TugCandidateOf(aircraft);
        var request = new TugRequest
        {
            Start = new PushbackPose(aircraft.Position, aircraft.Heading.Degrees),
            StartsAtStand = false,
            StandName = null,
            Footprint = AircraftFootprint.FromType(aircraft.AircraftType),
            MovementArea = MovementAreaClassification.For(layout),
            Goals = goals,
            ParkedNeighbours = TugParkedNeighbours.Build(subject, others),
            DistantNeighbours = TugParkedNeighbours.BuildDistant(subject, others),
            FinalFacingTrueDeg = null,
            PreviousKind = null,
            Forced = false,
        };
        return new PushMoveInputs(layout, request, subject, others);
    }

    /// <summary>
    /// Plans <paramref name="inputs"/> on a background thread and hands the answer to <paramref name="land"/> on the UI thread.
    /// </summary>
    /// <returns>A task that completes once <paramref name="land"/> has run, also when it throws.</returns>
    private Task PlanTugInBackground(PushMoveInputs inputs, Action<(TugPlan? Plan, string? Refusal)> land)
    {
        var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(() =>
        {
            (TugPlan? Plan, string? Refusal) answer = PlanPushPreviewOrLog(inputs);
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    land(answer);
                }
                finally
                {
                    settled.SetResult();
                }
            });
        });
        return settled.Task;
    }
}
