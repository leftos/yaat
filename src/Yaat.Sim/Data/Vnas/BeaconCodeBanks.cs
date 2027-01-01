using System.Text.Json.Serialization;

namespace Yaat.Sim.Data.Vnas;

public class BeaconCodeBankConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("type")]
    public string Type { get; set; } = "";

    [JsonPropertyName("start")]
    public int Start { get; set; }

    [JsonPropertyName("end")]
    public int End { get; set; }
}

/// <summary>One ERAM beacon code bank (vNAS <c>eramConfiguration.beaconCodeBanks</c>).</summary>
public class EramBeaconCodeBankConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    /// <summary>"Internal" (a flight that stays in the ARTCC) or "External".</summary>
    [JsonPropertyName("category")]
    public string Category { get; set; } = "";

    /// <summary>"Primary", "Secondary" or "Tertiary".</summary>
    [JsonPropertyName("priority")]
    public string Priority { get; set; } = "";

    [JsonPropertyName("subset")]
    public int Subset { get; set; }

    /// <summary>First code of the bank; the decimal digits stand for octal ones.</summary>
    [JsonPropertyName("start")]
    public int Start { get; set; }

    [JsonPropertyName("end")]
    public int End { get; set; }
}
