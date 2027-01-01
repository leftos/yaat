using System.Text.Json;
using System.Text.Json.Serialization;

namespace Yaat.Sim.Data.Vnas;

public class ArtccConfigRoot
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("lastUpdatedAt")]
    public string LastUpdatedAt { get; set; } = "";

    [JsonPropertyName("facility")]
    public FacilityConfig Facility { get; set; } = null!;

    [JsonPropertyName("videoMaps")]
    public List<VideoMapConfig> VideoMaps { get; set; } = [];

    /// <summary>
    /// The ARTCC's visibility centres (vNAS <c>visibilityCenters</c>); CRC's ERAM display centres on their average when its
    /// settings name no centre. Empty when the config lists none.
    /// </summary>
    [JsonPropertyName("visibilityCenters")]
    public List<GeoPointConfig> VisibilityCenters { get; set; } = [];

    /// <summary>
    /// The ERAM letter of each neighbouring center, keyed by ARTCC id (ZLA → "L"): the letter a controller types ahead
    /// of a sector number to hand a track to that center (<c>L25</c>). Not part of the vNAS config: each center's letter
    /// is its own <see cref="EramFacilityConfig.NasId"/>, so the server reads it from the neighbours named in
    /// <see cref="FacilityConfig.NeighboringFacilityIds"/> when it loads this config. Serialized with the config, so a
    /// recording or bug bundle replays the same handoff codes.
    /// </summary>
    [JsonPropertyName("neighborCenterNasIds")]
    public Dictionary<string, string> NeighborCenterNasIds { get; set; } = [];
}

public class FacilityConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("type")]
    public string Type { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("positions")]
    public List<PositionConfig> Positions { get; set; } = [];

    [JsonPropertyName("childFacilities")]
    public List<FacilityConfig> ChildFacilities { get; set; } = [];

    [JsonPropertyName("eramConfiguration")]
    public EramFacilityConfig? EramConfiguration { get; set; }

    [JsonPropertyName("starsConfiguration")]
    public StarsConfig? StarsConfiguration { get; set; }

    [JsonPropertyName("towerCabConfiguration")]
    public TowerCabConfig? TowerCabConfiguration { get; set; }

    [JsonPropertyName("asdexConfiguration")]
    public AsdexConfig? AsdexConfiguration { get; set; }

    [JsonPropertyName("saidConfiguration")]
    public SaidConfig? SaidConfiguration { get; set; }

    [JsonPropertyName("flightStripsConfiguration")]
    public FlightStripsConfig? FlightStripsConfiguration { get; set; }

    [JsonPropertyName("tdlsConfiguration")]
    public TdlsConfig? TdlsConfiguration { get; set; }

    /// <summary>The ids of the facilities adjoining this one (ZOA: BFL, JCF, SBA, ZLA, ZLC, ZSE); centers among them.</summary>
    [JsonPropertyName("neighboringFacilityIds")]
    public List<string> NeighboringFacilityIds { get; set; } = [];
}

public class PositionConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("starred")]
    public bool Starred { get; set; }

    [JsonPropertyName("radioName")]
    public string RadioName { get; set; } = "";

    [JsonPropertyName("callsign")]
    public string Callsign { get; set; } = "";

    [JsonPropertyName("frequency")]
    public long Frequency { get; set; }

    [JsonPropertyName("eramConfiguration")]
    public EramPositionConfig? EramConfiguration { get; set; }

    [JsonPropertyName("starsConfiguration")]
    public StarsPositionConfig? StarsConfiguration { get; set; }
}

public class EramPositionConfig
{
    [JsonPropertyName("sectorId")]
    public string SectorId { get; set; } = "";
}

/// <summary>
/// Facility-level ERAM configuration (distinct from the position-level <see cref="EramPositionConfig"/>).
/// Models the neighboring-STARS handoff prefix table — it maps each adjacent terminal facility to the
/// single character an ERAM controller types ahead of a TCP code when handing off (e.g. NCT → "Q", so the
/// Boulder position 2B is reached as "Q2B") — plus the conflict-alert floor and single-sensor (ASR) radar
/// sites used to resolve radar-target symbols.
/// </summary>
public class EramFacilityConfig
{
    /// <summary>The center's one-letter ERAM identifier (ZOA "O", ZLA "L"), which another center types ahead of a sector number.</summary>
    [JsonPropertyName("nasId")]
    public string? NasId { get; set; }

    [JsonPropertyName("neighboringStarsConfigurations")]
    public List<NeighboringStarsConfig> NeighboringStarsConfigurations { get; set; } = [];

    /// <summary>
    /// MSL altitude (feet) at or above which an uncorrelated Mode-C beacon renders as a Mode C Intruder
    /// rather than an Uncorrelated Beacon / Code 1200 Beacon (docs/crc/eram.md Table 1). vNAS
    /// EramConfiguration.ConflictAlertFloor; a high-altitude center typically ships 0.
    /// </summary>
    [JsonPropertyName("conflictAlertFloor")]
    public int ConflictAlertFloor { get; set; }

    /// <summary>
    /// Single-sensor (ASR) radar sites. A correlated target within a site's range and at or below its
    /// ceiling is eligible for reduced (3 nm) separation and renders the Reduced Separation symbol
    /// (7110.65 §5-5-4). Empty at facilities with no single-sensor coverage (e.g. a center).
    /// </summary>
    [JsonPropertyName("asrSites")]
    public List<EramAsrSite> AsrSites { get; set; } = [];

    /// <summary>
    /// The facility's ERAM GeoMaps (vNAS &lt;c&gt;eramConfiguration.geoMaps&lt;/c&gt;): each a named set of video maps with the menus
    /// a centre display shows for it. Empty for a facility that defines none.
    /// </summary>
    [JsonPropertyName("geoMaps")]
    public List<EramGeoMapConfig> GeoMaps { get; set; } = [];

    /// <summary>The items of the ERAM position relief check list (vNAS <c>positionReliefChecklist</c>), in order; empty when absent.</summary>
    [JsonPropertyName("positionReliefChecklist")]
    public List<string> PositionReliefChecklist { get; set; } = [];

    /// <summary>The items of the ERAM emergency check list (vNAS <c>emergencyChecklist</c>), in order; empty when absent.</summary>
    [JsonPropertyName("emergencyChecklist")]
    public List<string> EmergencyChecklist { get; set; } = [];

    /// <summary>
    /// The single character an ERAM data block shows for an airport (vNAS <c>airportSingleChars</c>); CRC matches an entry's
    /// airport id on the airport's FAA or ICAO id.
    /// </summary>
    [JsonPropertyName("airportSingleChars")]
    public List<EramAirportSingleChar> AirportSingleChars { get; set; } = [];

    /// <summary>The center's beacon code banks; empty when the config lists none.</summary>
    [JsonPropertyName("beaconCodeBanks")]
    public List<EramBeaconCodeBankConfig> BeaconCodeBanks { get; set; } = [];

    /// <summary>The airports whose arrivals take an Internal beacon code; empty when the config lists none.</summary>
    [JsonPropertyName("internalAirports")]
    public List<string> InternalAirports { get; set; } = [];
}

/// <summary>A latitude and longitude in a vNAS config (vNAS <c>GeoPoint</c>).</summary>
public sealed class GeoPointConfig
{
    /// <summary>Latitude in degrees.</summary>
    [JsonPropertyName("lat")]
    public double Lat { get; set; }

    /// <summary>Longitude in degrees.</summary>
    [JsonPropertyName("lon")]
    public double Lon { get; set; }
}

/// <summary>One airport's ERAM single character (vNAS <c>AirportSingleChar</c>).</summary>
public sealed class EramAirportSingleChar
{
    /// <summary>The entry's id.</summary>
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    /// <summary>The airport, by its FAA or ICAO id.</summary>
    [JsonPropertyName("airportId")]
    public string AirportId { get; set; } = "";

    /// <summary>The one character the data block shows for the airport.</summary>
    [JsonPropertyName("airportChar")]
    public string AirportChar { get; set; } = "";
}

/// <summary>
/// One ERAM GeoMap (vNAS &lt;c&gt;GeoMap&lt;/c&gt;): the video maps an ERAM display draws together, the two label lines of its GEOMAP
/// button, its filter-button menu and the labels of its brightness control groups (BCGs), both menus in button order.
/// </summary>
public sealed record EramGeoMapConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("labelLine1")]
    public string LabelLine1 { get; set; } = "";

    [JsonPropertyName("labelLine2")]
    public string LabelLine2 { get; set; } = "";

    /// <summary>The filter buttons in menu order; filter n is entry n - 1, and a blank label is an unused button.</summary>
    [JsonPropertyName("filterMenu")]
    public List<EramGeoMapFilterConfig> FilterMenu { get; set; } = [];

    /// <summary>The BCG labels in menu order; BCG n is entry n - 1, and a blank label is an unused group.</summary>
    [JsonPropertyName("bcgMenu")]
    public List<string> BcgMenu { get; set; } = [];

    /// <summary>The ids of the ARTCC's video maps (&lt;see cref="ArtccConfigRoot.VideoMaps"/&gt;) this GeoMap draws.</summary>
    [JsonPropertyName("videoMapIds")]
    public List<string> VideoMapIds { get; set; } = [];
}

/// <summary>One filter button of an &lt;see cref="EramGeoMapConfig"/&gt;: its id and its two label lines.</summary>
public sealed record EramGeoMapFilterConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("labelLine1")]
    public string LabelLine1 { get; set; } = "";

    [JsonPropertyName("labelLine2")]
    public string LabelLine2 { get; set; } = "";
}

/// <summary>
/// A single-sensor (ASR) radar site (vNAS <c>AsrSite</c>). Correlated targets within <see cref="Range"/>
/// nautical miles and at or below <see cref="Ceiling"/> feet MSL are eligible for reduced separation.
/// </summary>
public class EramAsrSite
{
    /// <summary>The site's three-letter radar identifier (vNAS <c>AsrSite.AsrId</c>), ERAM field 13.</summary>
    [JsonPropertyName("asrId")]
    public string AsrId { get; set; } = "";

    [JsonPropertyName("location")]
    public EramAsrLocation Location { get; set; } = new();

    /// <summary>Antenna range in nautical miles (vNAS default 60).</summary>
    [JsonPropertyName("range")]
    public int Range { get; set; } = 60;

    /// <summary>Coverage ceiling in feet MSL (vNAS default FL230).</summary>
    [JsonPropertyName("ceiling")]
    public int Ceiling { get; set; } = 23000;
}

public class EramAsrLocation
{
    [JsonPropertyName("lat")]
    public double Lat { get; set; }

    [JsonPropertyName("lon")]
    public double Lon { get; set; }
}

public class NeighboringStarsConfig
{
    /// <summary>The entry's id.</summary>
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("facilityId")]
    public string FacilityId { get; set; } = "";

    /// <summary>The facility's three-character STARS id (NCT "QQQ"), Field E's whole token in the default format.</summary>
    [JsonPropertyName("starsId")]
    public string StarsId { get; set; } = "";

    /// <summary>The facility's two-character STARS id, used by the two-letter Field E formats; null when the config has none.</summary>
    [JsonPropertyName("twoCharacterStarsId")]
    public string? TwoCharacterStarsId { get; set; }

    /// <summary>How ERAM Field E names a sector of this facility (vNAS <c>FieldEFormat</c>).</summary>
    [JsonPropertyName("fieldEFormat")]
    [JsonConverter(typeof(JsonStringEnumConverter<EramFieldEFormat>))]
    public EramFieldEFormat FieldEFormat { get; set; }

    /// <summary>Single character the ERAM controller types as the handoff prefix for this facility (e.g. "Q").</summary>
    [JsonPropertyName("singleCharacterStarsId")]
    public string SingleCharacterStarsId { get; set; } = "";

    /// <summary>Optional Field-E display letter that overrides <see cref="SingleCharacterStarsId"/> when present.</summary>
    [JsonPropertyName("fieldELetter")]
    public string? FieldELetter { get; set; }
}

/// <summary>
/// How ERAM Field E names a sector of a neighbouring STARS facility (vNAS <c>FieldEFormat</c>), with L the Field E letter
/// (<see cref="NeighboringStarsConfig.FieldELetter"/>, else <see cref="NeighboringStarsConfig.SingleCharacterStarsId"/>).
/// </summary>
public enum EramFieldEFormat
{
    /// <summary>The three-character STARS id alone.</summary>
    FullStarsIdOnly,

    /// <summary>L, the subset and the sector.</summary>
    OneLetterAndSubset,

    /// <summary>The two-character STARS id and the sector.</summary>
    TwoLetters,

    /// <summary>The two-character STARS id, the subset and the sector.</summary>
    TwoLettersAndSubset,

    /// <summary>L and the three-character STARS id.</summary>
    OneLetterAndStarsIdOnly,
}

public class StarsPositionConfig
{
    [JsonPropertyName("areaId")]
    public string AreaId { get; set; } = "";

    [JsonPropertyName("colorSet")]
    public string ColorSet { get; set; } = "Tcw";

    [JsonPropertyName("tcpId")]
    public string TcpId { get; set; } = "";
}

public class StarsConfig
{
    [JsonPropertyName("automaticConsolidation")]
    public bool AutomaticConsolidation { get; set; }

    [JsonPropertyName("tcps")]
    public List<TcpConfig> Tcps { get; set; } = [];

    [JsonPropertyName("lists")]
    public List<StarsListConfig> Lists { get; set; } = [];

    [JsonPropertyName("areas")]
    public List<StarsAreaConfig> Areas { get; set; } = [];

    [JsonPropertyName("videoMapIds")]
    public List<string> VideoMapIds { get; set; } = [];

    [JsonPropertyName("mapGroups")]
    public List<StarsMapGroupConfig> MapGroups { get; set; } = [];

    [JsonPropertyName("atpaVolumes")]
    public List<AtpaVolumeConfig> AtpaVolumes { get; set; } = [];

    [JsonPropertyName("beaconCodeBanks")]
    public List<BeaconCodeBankConfig> BeaconCodeBanks { get; set; } = [];

    [JsonPropertyName("internalAirports")]
    public List<string> InternalAirports { get; set; } = [];

    [JsonPropertyName("primaryScratchpadRules")]
    public List<ScratchpadRuleConfig> PrimaryScratchpadRules { get; set; } = [];

    [JsonPropertyName("secondaryScratchpadRules")]
    public List<ScratchpadRuleConfig> SecondaryScratchpadRules { get; set; } = [];

    [JsonPropertyName("allow4CharacterScratchpad")]
    public bool Allow4CharacterScratchpad { get; set; }

    [JsonPropertyName("starsHandoffIds")]
    public List<StarsHandoffIdConfig> StarsHandoffIds { get; set; } = [];

    [JsonPropertyName("configurationPlans")]
    public List<StarsConfigurationPlanConfig> ConfigurationPlans { get; set; } = [];

    [JsonPropertyName("terminalSectors")]
    public List<string> TerminalSectors { get; set; } = [];

    [JsonPropertyName("impliedCompoundCommands")]
    public List<ImpliedCompoundCommandConfig> ImpliedCompoundCommands { get; set; } = [];

    [JsonPropertyName("rnavPatterns")]
    public List<string> RnavPatterns { get; set; } = [];

    [JsonPropertyName("rpcs")]
    public List<RpcConfig> Rpcs { get; set; } = [];

    [JsonPropertyName("recatEnabled")]
    public bool RecatEnabled { get; set; }
}

public class StarsMapGroupConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("mapIds")]
    public List<int?> MapIds { get; set; } = [];

    [JsonPropertyName("tcps")]
    public List<string> Tcps { get; set; } = [];
}

public class StarsListConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("coordinationChannel")]
    public CoordinationChannelConfig? CoordinationChannel { get; set; }

    [JsonPropertyName("showTitle")]
    public string ShowTitle { get; set; } = "DisplayIfEntries";

    [JsonPropertyName("numberOfEntries")]
    public int NumberOfEntries { get; set; }

    [JsonPropertyName("persistentEntries")]
    public bool PersistentEntries { get; set; }

    [JsonPropertyName("showMore")]
    public bool ShowMore { get; set; }

    [JsonPropertyName("showLineNumbers")]
    public bool ShowLineNumbers { get; set; }

    [JsonPropertyName("sortField")]
    public string SortField { get; set; } = "";

    [JsonPropertyName("sortIsAscending")]
    public bool SortIsAscending { get; set; } = true;

    [JsonPropertyName("secondarySortField")]
    public string? SecondarySortField { get; set; }

    [JsonPropertyName("secondarySortIsAscending")]
    public bool? SecondarySortIsAscending { get; set; }
}

public class CoordinationChannelConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("flightType")]
    public string FlightType { get; set; } = "";

    [JsonPropertyName("sendingTcpIds")]
    public List<string> SendingTcpIds { get; set; } = [];

    [JsonPropertyName("receivers")]
    public List<CoordinationReceiverConfig> Receivers { get; set; } = [];
}

public class CoordinationReceiverConfig
{
    [JsonPropertyName("key")]
    public string Key { get; set; } = "";

    [JsonPropertyName("receivingTcpId")]
    public string ReceivingTcpId { get; set; } = "";

    [JsonPropertyName("autoAcknowledge")]
    public bool AutoAcknowledge { get; set; }
}

public class TcpConfig
{
    [JsonPropertyName("subset")]
    public int Subset { get; set; }

    [JsonPropertyName("sectorId")]
    public string SectorId { get; set; } = "";

    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("parentTcpId")]
    public string? ParentTcpId { get; set; }

    [JsonPropertyName("terminalSector")]
    public string? TerminalSector { get; set; }
}

public class TowerCabConfig
{
    [JsonPropertyName("videoMapId")]
    public string? VideoMapId { get; set; }

    [JsonPropertyName("aircraftVisibilityCeiling")]
    public double AircraftVisibilityCeiling { get; set; } = 6000;

    [JsonPropertyName("towerLocation")]
    public TowerLocationConfig? TowerLocation { get; set; }
}

public class TowerLocationConfig
{
    [JsonPropertyName("lat")]
    public double Lat { get; set; }

    [JsonPropertyName("lon")]
    public double Lon { get; set; }
}

public class AsdexConfig
{
    [JsonPropertyName("targetVisibilityRange")]
    public double TargetVisibilityRange { get; set; } = 15;

    [JsonPropertyName("targetVisibilityCeiling")]
    public double TargetVisibilityCeiling { get; set; } = 1500;

    [JsonPropertyName("videoMapId")]
    public string? VideoMapId { get; set; }

    [JsonPropertyName("defaultRotation")]
    public int DefaultRotation { get; set; }

    [JsonPropertyName("defaultZoomRange")]
    public int DefaultZoomRange { get; set; }

    [JsonPropertyName("fixRules")]
    public List<AsdexFixRuleConfig> FixRules { get; set; } = [];

    [JsonPropertyName("useDestinationIdAsFix")]
    public bool UseDestinationIdAsFix { get; set; }

    [JsonPropertyName("runwayConfigurations")]
    public List<AsdexRunwayConfigurationConfig> RunwayConfigurations { get; set; } = [];

    [JsonPropertyName("positions")]
    public List<AsdexPositionConfig> Positions { get; set; } = [];

    [JsonPropertyName("defaultPositionId")]
    public string? DefaultPositionId { get; set; }

    [JsonPropertyName("towerLocation")]
    public TowerLocationConfig? TowerLocation { get; set; }
}

/// <summary>
/// SAAB SAID surface-awareness display config. Unlike <see cref="AsdexConfig"/> (flat), the
/// vNAS schema nests the vendor-specific block under a vendor key — only <c>Saab</c> is
/// implemented in CRC 2.17, so <see cref="SaabConfiguration"/> is the only populated branch.
/// </summary>
public class SaidConfig
{
    [JsonPropertyName("vendor")]
    [JsonConverter(typeof(JsonStringEnumConverter<SaidVendor>))]
    public SaidVendor Vendor { get; set; }

    [JsonPropertyName("saabConfiguration")]
    public SaabSaidConfig? SaabConfiguration { get; set; }
}

public enum SaidVendor
{
    UAvionix,
    Saab,
    Indra,
}

/// <summary>
/// Saab-vendor SAID parameters. SAID carries no <c>targetVisibilityRange</c>/<c>targetVisibilityCeiling</c>
/// (unlike ASDE-X) — surface visibility falls back to the ASDE-X defaults (15 nm / 1500 ft).
/// </summary>
public class SaabSaidConfig
{
    [JsonPropertyName("videoMapId")]
    public string? VideoMapId { get; set; }

    [JsonPropertyName("defaultRotation")]
    public int DefaultRotation { get; set; }

    [JsonPropertyName("defaultZoomRange")]
    public int DefaultZoomRange { get; set; }

    [JsonPropertyName("fixRules")]
    public List<AsdexFixRuleConfig> FixRules { get; set; } = [];

    [JsonPropertyName("useDestinationIdAsFix")]
    public bool UseDestinationIdAsFix { get; set; }

    [JsonPropertyName("towerLocation")]
    public TowerLocationConfig? TowerLocation { get; set; }
}

public class StarsAreaConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("visibilityCenter")]
    public TowerLocationConfig? VisibilityCenter { get; set; }

    [JsonPropertyName("surveillanceRange")]
    public double SurveillanceRange { get; set; } = 150;

    [JsonPropertyName("underlyingAirports")]
    public List<string> UnderlyingAirports { get; set; } = [];

    [JsonPropertyName("videoMapIds")]
    public List<string> VideoMapIds { get; set; } = [];

    [JsonPropertyName("ssaAirports")]
    public List<string> SsaAirports { get; set; } = [];

    [JsonPropertyName("towerListConfigurations")]
    public List<TowerListConfig> TowerListConfigurations { get; set; } = [];

    [JsonPropertyName("ldbBeaconCodesInhibited")]
    public bool LdbBeaconCodesInhibited { get; set; }

    [JsonPropertyName("pdbGroundSpeedInhibited")]
    public bool PdbGroundSpeedInhibited { get; set; }

    [JsonPropertyName("displayRequestedAltInFdb")]
    public bool DisplayRequestedAltInFdb { get; set; }

    [JsonPropertyName("useVfrPositionSymbol")]
    public bool UseVfrPositionSymbol { get; set; }

    [JsonPropertyName("showDestinationDepartures")]
    public bool ShowDestinationDepartures { get; set; }

    [JsonPropertyName("showDestinationSatelliteArrivals")]
    public bool ShowDestinationSatelliteArrivals { get; set; }

    [JsonPropertyName("showDestinationPrimaryArrivals")]
    public bool ShowDestinationPrimaryArrivals { get; set; }

    [JsonPropertyName("recatEnabled")]
    public bool RecatEnabled { get; set; }
}

public class VideoMapConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("shortName")]
    public string ShortName { get; set; } = "";

    [JsonPropertyName("tags")]
    public List<string> Tags { get; set; } = [];

    [JsonPropertyName("sourceFileName")]
    public string SourceFileName { get; set; } = "";

    [JsonPropertyName("starsBrightnessCategory")]
    public string StarsBrightnessCategory { get; set; } = "A";

    [JsonPropertyName("starsId")]
    public int StarsId { get; set; }

    [JsonPropertyName("starsAlwaysVisible")]
    public bool StarsAlwaysVisible { get; set; }

    [JsonPropertyName("tdmOnly")]
    public bool TdmOnly { get; set; }
}

public class AtpaVolumeConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("airportId")]
    public string AirportId { get; set; } = "";

    [JsonPropertyName("volumeId")]
    public string VolumeId { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("runwayThreshold")]
    public TowerLocationConfig RunwayThreshold { get; set; } = new();

    [JsonPropertyName("ceiling")]
    public int Ceiling { get; set; }

    [JsonPropertyName("floor")]
    public int Floor { get; set; }

    [JsonPropertyName("magneticHeading")]
    public int MagneticHeading { get; set; }

    [JsonPropertyName("maximumHeadingDeviation")]
    public int MaximumHeadingDeviation { get; set; }

    [JsonPropertyName("length")]
    public double Length { get; set; }

    [JsonPropertyName("widthLeft")]
    public double WidthLeft { get; set; }

    [JsonPropertyName("widthRight")]
    public double WidthRight { get; set; }

    [JsonPropertyName("twoPointFiveApproachEnabled")]
    public bool TwoPointFiveApproachEnabled { get; set; }

    /// <summary>
    /// Distance from the threshold (nm) within which the reduced 2.5 NM final separation applies when
    /// <see cref="TwoPointFiveApproachEnabled"/> is set (vNAS "Reduced Separation Final Approach Distance",
    /// typically 10). Outside this distance the radar floor reverts to 3.0 NM. Absent in older configs,
    /// where it defaults to 0 so reduced separation does not apply.
    /// </summary>
    [JsonPropertyName("twoPointFiveApproachDistance")]
    public double TwoPointFiveApproachDistance { get; set; }

    [JsonPropertyName("scratchpads")]
    public List<AtpaScratchpadConfig> Scratchpads { get; set; } = [];

    [JsonPropertyName("tcps")]
    public List<AtpaVolumeTcpConfig> Tcps { get; set; } = [];

    [JsonPropertyName("excludedTcpIds")]
    public List<string> ExcludedTcpIds { get; set; } = [];

    [JsonPropertyName("leaderDirections")]
    public List<string> LeaderDirections { get; set; } = [];
}

public class AtpaVolumeTcpConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("tcpId")]
    public string TcpId { get; set; } = "";

    [JsonPropertyName("coneType")]
    public string ConeType { get; set; } = "";
}

public class AtpaScratchpadConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("entry")]
    public string Entry { get; set; } = "";

    /// <summary>"One" or "Two" — which scratchpad slot this applies to.</summary>
    [JsonPropertyName("scratchPadNumber")]
    public string ScratchPadNumber { get; set; } = "";

    /// <summary>"Exclude" (remove from sequence) or "Ineligible" (not eligible for ATPA).</summary>
    [JsonPropertyName("type")]
    public string Type { get; set; } = "";
}

public class ScratchpadRuleConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("airportIds")]
    public List<string> AirportIds { get; set; } = [];

    [JsonPropertyName("searchPattern")]
    public string SearchPattern { get; set; } = "";

    [JsonPropertyName("minAltitude")]
    public int? MinAltitude { get; set; }

    [JsonPropertyName("maxAltitude")]
    public int? MaxAltitude { get; set; }

    [JsonPropertyName("template")]
    public string Template { get; set; } = "";
}

public class StarsHandoffIdConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("facilityId")]
    public string FacilityId { get; set; } = "";

    [JsonPropertyName("handoffNumber")]
    public int HandoffNumber { get; set; }
}

public class StarsConfigurationPlanConfig
{
    [JsonPropertyName("key")]
    public string Key { get; set; } = "";

    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";
}

public class ImpliedCompoundCommandConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";
}

public class TowerListConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("airportId")]
    public string AirportId { get; set; } = "";

    [JsonPropertyName("range")]
    public double Range { get; set; }
}

public class AsdexFixRuleConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("searchPattern")]
    public string SearchPattern { get; set; } = "";

    [JsonPropertyName("fixId")]
    public string FixId { get; set; } = "";
}

public class AsdexPositionConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("runwayIds")]
    public List<string> RunwayIds { get; set; } = [];
}

public class AsdexRunwayConfigurationConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("arrivalRunwayIds")]
    public List<string> ArrivalRunwayIds { get; set; } = [];

    [JsonPropertyName("departureRunwayIds")]
    public List<string> DepartureRunwayIds { get; set; } = [];

    [JsonPropertyName("holdShortRunwayPairs")]
    public List<JsonElement> HoldShortRunwayPairs { get; set; } = [];
}

public class RpcConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("index")]
    public int Index { get; set; }

    [JsonPropertyName("airportId")]
    public string AirportId { get; set; } = "";

    [JsonPropertyName("positionSymbolTie")]
    public string PositionSymbolTie { get; set; } = "";

    [JsonPropertyName("positionSymbolStagger")]
    public string PositionSymbolStagger { get; set; } = "";

    [JsonPropertyName("masterRunway")]
    public RpcRunwayConfig? MasterRunway { get; set; }

    [JsonPropertyName("slaveRunway")]
    public RpcRunwayConfig? SlaveRunway { get; set; }
}

public class RpcRunwayConfig
{
    [JsonPropertyName("runwayId")]
    public string RunwayId { get; set; } = "";

    [JsonPropertyName("headingTolerance")]
    public double HeadingTolerance { get; set; }

    [JsonPropertyName("nearSideHalfWidth")]
    public double NearSideHalfWidth { get; set; }

    [JsonPropertyName("farSideHalfWidth")]
    public double FarSideHalfWidth { get; set; }

    [JsonPropertyName("nearSideDistance")]
    public double NearSideDistance { get; set; }

    [JsonPropertyName("regionLength")]
    public double RegionLength { get; set; }

    [JsonPropertyName("targetReferencePoint")]
    public TowerLocationConfig? TargetReferencePoint { get; set; }

    [JsonPropertyName("targetReferenceLineHeading")]
    public double TargetReferenceLineHeading { get; set; }

    [JsonPropertyName("targetReferenceLineLength")]
    public double TargetReferenceLineLength { get; set; }

    [JsonPropertyName("targetReferencePointAltitude")]
    public double TargetReferencePointAltitude { get; set; }

    [JsonPropertyName("imageReferencePoint")]
    public TowerLocationConfig? ImageReferencePoint { get; set; }

    [JsonPropertyName("imageReferenceLineHeading")]
    public double ImageReferenceLineHeading { get; set; }

    [JsonPropertyName("imageReferenceLineLength")]
    public double ImageReferenceLineLength { get; set; }

    [JsonPropertyName("tieModeOffset")]
    public double TieModeOffset { get; set; }

    [JsonPropertyName("descentPointDistance")]
    public double DescentPointDistance { get; set; }

    [JsonPropertyName("descentPointAltitude")]
    public double DescentPointAltitude { get; set; }

    [JsonPropertyName("abovePathTolerance")]
    public double AbovePathTolerance { get; set; }

    [JsonPropertyName("belowPathTolerance")]
    public double BelowPathTolerance { get; set; }

    [JsonPropertyName("defaultLeaderDirection")]
    public string DefaultLeaderDirection { get; set; } = "";

    [JsonPropertyName("scratchpadPatterns")]
    public List<string> ScratchpadPatterns { get; set; } = [];

    [JsonPropertyName("secondaryScratchpadPatterns")]
    public List<string> SecondaryScratchpadPatterns { get; set; } = [];
}

public class FlightStripsConfig
{
    [JsonPropertyName("stripBays")]
    public List<StripBayConfig> StripBays { get; set; } = [];

    [JsonPropertyName("externalBays")]
    public List<ExternalStripBayConfig> ExternalBays { get; set; } = [];

    /// <summary>
    /// Whether strip col 3 row 1 packs the destination airport next to the
    /// departure ("KOAK KLAX"). Tower ATCTs typically enable this; Center
    /// positions leave it off. Mapped from the "displayDestinationAirportIds"
    /// key on the facility's flightStripConfiguration in the ARTCC JSON.
    /// </summary>
    [JsonPropertyName("displayDestinationAirportIds")]
    public bool DisplayDestinationAirportIds { get; set; }

    [JsonPropertyName("displayBarcodes")]
    public bool DisplayBarcodes { get; set; } = true;

    [JsonPropertyName("enableArrivalStrips")]
    public bool EnableArrivalStrips { get; set; }

    [JsonPropertyName("enableSeparateArrDepPrinters")]
    public bool EnableSeparateArrDepPrinters { get; set; }

    [JsonPropertyName("lockSeparators")]
    public bool LockSeparators { get; set; }
}

public class StripBayConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("numberOfRacks")]
    public int NumberOfRacks { get; set; } = 3;
}

public class ExternalStripBayConfig
{
    [JsonPropertyName("facilityId")]
    public string FacilityId { get; set; } = "";

    [JsonPropertyName("bayId")]
    public string BayId { get; set; } = "";
}

public class TdlsConfig
{
    /// <summary>
    /// True when the facility splits its SIDs across <see cref="OpConfigs"/> instead of listing
    /// them in <see cref="Sids"/>. When set, <see cref="Sids"/> is empty on the wire — read the
    /// SID list through <see cref="ResolveSids"/>, never off <see cref="Sids"/> directly.
    /// </summary>
    [JsonPropertyName("dclOpConfigsEnabled")]
    public bool DclOpConfigsEnabled { get; set; }

    /// <summary>
    /// Operational configurations, each carrying its own SID list and per-transition defaults so
    /// an east/west split can issue different departure frequencies, maintain altitudes or local
    /// info. Empty unless <see cref="DclOpConfigsEnabled"/>.
    /// </summary>
    [JsonPropertyName("opConfigs")]
    public List<TdlsOpConfig> OpConfigs { get; set; } = [];

    [JsonPropertyName("mandatorySid")]
    public bool MandatorySid { get; set; } = true;

    [JsonPropertyName("mandatoryClimbout")]
    public bool MandatoryClimbout { get; set; }

    [JsonPropertyName("mandatoryClimbvia")]
    public bool MandatoryClimbvia { get; set; }

    [JsonPropertyName("mandatoryInitialAlt")]
    public bool MandatoryInitialAlt { get; set; }

    [JsonPropertyName("mandatoryDepFreq")]
    public bool MandatoryDepFreq { get; set; }

    [JsonPropertyName("mandatoryExpect")]
    public bool MandatoryExpect { get; set; } = true;

    [JsonPropertyName("mandatoryContactInfo")]
    public bool MandatoryContactInfo { get; set; }

    [JsonPropertyName("mandatoryLocalInfo")]
    public bool MandatoryLocalInfo { get; set; }

    [JsonPropertyName("sids")]
    public List<TdlsSidConfig> Sids { get; set; } = [];

    [JsonPropertyName("climbouts")]
    public List<TdlsClearanceValueConfig> Climbouts { get; set; } = [];

    [JsonPropertyName("climbvias")]
    public List<TdlsClearanceValueConfig> Climbvias { get; set; } = [];

    [JsonPropertyName("initialAlts")]
    public List<TdlsClearanceValueConfig> InitialAlts { get; set; } = [];

    [JsonPropertyName("depFreqs")]
    public List<TdlsClearanceValueConfig> DepFreqs { get; set; } = [];

    [JsonPropertyName("expects")]
    public List<TdlsClearanceValueConfig> Expects { get; set; } = [];

    [JsonPropertyName("contactInfos")]
    public List<TdlsClearanceValueConfig> ContactInfos { get; set; } = [];

    [JsonPropertyName("localInfos")]
    public List<TdlsClearanceValueConfig> LocalInfos { get; set; } = [];

    [JsonPropertyName("defaultSidId")]
    public string? DefaultSidId { get; set; }

    [JsonPropertyName("defaultTransitionId")]
    public string? DefaultTransitionId { get; set; }

    /// <summary>
    /// Resolves the ops config the given id names, falling back to the first one. Returns null
    /// when ops configs are disabled or none are defined.
    /// </summary>
    public TdlsOpConfig? ResolveOpConfig(string? opConfigId)
    {
        if (!DclOpConfigsEnabled || (OpConfigs.Count == 0))
        {
            return null;
        }
        return OpConfigs.FirstOrDefault(c => string.Equals(c.Id, opConfigId, StringComparison.Ordinal)) ?? OpConfigs[0];
    }

    /// <summary>
    /// The SID list actually in force: the named ops config's when they're enabled, otherwise the
    /// facility-level list. Every caller that needs SIDs must go through this — reading
    /// <see cref="Sids"/> directly yields an empty list at SFO, OAK and BOS.
    /// </summary>
    public List<TdlsSidConfig> ResolveSids(string? opConfigId) => ResolveOpConfig(opConfigId)?.Sids ?? Sids;

    /// <summary>Default SID id in force — the ops config's when enabled, otherwise the facility's.</summary>
    public string? ResolveDefaultSidId(string? opConfigId) => DclOpConfigsEnabled ? ResolveOpConfig(opConfigId)?.DefaultSidId : DefaultSidId;

    /// <summary>Default transition id in force — the ops config's when enabled, otherwise the facility's.</summary>
    public string? ResolveDefaultTransitionId(string? opConfigId) =>
        DclOpConfigsEnabled ? ResolveOpConfig(opConfigId)?.DefaultTransitionId : DefaultTransitionId;
}

/// <summary>
/// One operational configuration: a named SID list with its own per-transition defaults.
/// The Facility Engineer seeds the first one from the pre-existing SIDs under the name "Master".
///
/// SID ids are <b>not</b> stable across configs — the same SID name carries a different id in each
/// config at OAK and BOS (SFO happens to reuse one). An id is only meaningful relative to the
/// config that was active when it was chosen.
/// </summary>
public class TdlsOpConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("sids")]
    public List<TdlsSidConfig> Sids { get; set; } = [];

    [JsonPropertyName("defaultSidId")]
    public string? DefaultSidId { get; set; }

    [JsonPropertyName("defaultTransitionId")]
    public string? DefaultTransitionId { get; set; }
}

public class TdlsSidConfig
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("transitions")]
    public List<TdlsSidTransitionConfig> Transitions { get; set; } = [];
}

public class TdlsSidTransitionConfig
{
    /// <summary>The literal placeholder name <c>"- - - -"</c> represents the "no transition" entry (a SID with no published transitions).</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("firstRoutePoint")]
    public string? FirstRoutePoint { get; set; }

    [JsonPropertyName("defaultExpect")]
    public string? DefaultExpect { get; set; }

    [JsonPropertyName("defaultClimbout")]
    public string? DefaultClimbout { get; set; }

    [JsonPropertyName("defaultClimbvia")]
    public string? DefaultClimbvia { get; set; }

    [JsonPropertyName("defaultInitialAlt")]
    public string? DefaultInitialAlt { get; set; }

    [JsonPropertyName("defaultDepFreq")]
    public string? DefaultDepFreq { get; set; }

    [JsonPropertyName("defaultContactInfo")]
    public string? DefaultContactInfo { get; set; }

    [JsonPropertyName("defaultLocalInfo")]
    public string? DefaultLocalInfo { get; set; }
}

public class TdlsClearanceValueConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("value")]
    public string Value { get; set; } = "";
}
