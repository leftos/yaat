using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Yaat.SpeechSandbox;

/// <summary>The sandbox's window: the speech synthesis view.</summary>
public partial class MainWindow : Window
{
    public MainWindow() => AvaloniaXamlLoader.Load(this);
}
