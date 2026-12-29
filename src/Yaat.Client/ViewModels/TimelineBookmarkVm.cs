using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yaat.Client.Theming;

namespace Yaat.Client.ViewModels;

/// <summary>
/// A user-authored timeline bookmark shown as a gold tick above the rewind slider and
/// listed in the Bookmarks dropdown. Clicking the tick or a list row rewinds the simulation
/// to <see cref="TimeSeconds"/>. Unlike <see cref="TimelineMarkerVm"/> (the auto-generated
/// Finding/Command ticks) the <see cref="Name"/> is user-editable, so this is an
/// <see cref="ObservableObject"/> rather than an init-only record.
///
/// Per-item Rename/Delete/Jump live as commands on this VM (delegating to the owning
/// <see cref="MainViewModel"/> via injected callbacks) so the rail context menu and the
/// dropdown rows — both rendered in popups, where <c>$parent</c> ancestor bindings are
/// unreliable — can bind to <c>{Binding RenameCommand}</c> against the item itself.
/// </summary>
public partial class TimelineBookmarkVm : ObservableObject
{
    public required string Id { get; init; }
    public required double TimeSeconds { get; init; }

    /// <summary>Initials of the RPO who created this bookmark; null when unknown (e.g. a legacy recording).</summary>
    public string? CreatorInitials { get; init; }

    /// <summary>Callsign of the aircraft a flag is about; null for a flag about none and for every other bookmark.</summary>
    public string? Callsign { get; init; }

    /// <summary>Why an AI controller gave that aircraft its last command by then; null when none had.</summary>
    public string? Reason { get; init; }

    public required Action<TimelineBookmarkVm> RenameRequested { private get; init; }
    public required Action<TimelineBookmarkVm> DeleteRequested { private get; init; }
    public required Func<TimelineBookmarkVm, Task> JumpRequested { private get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label))]
    [NotifyPropertyChangedFor(nameof(DisplayName))]
    [NotifyPropertyChangedFor(nameof(ListLabel))]
    [NotifyPropertyChangedFor(nameof(ToolTipText))]
    private string? _name;

    public string TimeText => TimeSpan.FromSeconds(TimeSeconds).ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture);

    /// <summary>What the bookmark says: the name, after the callsign for a flag about an aircraft; null when it has neither.</summary>
    public string? Label
    {
        get
        {
            string? name = string.IsNullOrWhiteSpace(Name) ? null : Name;
            if (string.IsNullOrWhiteSpace(Callsign))
            {
                return name;
            }

            return name is null ? Callsign : $"{Callsign}: {name}";
        }
    }

    public string DisplayName => Label ?? $"Bookmark {TimeText}";

    private string CreatorSuffix => string.IsNullOrWhiteSpace(CreatorInitials) ? string.Empty : $"  · {CreatorInitials}";

    /// <summary>
    /// Dropdown row text. Leads with <see cref="Id"/> so the id the <c>BM REN</c>/<c>BM DEL</c>/
    /// <c>BM GO</c> commands take is readable without running <c>BM LIST</c>.
    /// </summary>
    public string ListLabel => (Label is { } label ? $"{Id}  {TimeText}  {label}" : $"{Id}  {TimeText}") + CreatorSuffix;

    private string ReasonLine => string.IsNullOrWhiteSpace(Reason) ? string.Empty : $"\nWhy: {Reason}";

    /// <summary>The tooltip of this bookmark by itself.</summary>
    public string OwnToolTipText =>
        (string.IsNullOrWhiteSpace(CreatorInitials) ? $"{TimeText} — {DisplayName}" : $"{TimeText} — {DisplayName} (by {CreatorInitials})")
        + ReasonLine;

    /// <summary>The tooltips of every bookmark of this one's whole second, one after another; null when it is alone there.</summary>
    public string? SecondToolTipText { private get; set; }

    /// <summary>The tooltip of this bookmark's tick. Ticks of one second lie on top of each other, so each names them all.</summary>
    public string ToolTipText => SecondToolTipText ?? OwnToolTipText;

    [SuppressMessage(
        "Performance",
        "CA1822:Mark members as static",
        Justification = "Reached by name from an Avalonia XAML binding in MainWindow.axaml"
    )]
    public double MarkerHeight => 8;

    [SuppressMessage(
        "Performance",
        "CA1822:Mark members as static",
        Justification = "Reached by name from an Avalonia XAML binding in MainWindow.axaml"
    )]
    public double MarkerWidth => 3;

    [SuppressMessage(
        "Performance",
        "CA1822:Mark members as static",
        Justification = "Reached by name from an Avalonia XAML binding in MainWindow.axaml"
    )]
    public string FillBrushKey => ThemeKeys.Warning;

    [RelayCommand]
    private void Rename() => RenameRequested(this);

    [RelayCommand]
    private void Delete() => DeleteRequested(this);

    [RelayCommand]
    private async Task Jump() => await JumpRequested(this);
}
