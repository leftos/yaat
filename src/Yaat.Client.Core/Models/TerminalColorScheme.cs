namespace Yaat.Client.Models;

/// <summary>
/// Operator-tunable foreground colors for each <see cref="TerminalEntryKind"/>, stored
/// as 6-digit hex strings. Defaults match the original hard-coded scheme: white for
/// commands, gray scale for system/response, lime green for SAY-class transmissions
/// and pilot speech, orange/red for warnings/errors, cyan for chat, blue for what an AI controller says.
/// </summary>
public sealed record TerminalColorScheme(
    string Command,
    string Response,
    string System,
    string Say,
    string PilotSpeech,
    string Warning,
    string Error,
    string Chat,
    string Tdls,
    string Strip,
    string ControllerSay,
    string Why
)
{
    public const string DefaultCommand = "#FFFFFF";
    public const string DefaultResponse = "#D3D3D3";
    public const string DefaultSystem = "#808080";
    public const string DefaultSay = "#32CD32";
    public const string DefaultPilotSpeech = "#32CD32";
    public const string DefaultWarning = "#FFA500";
    public const string DefaultError = "#FF0000";
    public const string DefaultChat = "#00FFFF";

    /// <summary>
    /// Default vTDLS color — bright amber, matching real-world ACARS terminals which display
    /// text on a dark amber/yellow phosphor. Distinct from Say/PilotSpeech (green) and Chat
    /// (cyan) so PDC traffic is visually identifiable in the room's terminal log at a glance.
    /// </summary>
    public const string DefaultTdls = "#FFB000";

    /// <summary>
    /// Default flight-strip color — a soft violet, distinct from the amber TDLS, green
    /// Say/PilotSpeech, and cyan Chat so routine strip traffic is identifiable at a glance
    /// (and stays visually grouped when the Strip channel is soloed).
    /// </summary>
    public const string DefaultStrip = "#C586C0";

    /// <summary>Default color of what an AI controller says: a blue, apart from the pilots' green.</summary>
    public const string DefaultControllerSay = "#60A5FA";

    /// <summary>Default color of an AI controller's reason: the app's subtle text color, dimmer than the command it is under.</summary>
    public const string DefaultWhy = "#9DA3AD";

    public static TerminalColorScheme Default { get; } =
        new(
            DefaultCommand,
            DefaultResponse,
            DefaultSystem,
            DefaultSay,
            DefaultPilotSpeech,
            DefaultWarning,
            DefaultError,
            DefaultChat,
            DefaultTdls,
            DefaultStrip,
            DefaultControllerSay,
            DefaultWhy
        );

    /// <summary>
    /// The default scheme for a light app theme: the same hues as <see cref="Default"/>, darkened to read on a white
    /// console.
    /// </summary>
    public static TerminalColorScheme LightDefault { get; } =
        new("#1B1C1E", "#3A3D42", "#6B7078", "#1E7B34", "#1E7B34", "#B05A00", "#C62828", "#007D88", "#8A6100", "#8E3B8A", "#1D5FD1", "#626770");

    /// <summary>
    /// The scheme to draw with in the given app theme. Dark returns this scheme unchanged. Light swaps each color still
    /// at its dark default (compared case-insensitively) for its light default, and keeps every color the operator
    /// customized.
    /// </summary>
    public TerminalColorScheme ForTheme(bool isDark)
    {
        if (isDark)
        {
            return this;
        }

        return new(
            Swap(Command, DefaultCommand, LightDefault.Command),
            Swap(Response, DefaultResponse, LightDefault.Response),
            Swap(System, DefaultSystem, LightDefault.System),
            Swap(Say, DefaultSay, LightDefault.Say),
            Swap(PilotSpeech, DefaultPilotSpeech, LightDefault.PilotSpeech),
            Swap(Warning, DefaultWarning, LightDefault.Warning),
            Swap(Error, DefaultError, LightDefault.Error),
            Swap(Chat, DefaultChat, LightDefault.Chat),
            Swap(Tdls, DefaultTdls, LightDefault.Tdls),
            Swap(Strip, DefaultStrip, LightDefault.Strip),
            Swap(ControllerSay, DefaultControllerSay, LightDefault.ControllerSay),
            Swap(Why, DefaultWhy, LightDefault.Why)
        );
    }

    private static string Swap(string current, string darkDefault, string lightDefault) =>
        string.Equals(current, darkDefault, StringComparison.OrdinalIgnoreCase) ? lightDefault : current;

    public string For(TerminalEntryKind kind) =>
        kind switch
        {
            TerminalEntryKind.Command => Command,
            TerminalEntryKind.Response => Response,
            TerminalEntryKind.System => System,
            TerminalEntryKind.Say => Say,
            TerminalEntryKind.PilotSpeech => PilotSpeech,
            TerminalEntryKind.Warning => Warning,
            TerminalEntryKind.Error => Error,
            TerminalEntryKind.Chat => Chat,
            TerminalEntryKind.Tdls => Tdls,
            TerminalEntryKind.Strip => Strip,
            TerminalEntryKind.ControllerSay => ControllerSay,
            TerminalEntryKind.Why => Why,
            _ => DefaultCommand,
        };
}
