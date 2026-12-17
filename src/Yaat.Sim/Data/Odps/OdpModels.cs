using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Yaat.Sim.Commands.Arguments;

namespace Yaat.Sim.Data.Odps;

/// <summary>
/// One airport's obstacle departure procedure, read from its <c>Odps</c> file by <see cref="OdpLoader"/> and handed out by
/// <see cref="OdpCatalog.For"/>.
/// </summary>
public sealed class OdpAirport
{
    /// <summary>The airport's FAA ident.</summary>
    public required string Airport { get; init; }

    /// <summary>The airport's ICAO id, or null for an airport that has none.</summary>
    public string? Icao { get; init; }

    /// <summary>The ARTCC the export filed the airport under.</summary>
    public string? Artcc { get; init; }

    /// <summary>The FAA chart cycle.</summary>
    public string? Cycle { get; init; }

    /// <summary>The Terminal Procedures Publication volume.</summary>
    public string? Volume { get; init; }

    /// <summary>The file the airport was read from.</summary>
    public required string SourceFile { get; init; }

    /// <summary>The clauses whose runway the loader could read, in file order.</summary>
    public required IReadOnlyList<OdpProcedure> Procedures { get; init; }

    /// <summary>
    /// The clauses that serve <paramref name="runway"/>: those naming it, compared after <see cref="RunwayArgument.TryParse"/>
    /// normalisation ("7" and "07" alike); else the <see cref="OdpProcedure.AllRunways"/> clauses; else none.
    /// </summary>
    public IReadOnlyList<OdpProcedure> ClausesFor(string runway)
    {
        string? designator = RunwayArgument.TryParse(runway.Trim());
        if (designator is null)
        {
            return [];
        }

        OdpProcedure[] exact = [.. Procedures.Where(p => p.Runway == designator)];
        return exact.Length > 0 ? exact : [.. Procedures.Where(p => p.Runway == OdpProcedure.AllRunways)];
    }
}

/// <summary>One clause of an obstacle departure procedure, with its runway normalised and its legs checked.</summary>
public sealed class OdpProcedure
{
    /// <summary>The runway value of a clause that serves every runway.</summary>
    public const string AllRunways = "ALL";

    /// <summary>The runway designator, normalised by <see cref="RunwayArgument.TryParse"/>, or <see cref="AllRunways"/>.</summary>
    public required string Runway { get; init; }

    /// <summary>
    /// Whether the clause is fully coded: the export parsed it with no guard, and every leg has a known type, a heading in 1-360 and
    /// altitudes that are feet or a known symbol. An uncoded clause is refused, never flown.
    /// </summary>
    public required bool IsCoded { get; init; }

    /// <summary>The FAA wording of the clause.</summary>
    public required string Text { get; init; }

    /// <summary>The SHA-256 of <see cref="Text"/>.</summary>
    public string? TextHash { get; init; }

    /// <summary>"parsed" when the export coded the whole clause.</summary>
    public string? Status { get; init; }

    /// <summary>The parser's guards.</summary>
    public required IReadOnlyList<string> Guards { get; init; }

    /// <summary>The text the parser did not read.</summary>
    public string? Unparsed { get; init; }

    /// <summary>The coded legs, as ARINC 424 path terminators.</summary>
    public required IReadOnlyList<OdpLegEntry> Legs { get; init; }

    /// <summary>Whether the clause ends by proceeding on course.</summary>
    public bool OnCourse { get; init; }

    /// <summary>The turn onto course after the last leg: "L", "R" or null.</summary>
    public string? OnCourseTurn { get; init; }

    /// <summary>The direction the clause names for the on-course leg.</summary>
    public string? OnCourseDirection { get; init; }

    /// <summary>The range of initial headings, or null.</summary>
    public OdpHeadingRangeEntry? HeadingRange { get; init; }

    /// <summary>Further valid heading ranges.</summary>
    public required IReadOnlyList<OdpHeadingRangeEntry> HeadingRangeAlternatives { get; init; }

    /// <summary>The assigned heading the clause ends on, or null.</summary>
    public OdpAssignedHeadingEntry? AssignedHeading { get; init; }

    /// <summary>The published departure the clause refers to, or null.</summary>
    public OdpReferralEntry? Referral { get; init; }

    /// <summary>Set when the clause does not authorise departures from its runway.</summary>
    public OdpNotAuthorisedEntry? NotAuthorised { get; init; }

    /// <summary>Whether the clause offers the next clause as an alternative.</summary>
    public bool OrNextClause { get; init; }

    /// <summary>The alternative routes, verbatim.</summary>
    public required IReadOnlyList<string> Alternatives { get; init; }

    /// <summary>The alternative fixes, verbatim.</summary>
    public required IReadOnlyList<JsonElement> AlternativeFixes { get; init; }

    /// <summary>The leg groups chosen by direction or route.</summary>
    public required IReadOnlyList<OdpGroupEntry> Groups { get; init; }

    /// <summary>The clause-level crossing restrictions.</summary>
    public required IReadOnlyList<OdpCrossingEntry> Crossings { get; init; }

    /// <summary>The altitudes that depend on the route after a fix.</summary>
    public required IReadOnlyList<OdpRouteAltitudeEntry> RouteAltitudes { get; init; }

    /// <summary>The airway minimums at each fix carrying a symbolic altitude.</summary>
    public required IReadOnlyList<OdpMinimumAltitudeEntry> MinimumAltitudes { get; init; }

    /// <summary>The clause's climb in visual conditions, or null.</summary>
    public OdpVcoaEntry? Vcoa { get; init; }

    /// <summary>
    /// Whether <see cref="Vcoa"/> is fully coded: it names an airport, its altitude is feet, the parser read all of it, every VCOA
    /// leg passes the checks a clause leg passes, and the clause has no guard. False when there is no VCOA.
    /// </summary>
    public bool VcoaIsCoded { get; init; }

    /// <summary>Every other note, verbatim.</summary>
    public required IReadOnlyList<IReadOnlyDictionary<string, JsonElement>> Notes { get; init; }
}

/// <summary>
/// An altitude in an obstacle departure file: whole feet, or a symbol (<c>MEA</c>, <c>MCA</c>, <c>MOCA</c>, <c>MEA/MCA</c>,
/// <c>MEA/MOCA</c>, <c>NNNN/MCA</c>, <c>NNNN/MEA</c>) that the airway minimums resolve.
/// </summary>
[JsonConverter(typeof(OdpAltitudeValueConverter))]
public readonly record struct OdpAltitudeValue(int? Feet, string? Symbol)
{
    private static readonly HashSet<string> NamedSymbols = new(StringComparer.Ordinal) { "MEA", "MCA", "MOCA", "MEA/MCA", "MEA/MOCA" };

    /// <summary>Whether the value is feet or one of the known symbols.</summary>
    public bool IsKnown => (Feet is not null) || ((Symbol is not null) && IsKnownSymbol(Symbol));

    /// <summary>Whether <paramref name="symbol"/> is a named symbol or feet over <c>MCA</c> or <c>MEA</c> ("4700/MCA").</summary>
    public static bool IsKnownSymbol(string symbol)
    {
        if (NamedSymbols.Contains(symbol))
        {
            return true;
        }

        string[] parts = symbol.Split('/');
        return (parts.Length == 2) && (parts[0].Length is >= 3 and <= 5) && parts[0].All(char.IsAsciiDigit) && (parts[1] is "MCA" or "MEA");
    }

    /// <summary>The value as the file writes it.</summary>
    public override string ToString() => Feet?.ToString(CultureInfo.InvariantCulture) ?? Symbol ?? "";
}

/// <summary>Reads an <see cref="OdpAltitudeValue"/> from a JSON integer (feet) or string (a symbol).</summary>
public sealed class OdpAltitudeValueConverter : JsonConverter<OdpAltitudeValue>
{
    /// <inheritdoc/>
    public override OdpAltitudeValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.Number when reader.TryGetInt32(out int feet) => new OdpAltitudeValue(feet, null),
            JsonTokenType.String => new OdpAltitudeValue(null, reader.GetString()),
            _ => throw new JsonException($"an altitude must be whole feet or a symbol, not {reader.TokenType}"),
        };

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, OdpAltitudeValue value, JsonSerializerOptions options)
    {
        if (value.Feet is { } feet)
        {
            writer.WriteNumberValue(feet);
            return;
        }

        writer.WriteStringValue(value.Symbol);
    }
}
