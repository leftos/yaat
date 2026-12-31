using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Authoring;

/// <summary>One RPO note a summary sheet sets: the aircraft's index in the scenario, its callsign and the note text.</summary>
public sealed record NotesSheetEdit(int AircraftIndex, string Callsign, string Note);

/// <summary>What <see cref="NotesSheet.Parse"/> read: the note edits in sheet order and the issue lines for the author.</summary>
public sealed record NotesSheetResult(IReadOnlyList<NotesSheetEdit> Edits, IReadOnlyList<string> Issues);

/// <summary>
/// Reads a scenario summary sheet (CALLSIGN, TYPE, SPAWN DELAY, NOTES) as CSV or tab-separated text into RPO note edits.
/// The first non-blank line is the header and chooses the delimiter (a tab when it holds one, else a comma); fields follow
/// RFC 4180 quoting; headers match case-insensitively. CALLSIGN and NOTES are required. TYPE and SPAWN DELAY are checks
/// only: a mismatch is an issue, never a write. An empty NOTES cell leaves the aircraft's note as it is. A callsign several
/// aircraft share gives each the note; a callsign on several rows is checked on its last row and takes the last
/// non-empty note its rows give; a note with no callsign and a quote that is never closed (reading stops there) are issues;
/// a blank row is skipped silently. Issue rows are spreadsheet rows: the header is row 1, a quoted multi-line cell is one
/// row, and blank rows count.
/// </summary>
public static class NotesSheet
{
    private static readonly ILogger Log = SimLog.CreateLogger("NotesSheet");

    private const string CallsignColumn = "CALLSIGN";
    private const string NotesColumn = "NOTES";
    private const string TypeColumn = "TYPE";
    private const string SpawnDelayColumn = "SPAWN DELAY";

    /// <summary>Reads <paramref name="text"/> against <paramref name="scenario"/>'s aircraft, matched by callsign.</summary>
    public static NotesSheetResult Parse(string text, Scenario scenario)
    {
        string body = text.TrimStart('\uFEFF');
        var reader = new SheetReader(body, DelimiterOf(body));
        List<SheetRecord> all = reader.ReadAll();
        int header = HeaderRecord(all, reader.UnclosedQuoteRecord);
        List<SheetRecord> records = [.. all.Where(record => !record.IsBlank).Select(record => record with { Line = record.Line - header + 1 })];
        var output = new Output([], []);
        Columns columns = ColumnsOf((records.Count > 0) ? records[0].Fields : []);
        if (columns.Callsign < 0)
        {
            output.Issues.Add($"Missing column: {CallsignColumn}");
        }

        if (columns.Notes < 0)
        {
            output.Issues.Add($"Missing column: {NotesColumn}");
        }

        if ((columns.Callsign >= 0) && (columns.Notes >= 0))
        {
            ReadRows([.. records.Skip(1)], columns, scenario, output);
        }

        if (reader.UnclosedQuoteRecord is { } unclosed)
        {
            output.Issues.Add($"Row {unclosed - header + 1}: a quote is not closed; the rest of the file was not read");
        }

        LogSummary(records.Count, output.Edits.Count, output.Issues.Count);
        return new NotesSheetResult(output.Edits, [.. output.Issues.Distinct(StringComparer.Ordinal)]);
    }

    private static void LogSummary(int records, int edits, int issues) => Log.NotesSheetRecordsEditsIssues(records, edits, issues);

    // A tab when the first non-blank line (the header) holds one, else a comma.
    private static char DelimiterOf(string body)
    {
        string header = body.Split(['\r', '\n']).FirstOrDefault(line => line.Trim().Length > 0) ?? "";
        return header.Contains('\t', StringComparison.Ordinal) ? '\t' : ',';
    }

    private static Columns ColumnsOf(List<string> header)
    {
        List<string> names = [.. header.Select(name => name.Trim().ToUpperInvariant())];
        return new Columns(names.IndexOf(CallsignColumn), names.IndexOf(NotesColumn), names.IndexOf(TypeColumn), names.IndexOf(SpawnDelayColumn));
    }

    // The record number of the header (the first non-blank record), which is spreadsheet row 1; the unclosed quote's
    // record when no record was read whole, else 1.
    private static int HeaderRecord(List<SheetRecord> all, int? unclosed) => all.Find(record => !record.IsBlank)?.Line ?? unclosed ?? 1;

    // Each callsign's row count and the last non-empty note its rows give ("" when none gives one).
    private static Dictionary<string, (int Count, string Note)> ListedOf(List<SheetRecord> rows, Columns columns)
    {
        var listed = new Dictionary<string, (int Count, string Note)>(StringComparer.OrdinalIgnoreCase);
        foreach (SheetRecord row in rows)
        {
            string callsign = Cell(row.Fields, columns.Callsign);
            if (callsign.Length == 0)
            {
                continue;
            }

            string note = Cell(row.Fields, columns.Notes);
            (int count, string last) = listed.GetValueOrDefault(callsign, (0, ""));
            listed[callsign] = (count + 1, (note.Length > 0) ? note : last);
        }

        return listed;
    }

    // Each row in order; a callsign on several rows is checked on its last row and takes the last note given.
    private static void ReadRows(List<SheetRecord> rows, Columns columns, Scenario scenario, Output output)
    {
        Dictionary<string, (int Count, string Note)> listed = ListedOf(rows, columns);
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (SheetRecord row in rows)
        {
            string callsign = Cell(row.Fields, columns.Callsign);
            if (callsign.Length == 0)
            {
                CheckOrphanNote(row, columns, output.Issues);
                continue;
            }

            int count = seen[callsign] = seen.GetValueOrDefault(callsign) + 1;
            if (count < listed[callsign].Count)
            {
                continue;
            }

            if (listed[callsign].Count > 1)
            {
                output.Issues.Add($"{callsign}: listed {listed[callsign].Count} times; the last note given is used");
            }

            ReadRow(row.Fields, listed[callsign].Note, columns, scenario, output);
        }
    }

    private static void CheckOrphanNote(SheetRecord row, Columns columns, List<string> issues)
    {
        if (Cell(row.Fields, columns.Notes).Length > 0)
        {
            issues.Add($"Row {row.Line}: a note with no CALLSIGN");
        }
    }

    private static void ReadRow(List<string> row, string note, Columns columns, Scenario scenario, Output output)
    {
        string callsign = Cell(row, columns.Callsign);
        int[] matches =
        [
            .. Enumerable
                .Range(0, scenario.Aircraft.Count)
                .Where(i => string.Equals(scenario.Aircraft[i].AircraftId, callsign, StringComparison.OrdinalIgnoreCase)),
        ];
        if (matches.Length == 0)
        {
            output.Issues.Add($"{callsign}: no aircraft in this scenario");
            return;
        }

        foreach (int index in matches)
        {
            CheckType(Cell(row, columns.Type), scenario.Aircraft[index], output.Issues);
            CheckSpawnDelay(Cell(row, columns.SpawnDelay), scenario.Aircraft[index], output.Issues);
        }

        if (note.Length > 0)
        {
            WriteNote(note, matches, scenario, output);
        }
    }

    private static void WriteNote(string note, int[] matches, Scenario scenario, Output output)
    {
        string name = scenario.Aircraft[matches[0]].AircraftId;
        int length = AircraftState.FlattenNote(note).Length;
        if (length > AircraftState.MaxNoteLength)
        {
            output.Issues.Add($"{name}: note is {length} characters; a session shows the first {AircraftState.MaxNoteLength}");
        }

        if (matches.Length > 1)
        {
            output.Issues.Add($"{name}: {matches.Length} aircraft have this callsign; each gets the note");
        }

        output.Edits.AddRange(matches.Select(index => new NotesSheetEdit(index, scenario.Aircraft[index].AircraftId, note)));
    }

    private static void CheckType(string sheet, ScenarioAircraft aircraft, List<string> issues)
    {
        if ((sheet.Length > 0) && !string.Equals(sheet, aircraft.AircraftType, StringComparison.OrdinalIgnoreCase))
        {
            issues.Add($"{aircraft.AircraftId}: TYPE {sheet} but the scenario has {aircraft.AircraftType}");
        }
    }

    private static void CheckSpawnDelay(string sheet, ScenarioAircraft aircraft, List<string> issues)
    {
        if (sheet.Length == 0)
        {
            return;
        }

        if (SecondsOf(sheet) is not { } seconds)
        {
            issues.Add($"{aircraft.AircraftId}: could not read SPAWN DELAY {sheet}");
        }
        else if (seconds != aircraft.SpawnDelay)
        {
            issues.Add($"{aircraft.AircraftId}: SPAWN DELAY {sheet} but the scenario has {MinutesSeconds(aircraft.SpawnDelay)}");
        }
    }

    // Whole seconds ("90") or minutes and two-digit seconds ("1:30"); null for anything else.
    private static int? SecondsOf(string text)
    {
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int whole))
        {
            return whole;
        }

        int colon = text.IndexOf(':', StringComparison.Ordinal);
        if ((colon <= 0) || (text.Length - colon - 1 != 2))
        {
            return null;
        }

        if (
            int.TryParse(text[..colon], NumberStyles.None, CultureInfo.InvariantCulture, out int minutes)
            && int.TryParse(text[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int seconds)
            && (seconds < 60)
        )
        {
            return (minutes * 60) + seconds;
        }

        return null;
    }

    private static string MinutesSeconds(int seconds) => string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}");

    private static string Cell(List<string> row, int index) => ((index >= 0) && (index < row.Count)) ? row[index].Trim() : "";

    // Column indexes of the header; -1 for a column the sheet lacks.
    private sealed record Columns(int Callsign, int Notes, int Type, int SpawnDelay);

    // What the rows produce: the note edits and the issue lines, in order.
    private sealed record Output(List<NotesSheetEdit> Edits, List<string> Issues);

    // One record's fields and its 1-based number: in the file as read, then the spreadsheet row counted from the header.
    private sealed record SheetRecord(int Line, List<string> Fields)
    {
        public bool IsBlank => Fields.TrueForAll(value => value.Trim().Length == 0);
    }

    // RFC 4180 records: a quoted field may hold the delimiter, a line break and "" for a quote; lines end in CRLF, LF or CR.
    // A quote never closed ends the reading: that record is dropped and its number kept in UnclosedQuoteRecord. Records are
    // numbered from 1 in file order, blank ones included; a quoted line break stays inside its record.
    private sealed class SheetReader(string text, char delimiter)
    {
        private int _position;
        private int _record;
        private bool _unclosed;

        /// <summary>Gets the number of the record whose quote was never closed, or null when every quote closed.</summary>
        public int? UnclosedQuoteRecord { get; private set; }

        public List<SheetRecord> ReadAll()
        {
            var records = new List<SheetRecord>();
            while ((_position < text.Length) && (UnclosedQuoteRecord is null))
            {
                _record++;
                List<string> fields = ReadRecord();
                if (_unclosed)
                {
                    UnclosedQuoteRecord = _record;
                }
                else
                {
                    records.Add(new SheetRecord(_record, fields));
                }
            }

            return records;
        }

        private List<string> ReadRecord()
        {
            var fields = new List<string>();
            while (true)
            {
                fields.Add(ReadField());
                if (_position >= text.Length)
                {
                    return fields;
                }

                char separator = text[_position++];
                if (separator == delimiter)
                {
                    continue;
                }

                if ((separator == '\r') && (_position < text.Length) && (text[_position] == '\n'))
                {
                    _position++;
                }

                return fields;
            }
        }

        private string ReadField() => ((_position < text.Length) && (text[_position] == '"')) ? ReadQuoted() : ReadPlain();

        private string ReadPlain()
        {
            int start = _position;
            while ((_position < text.Length) && (text[_position] != delimiter) && (text[_position] != '\r') && (text[_position] != '\n'))
            {
                _position++;
            }

            return text[start.._position];
        }

        // A quoted field; text after its closing quote and before the next delimiter is kept as written.
        private string ReadQuoted()
        {
            var field = new StringBuilder();
            _position++;
            while (_position < text.Length)
            {
                char c = text[_position++];
                if (c != '"')
                {
                    field.Append(c);
                }
                else if ((_position < text.Length) && (text[_position] == '"'))
                {
                    field.Append('"');
                    _position++;
                }
                else
                {
                    return field.Append(ReadPlain()).ToString();
                }
            }

            _unclosed = true;
            return field.ToString();
        }
    }
}

internal static partial class NotesSheetLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Notes sheet: {Records} records, {Edits} edits, {Issues} issues")]
    internal static partial void NotesSheetRecordsEditsIssues(this ILogger logger, int records, int edits, int issues);
}
