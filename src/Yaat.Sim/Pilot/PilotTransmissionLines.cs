namespace Yaat.Sim.Pilot;

/// <summary>
/// The terminal forms of a garbled pilot transmission (<see cref="PilotTransmission.IsGarbled"/>), shared by every host:
/// the solo student heard only a blocked call, while the instructor and the RPO see the words marked as garbled. A host
/// with no student (BareHost) marks the pilot's own form (<see cref="PilotTransmission.Text"/>) with
/// <see cref="MarkGarbled"/>, as it shows the pilot's own form for a clean line.
/// </summary>
public static class PilotTransmissionLines
{
    /// <summary>The solo student's line for a garbled call: neither pilot was received, so it names no one's words.</summary>
    public const string BlockedStudentLine = "(blocked)";

    /// <summary><paramref name="text"/> marked as a line that went out garbled.</summary>
    public static string MarkGarbled(string text) => $"{text} (garbled)";

    /// <summary>
    /// The instructor's and RPO's line for a garbled <paramref name="transmission"/>: its instructor's form
    /// (<see cref="PilotTransmission.RpoText"/>, else <see cref="PilotTransmission.Text"/>) marked as garbled.
    /// </summary>
    public static string GarbledRpoLine(PilotTransmission transmission) => MarkGarbled(transmission.RpoText ?? transmission.Text);
}
