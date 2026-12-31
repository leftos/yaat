using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Yaat.Client.Views;

/// <summary>
/// Modal prompt that captures a layout name from the user. The list of
/// existing layout names is passed in so the dialog can warn about a taken name
/// before the user clicks Save: a save overwrites it, a rename is refused.
/// </summary>
public partial class SaveLayoutDialog : Window
{
    private readonly HashSet<string> _existingNames;
    private readonly bool _renames;

    /// <summary>Set to the entered name on Save; null on Cancel.</summary>
    public string? LayoutName { get; private set; }

    public SaveLayoutDialog()
        : this([], null, false) { }

    public SaveLayoutDialog(IEnumerable<string> existingNames, string? initialName, bool renames)
    {
        InitializeComponent();
        AutomationGate.ApplyShowActivated(this);
        _renames = renames;
        _existingNames = new HashSet<string>(existingNames, StringComparer.OrdinalIgnoreCase);

        TextBox? nameBox = this.FindControl<TextBox>("NameTextBox");
        Button? okBtn = this.FindControl<Button>("OkButton");
        Button? cancelBtn = this.FindControl<Button>("CancelButton");
        TextBlock? status = this.FindControl<TextBlock>("StatusText");

        if (nameBox is not null)
        {
            nameBox.Text = initialName ?? "";
            nameBox.SelectAll();
            nameBox.TextChanged += (_, _) => UpdateStatus(nameBox.Text, status);
            Opened += (_, _) => nameBox.Focus();
        }

        okBtn?.Click += OnOkClick;

        cancelBtn?.Click += OnCancelClick;
    }

    private void UpdateStatus(string? text, TextBlock? status)
    {
        if (status is null)
        {
            return;
        }
        string trimmed = (text ?? "").Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            status.IsVisible = false;
            return;
        }
        if (_existingNames.Contains(trimmed))
        {
            string consequence = _renames ? "already exists. Choose another name." : "already exists — saving will overwrite it.";
            status.Text = $"A layout named \"{trimmed}\" {consequence}";
            status.IsVisible = true;
        }
        else
        {
            status.IsVisible = false;
        }
    }

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        TextBox? nameBox = this.FindControl<TextBox>("NameTextBox");
        string entered = (nameBox?.Text ?? "").Trim();
        if (string.IsNullOrEmpty(entered))
        {
            return;
        }
        LayoutName = entered;
        Close();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        LayoutName = null;
        Close();
    }
}
