namespace Yaat.Sim;

/// <summary>
/// Whether a flight plan's ICAO equipment marks the aircraft satcom-capable, which the ERAM data block shows as a <c>*</c> right of
/// line 1.
/// </summary>
public static class EramSatComm
{
    /// <summary>
    /// ICAO field-10a satcom codes: J5/J6/J7 (FANS 1/A CPDLC over INMARSAT/MTSAT/Iridium SATCOM) and
    /// M1/M2/M3 (ATC RTF SATVOICE over the same networks; AIM Appendix 4 TBL 4-2). J1-J4 are CPDLC over
    /// VDL/HFDL — not satcom.
    /// </summary>
    private static readonly string[] SatcomCodes = ["J5", "J6", "J7", "M1", "M2", "M3"];

    /// <summary>True when the field-10a part of <paramref name="icaoEquipmentCodes"/> holds a satcom code.</summary>
    public static bool IsEquipped(string icaoEquipmentCodes)
    {
        // Only the field-10a portion before the first '/' or whitespace counts: a pasted "10a/10b" string
        // must not match 10b codes, and Item-18 style text ("NAV/M1" = RNP 2, not satcom) must not match.
        int slash = icaoEquipmentCodes.AsSpan().IndexOfAny('/', ' ');
        string codes10a = (slash < 0) ? icaoEquipmentCodes : icaoEquipmentCodes[..slash];
        return SatcomCodes.Any(code => codes10a.Contains(code, StringComparison.OrdinalIgnoreCase));
    }
}
