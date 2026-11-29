using System.Globalization;
using Yaat.Sim;

namespace Yaat.Client.Services.Registry;

/// <summary>One registration row of the FAA registry's MASTER file, the columns the N-number index reads.</summary>
/// <param name="RegistryNumber">The N-NUMBER column: the registration without its leading N.</param>
/// <param name="MfrMdlCode">The MFR MDL CODE column, the key into the ACFTREF file.</param>
/// <param name="City">The owner's city.</param>
/// <param name="State">The owner's state.</param>
/// <param name="Zip5">The first five characters of the owner's ZIP CODE.</param>
/// <param name="StatusCode">The STATUS CODE column.</param>
/// <param name="Country">The owner's COUNTRY column, "US" for a US address.</param>
public sealed record RegistryMasterRow(
    string RegistryNumber,
    string MfrMdlCode,
    string City,
    string State,
    string Zip5,
    string StatusCode,
    string Country
);

/// <summary>One row of the FAA registry's ACFTREF file: the make and model behind an MFR MDL CODE.</summary>
/// <param name="Code">The CODE column.</param>
/// <param name="Manufacturer">The MFR column.</param>
/// <param name="Model">The MODEL column.</param>
/// <param name="TypeAircraft">The TYPE-ACFT column: 1 glider, 2 balloon, 3 blimp, 4 and 5 fixed wing, 6 rotorcraft, and so on.</param>
public sealed record RegistryAircraftReference(string Code, string Manufacturer, string Model, string TypeAircraft)
{
    /// <summary>The TYPE-ACFT code the FAA registry gives a rotorcraft.</summary>
    public const string RotorcraftTypeCode = "6";

    public bool IsHelicopter => TypeAircraft == RotorcraftTypeCode;
}

/// <summary>
/// Readers for the FAA releasable aircraft registry files (MASTER.txt and ACFTREF.txt, comma-separated, columns found by
/// their header name) and the GeoNames US postal-code file (US.txt, tab-separated, no header) for ZIP code centroids.
/// </summary>
public static class RegistryParser
{
    private const int GeoNamesZipColumn = 1;
    private const int GeoNamesLatColumn = 9;
    private const int GeoNamesLonColumn = 10;

    /// <summary>Read every registration of a MASTER file; a row with no N-number is skipped.</summary>
    /// <exception cref="InvalidDataException">The file is empty or its header lacks a column the index reads.</exception>
    public static IReadOnlyList<RegistryMasterRow> ReadMaster(TextReader reader) => [.. EnumerateMaster(reader)];

    /// <summary>
    /// Read the registrations of a MASTER file one row at a time, so a full registry is never held whole; a row with no
    /// N-number is skipped. The header is read and checked when the enumeration starts.
    /// </summary>
    /// <exception cref="InvalidDataException">The file is empty or its header lacks a column the index reads.</exception>
    public static IEnumerable<RegistryMasterRow> EnumerateMaster(TextReader reader)
    {
        int[] col = ReadHeader(reader, "N-NUMBER", "MFR MDL CODE", "CITY", "STATE", "ZIP CODE", "STATUS CODE", "COUNTRY");
        foreach (string[] f in ReadRows(reader, ','))
        {
            string number = Field(f, col[0]);
            if (number.Length == 0)
            {
                continue;
            }

            string zip = Field(f, col[4]);
            yield return new RegistryMasterRow(
                number,
                Field(f, col[1]),
                Field(f, col[2]),
                Field(f, col[3]),
                zip.Length > 5 ? zip[..5] : zip,
                Field(f, col[5]),
                Field(f, col[6])
            );
        }
    }

    /// <summary>Read an ACFTREF file into its rows by CODE; a row with no code is skipped.</summary>
    /// <exception cref="InvalidDataException">The file is empty or its header lacks a column the index reads.</exception>
    public static IReadOnlyDictionary<string, RegistryAircraftReference> ReadAircraftReference(TextReader reader)
    {
        int[] col = ReadHeader(reader, "CODE", "MFR", "MODEL", "TYPE-ACFT");
        var byCode = new Dictionary<string, RegistryAircraftReference>(StringComparer.Ordinal);
        foreach (string[] f in ReadRows(reader, ','))
        {
            string code = Field(f, col[0]);
            if (code.Length > 0)
            {
                byCode[code] = new RegistryAircraftReference(code, Field(f, col[1]), Field(f, col[2]), Field(f, col[3]));
            }
        }

        return byCode;
    }

    /// <summary>Read a GeoNames postal-code file into each ZIP code's centroid; the first row for a ZIP wins.</summary>
    public static IReadOnlyDictionary<string, LatLon> ReadZipCentroids(TextReader reader)
    {
        var byZip = new Dictionary<string, LatLon>(StringComparer.Ordinal);
        foreach (string[] f in ReadRows(reader, '\t'))
        {
            string zip = Field(f, GeoNamesZipColumn);
            if (
                (zip.Length > 0)
                && TryCoordinate(Field(f, GeoNamesLatColumn), out double lat)
                && TryCoordinate(Field(f, GeoNamesLonColumn), out double lon)
            )
            {
                byZip.TryAdd(zip, new LatLon(lat, lon));
            }
        }

        return byZip;
    }

    private static int[] ReadHeader(TextReader reader, params string[] names)
    {
        string header = reader.ReadLine() ?? throw new InvalidDataException("The registry file is empty: no header row.");
        string[] columns = header.TrimStart('\uFEFF').Split(',');
        int[] indexes = new int[names.Length];
        for (int i = 0; i < names.Length; i++)
        {
            string name = names[i];
            indexes[i] = Array.FindIndex(columns, c => c.Trim().Equals(name, StringComparison.OrdinalIgnoreCase));
            if (indexes[i] < 0)
            {
                throw new InvalidDataException($"The registry file's header has no '{name}' column.");
            }
        }

        return indexes;
    }

    private static IEnumerable<string[]> ReadRows(TextReader reader, char separator)
    {
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Length > 0)
            {
                yield return line.Split(separator);
            }
        }
    }

    private static string Field(string[] fields, int index) => index < fields.Length ? fields[index].Trim() : "";

    private static bool TryCoordinate(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}
