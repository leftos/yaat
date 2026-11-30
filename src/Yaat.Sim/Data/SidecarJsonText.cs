using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Yaat.Sim.Data;

/// <summary>
/// A sidecar file's JSON text with the spans of its top-level keys' values, for a splice that changes only the keys a
/// writer owns and keeps every other byte: other keys, their order, the file's indentation and its line ends.
/// </summary>
internal sealed class SidecarJsonText
{
    private static readonly JsonDocumentOptions StrictDocument = new() { AllowDuplicateProperties = false };

    private readonly Dictionary<string, (int Start, int End)> _valueSpans = new(StringComparer.Ordinal);
    private readonly List<string> _keys = [];
    private readonly List<(int Start, int End)> _elementSpans = [];
    private int _openEnd;
    private int _lastValueEnd;

    private SidecarJsonText(string text, JsonObject root)
    {
        Text = text;
        Root = root;
        NewLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
    }

    /// <summary>Gets the file's text.</summary>
    public string Text { get; }

    /// <summary>Gets the file's line end: CRLF when its text holds one, else LF.</summary>
    public string NewLine { get; }

    /// <summary>Gets the parsed root object.</summary>
    public JsonObject Root { get; }

    /// <summary>Gets the top-level keys, in file order.</summary>
    public IReadOnlyList<string> Keys => _keys;

    /// <summary>Gets the spans of the element-span key's list elements, in order; empty without that key or a list.</summary>
    public IReadOnlyList<(int Start, int End)> ElementSpans => _elementSpans;

    /// <summary>Parses strict JSON (no comments, no trailing commas) whose root is an object.</summary>
    /// <param name="text">The file's text.</param>
    /// <param name="elementSpansKey">A top-level key whose list elements' spans are recorded, or null for none.</param>
    /// <exception cref="JsonException">The text is not valid JSON.</exception>
    /// <exception cref="InvalidOperationException">The root is not an object.</exception>
    /// <exception cref="ArgumentException">The root holds a key twice.</exception>
    public static SidecarJsonText Parse(string text, string? elementSpansKey)
    {
        JsonObject root = JsonNode.Parse(text, null, StrictDocument)?.AsObject() ?? throw new InvalidOperationException("The file holds null.");
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        var parsed = new SidecarJsonText(text, root);
        var reader = new Utf8JsonReader(utf8);
        reader.Read();
        int lastValueEnd = (int)reader.BytesConsumed;
        parsed._openEnd = CharIndex(utf8, lastValueEnd);
        while (reader.Read() && (reader.TokenType == JsonTokenType.PropertyName))
        {
            string name = reader.GetString() ?? "";
            reader.Read();
            int start = (int)reader.TokenStartIndex;
            if ((name == elementSpansKey) && (reader.TokenType == JsonTokenType.StartArray))
            {
                ReadElementSpans(ref reader, utf8, parsed._elementSpans);
            }
            else
            {
                reader.Skip();
            }

            lastValueEnd = (int)reader.BytesConsumed;
            parsed._keys.Add(name);
            parsed._valueSpans[name] = (CharIndex(utf8, start), CharIndex(utf8, lastValueEnd));
        }

        parsed._lastValueEnd = CharIndex(utf8, lastValueEnd);
        return parsed;
    }

    /// <summary>Whether the file has the top-level key.</summary>
    public bool Has(string key) => _valueSpans.ContainsKey(key);

    /// <summary>The span of a top-level key's value.</summary>
    public (int Start, int End) ValueSpan(string key) => _valueSpans[key];

    /// <summary>
    /// The text with each key's value replaced in place, or the key appended after the last value when the file lacks it;
    /// a null value removes the key and its separator, and does nothing for a key the file lacks.
    /// </summary>
    public string WithValues(IReadOnlyList<(string Key, string? Value)> values)
    {
        HashSet<string> removed = [.. values.Where(v => (v.Value is null) && Has(v.Key)).Select(v => v.Key)];
        bool anyKept = _keys.Count > removed.Count;
        List<(int Start, int End, string Text)> edits = RemovalEdits(removed);
        var appended = new StringBuilder();
        foreach ((string key, string? value) in values)
        {
            if (value is null)
            {
                continue;
            }

            if (_valueSpans.TryGetValue(key, out (int Start, int End) span))
            {
                edits.Add((span.Start, span.End, value));
                continue;
            }

            string comma = (anyKept || (appended.Length > 0)) ? "," : "";
            appended.Append(comma).Append(NewLine).Append("  \"").Append(key).Append("\": ").Append(value);
        }

        var result = new StringBuilder(Text);
        result.Insert(_lastValueEnd, appended.ToString());
        foreach ((int start, int end, string text) in edits.OrderByDescending(e => e.Start))
        {
            result.Remove(start, end - start).Insert(start, text);
        }

        return result.ToString();
    }

    // One deletion per run of consecutive removed keys, so two removed neighbours never delete overlapping text.
    private List<(int Start, int End, string Text)> RemovalEdits(HashSet<string> removed)
    {
        var edits = new List<(int Start, int End, string Text)>();
        int index = 0;
        while (index < _keys.Count)
        {
            if (!removed.Contains(_keys[index]))
            {
                index++;
                continue;
            }

            int first = index;
            while ((index < _keys.Count) && removed.Contains(_keys[index]))
            {
                index++;
            }

            (int start, int end) = RunSpan(first, index);
            edits.Add((start, end, ""));
        }

        return edits;
    }

    // The text a run of removed keys [first, next) takes with it: from the end of the kept value before it to the end of
    // its last value; for a run that opens the object, from just after the brace to just after the comma that follows
    // it, or to the end of its last value when no key follows.
    private (int Start, int End) RunSpan(int first, int next)
    {
        int lastEnd = _valueSpans[_keys[next - 1]].End;
        if (first > 0)
        {
            return (_valueSpans[_keys[first - 1]].End, lastEnd);
        }

        return next == _keys.Count ? (_openEnd, lastEnd) : (_openEnd, Text.IndexOf(',', lastEnd) + 1);
    }

    // The reader is on a list's start; it ends on the list's end, each element's span recorded.
    private static void ReadElementSpans(ref Utf8JsonReader reader, byte[] utf8, List<(int Start, int End)> spans)
    {
        while (reader.Read() && (reader.TokenType != JsonTokenType.EndArray))
        {
            int start = (int)reader.TokenStartIndex;
            reader.Skip();
            spans.Add((CharIndex(utf8, start), CharIndex(utf8, (int)reader.BytesConsumed)));
        }
    }

    private static int CharIndex(byte[] utf8, int byteIndex) => Encoding.UTF8.GetCharCount(utf8, 0, byteIndex);
}
