using Avalonia.Controls;

namespace Yaat.Client.Views;

/// <summary>
/// The ARTCC a window reads its data for, and its selector (<c>ArtccSelector</c> in <c>ArtccSelectorPanel</c>), shown only
/// when the server permits the person more than one ARTCC.
/// </summary>
internal sealed class ArtccSelection
{
    // Counts the reads, so the answer for an ARTCC the user has since left is dropped.
    private int _reads;

    /// <param name="window">The window that holds the selector.</param>
    /// <param name="permitted">The ARTCCs the server permits, in the order offered; empty when it has not said.</param>
    /// <param name="last">The ARTCC picked last time, or null.</param>
    /// <param name="own">The person's own ARTCC.</param>
    public ArtccSelection(Window window, IReadOnlyList<string> permitted, string? last, string own)
    {
        ArtccId = Permitted(permitted, last) ?? Permitted(permitted, own) ?? (permitted.Count > 0 ? permitted[0] : own);
        ComboBox selector = window.FindControl<ComboBox>("ArtccSelector")!;
        selector.ItemsSource = permitted;
        selector.SelectedItem = ArtccId;
        window.FindControl<StackPanel>("ArtccSelectorPanel")!.IsVisible = permitted.Count > 1;
        selector.SelectionChanged += (_, _) => OnSelected(selector.SelectedItem as string);
    }

    /// <summary>Raised when the user picks another ARTCC, after <see cref="ArtccId"/> has changed.</summary>
    public event Action? Picked;

    /// <summary>
    /// The ARTCC picked: at first the last pick when it is permitted, else the own one, else the first permitted one; the
    /// own one when the server named none. In the permitted list's own spelling.
    /// </summary>
    public string ArtccId { get; private set; }

    /// <summary>Starts a read for <see cref="ArtccId"/>; any earlier one is no longer the latest.</summary>
    public int BeginRead() => ++_reads;

    /// <summary>Whether no read has begun since <paramref name="read"/>.</summary>
    public bool IsLatest(int read) => read == _reads;

    private void OnSelected(string? picked)
    {
        if ((picked is null) || (picked == ArtccId))
        {
            return;
        }

        ArtccId = picked;
        Picked?.Invoke();
    }

    private static string? Permitted(IReadOnlyList<string> permitted, string? artccId) =>
        permitted.FirstOrDefault(p => string.Equals(p, artccId, StringComparison.OrdinalIgnoreCase));
}
