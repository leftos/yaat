using Xunit;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;
using Yaat.Sim.Simulation.Strips;
using StripKind = Yaat.Client.Services.StripItemType;

namespace Yaat.Client.Tests;

/// <summary>
/// The strip view model's decoded ink: the vNAS <c>Annotations</c> bytes decoded lazily into
/// <see cref="StripItemViewModel.Ink"/>, cached against the byte array instance, raised for the overlay to redraw, and
/// null when the bytes cannot be read.
/// </summary>
public class StripItemInkTests
{
    [Fact]
    public void OneEncodedStroke_DecodesToOneStroke()
    {
        StripItemViewModel item = Item(EncodedStroke(1, 400));

        Assert.NotNull(item.Ink);
        Assert.Single(item.Ink!.Strokes);
    }

    [Fact]
    public void TheSameByteArray_IsDecodedOnce()
    {
        byte[] annotations = EncodedStroke(1, 400);
        StripItemViewModel item = Item(annotations);
        StripInk? first = item.Ink;

        item.UpdateFromDto(Dto(annotations));

        Assert.Same(first, item.Ink);
    }

    [Fact]
    public void NewBytes_RaiseTheInkChange_AndDecodeTheNewInk()
    {
        StripItemViewModel item = Item(EncodedStroke(1, 400));
        StripInk? before = item.Ink;
        byte[] second = EncodedStroke(2, 120);
        var raised = new List<string?>();
        item.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        item.UpdateFromDto(Dto(second));

        Assert.Contains(nameof(StripItemViewModel.Ink), raised);
        Assert.Equal(StripInkCodec.Decode(second).Ink, item.Ink);
        Assert.NotSame(before, item.Ink);
    }

    [Fact]
    public void NoAnnotations_GiveNoInk()
    {
        StripItemViewModel item = Item(null);

        Assert.Null(item.Ink);
    }

    [Fact]
    public void UnreadableBytes_GiveNoInk()
    {
        StripItemViewModel item = Item([1, 2, 3]);

        Assert.Null(item.Ink);
    }

    private static StripItemViewModel Item(byte[]? annotations) => new(Dto(annotations));

    private static StripItemDto Dto(byte[]? annotations) =>
        new StripItemDto("S1", "UAL100", false, StripKind.DepartureStrip, false, new string[21]) with
        {
            Annotations = annotations,
        };

    private static byte[] EncodedStroke(int colourIndex, int fromX)
    {
        StripInkStroke stroke = new(colourIndex, 20, false, [new StripInkPoint(fromX, 264), new StripInkPoint(fromX + 2000, 264)], []);
        return StripInkCodec.Encode(new StripInk([stroke]));
    }
}
