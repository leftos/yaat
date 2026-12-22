using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Yaat.Client.Services;
using Yaat.Client.Views.Scope;

namespace Yaat.Client.ViewModels;

public partial class MainViewModel
{
    // Bumped by every push and every apply, so a decode that finishes after a newer push or a room exit is dropped.
    private int _nexradGeneration;

    /// <summary>
    /// The room's NEXRAD picture (<see cref="ServerConnection.NexradChanged"/>), drawn by the Scope's ERAM look under the video
    /// maps; null while the room sends none, after a clear and out of a room. Server-authoritative and replaced whole on every
    /// push; a joiner gets one after the weather seed.
    /// </summary>
    [ObservableProperty]
    private NexradPicture? _nexrad;

    /// <summary>
    /// Decodes and classifies the push's PNG on the thread pool, then posts it to the UI thread, where it is published unless a
    /// newer push or a room exit came first. The task ends once the post is queued and never faults: a failed decode logs an
    /// error and publishes null.
    /// </summary>
    internal Task OnNexradChanged(NexradChangedDto dto)
    {
        int generation = Interlocked.Increment(ref _nexradGeneration);
        return Task.Run(() =>
        {
            NexradPicture? picture = DecodeNexrad(dto);
            Dispatcher.UIThread.Post(() => PublishNexrad(picture, generation));
        });
    }

    /// <summary>Sets the picture at once, on the UI thread, dropping any decode still running; null clears it.</summary>
    internal void ApplyNexrad(NexradPicture? picture)
    {
        Interlocked.Increment(ref _nexradGeneration);
        Nexrad = picture;
    }

    private NexradPicture? DecodeNexrad(NexradChangedDto dto)
    {
        try
        {
            return NexradPicture.FromDto(dto);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Decoding the NEXRAD picture ({Bytes} bytes) failed; drawing none", dto.Image?.Length ?? 0);
            return null;
        }
    }

    private void PublishNexrad(NexradPicture? picture, int generation)
    {
        if (generation == Volatile.Read(ref _nexradGeneration))
        {
            Nexrad = picture;
        }
    }
}
