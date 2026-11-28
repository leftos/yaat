using Yaat.Sim.Data.Faa;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Client.Services.Registry;

/// <summary>Which aircraft data gave a registration its ICAO type.</summary>
public enum RegistryTypeSource
{
    /// <summary>The FAA aircraft characteristics data (the ACD).</summary>
    FaaAircraftData,

    /// <summary>The vNAS aircraft specs, matched only when the FAA data gives no type in the same phase.</summary>
    AircraftSpecs,
}

/// <summary>An ICAO type designator and the data that gave it.</summary>
public sealed record RegistryTypeResult(string Icao, RegistryTypeSource Source);

/// <summary>
/// Turns an FAA registry make and model (ACFTREF MFR and MODEL) into an ICAO type designator by matching the FAA aircraft
/// characteristics data (manufacturer and model name) and the vNAS aircraft specs (manufacturer code and model full name,
/// every row of a designator). Both index a model name by its model numbers ("Cessna Skyhawk 172/Cutlass" gives "172")
/// under the first word of its manufacturer, and a registry make is looked up by its first word or an alias below.
/// </summary>
/// <remarks>
/// A wrong type is worse than none, so the match runs in phases, each across every manufacturer the make names, and the
/// first phase that matches decides: the whole model exactly in the FAA data, then in the specs; the whole model by a key
/// it begins with in the FAA data, then in the specs; then the same four with the model's leading letters stripped
/// ("A36" as "36"), where a one-character key never counts. A prefix match is refused (no type) when the model goes on
/// past a separator into a part that on its own types differently ("35-B33": "35" is the Bonanza 35, "B33" the
/// Debonair), or when it goes on with a letter into a longer key of another type ("PA-31T" begins the Cheyenne's
/// "PA-31T-620", not only the Navajo's "PA-31").
/// </remarks>
public sealed class RegistryTypeMatch
{
    /// <summary>
    /// Registry manufacturer names that file a type under another data manufacturer. Textron Aviation registers both the
    /// Cessna line (172S, 182T) and the Beechcraft line (F33C); Raytheon Aircraft and Hawker Beechcraft register
    /// Beechcraft models (A36, C90A, B200, G58); New Piper registers Piper models (PA-28-181); American Champion registers
    /// the Citabria (7GCBC) the data files under Bellanca; Columbia Aircraft registers the LC40/LC41 the data files under
    /// Lancair.
    /// </summary>
    private static readonly Dictionary<string, string[]> ManufacturerAliases = new(StringComparer.Ordinal)
    {
        ["TEXTRON"] = ["CESSNA", "BEECH"],
        ["BEECHCRAFT"] = ["BEECH"],
        ["RAYTHEON"] = ["RAYTHEON", "BEECH"],
        ["HAWKER BEECHCRAFT"] = ["HAWKER", "BEECH"],
        ["NEW PIPER"] = ["PIPER"],
        ["AMERICAN CHAMPION"] = ["BELLANCA"],
        ["COLUMBIA"] = ["LANCAIR"],
    };

    /// <summary>The phases, in order: whole model before the stripped one, an exact key before a prefix.</summary>
    private static readonly Phase[] Phases = [new(false, true), new(false, false), new(true, true), new(true, false)];

    /// <summary>How deep a refused-prefix check may type the rest of a model, so a long model cannot recurse far.</summary>
    private const int MaxRestDepth = 3;

    private readonly (KeyTable Table, RegistryTypeSource Source)[] _sources;

    /// <summary>Index the FAA aircraft characteristics records and the vNAS aircraft specs rows by model key.</summary>
    /// <param name="records">The FAA aircraft characteristics records, e.g. <see cref="FaaAircraftDatabase.Records"/>.</param>
    /// <param name="specs">The vNAS aircraft specs rows, every row of each designator (its variants), e.g. VnasDataService.AircraftSpecs.</param>
    public RegistryTypeMatch(IEnumerable<FaaAircraftRecord> records, IEnumerable<AircraftSpecEntry> specs)
    {
        var faa = new KeyTable();
        foreach (FaaAircraftRecord record in records)
        {
            faa.Add(record.Manufacturer, record.ModelFaa, record.IcaoCode);
        }

        var fromSpecs = new KeyTable();
        foreach (AircraftSpecEntry spec in specs)
        {
            fromSpecs.Add(spec.Manufacturer, spec.Model, spec.Designator);
        }

        _sources = [(faa, RegistryTypeSource.FaaAircraftData), (fromSpecs, RegistryTypeSource.AircraftSpecs)];
    }

    /// <summary>The ICAO type designator for a registry make and model and the data that gave it, or null when none is certain.</summary>
    public RegistryTypeResult? Match(string manufacturer, string model) => Match(RegistryManufacturers(manufacturer), model, 0);

    private RegistryTypeResult? Match(string[] makers, string model, int depth)
    {
        var full = RegistryModel.Parse(model);
        if ((full.Text.Length == 0) || (makers.Length == 0))
        {
            return null;
        }

        var numberOnly = RegistryModel.WithoutLetterPrefix(model);
        foreach (Phase phase in Phases)
        {
            RegistryModel? candidate = phase.Stripped ? numberOnly : full;
            if (candidate is not null && (FirstInPhase(makers, candidate, phase) is { } found))
            {
                return IsRefused(makers, candidate, found.Key, depth) ? null : new RegistryTypeResult(found.Key.Icao, found.Source);
            }
        }

        return null;
    }

    private (ModelKey Key, RegistryTypeSource Source)? FirstInPhase(string[] makers, RegistryModel model, Phase phase)
    {
        int minKeyLength = phase.Stripped ? 2 : 1;
        foreach ((KeyTable table, RegistryTypeSource source) in _sources)
        {
            if (table.Find(makers, model, phase.Exact, minKeyLength) is { } key)
            {
                return (key, source);
            }
        }

        return null;
    }

    /// <summary>Whether a prefix match is too uncertain to take (see the class remarks); an exact match never is.</summary>
    private bool IsRefused(string[] makers, RegistryModel model, ModelKey key, int depth)
    {
        if (key.Key.Length == model.Text.Length)
        {
            return false;
        }

        if (model.WordStarts.Contains(key.Key.Length) && (depth < MaxRestDepth))
        {
            string rest = model.Text[key.Key.Length..];
            if ((Match(makers, rest, depth + 1) is { } restType) && (restType.Icao != key.Icao))
            {
                return true;
            }
        }

        return !char.IsAsciiDigit(model.Text[key.Key.Length]) && _sources.Any(s => s.Table.ContinuesIntoOtherType(makers, model.Text, key.Icao));
    }

    /// <summary>The manufacturer keys a registry MFR is looked up under: an alias's targets, else its first word.</summary>
    private static string[] RegistryManufacturers(string manufacturer)
    {
        string[] words = Words(manufacturer);
        if (words.Length == 0)
        {
            return [];
        }

        if ((words.Length > 1) && ManufacturerAliases.TryGetValue(words[0] + " " + words[1], out string[]? twoWord))
        {
            return twoWord;
        }

        return ManufacturerAliases.TryGetValue(words[0], out string[]? oneWord) ? oneWord : [words[0]];
    }

    /// <summary>
    /// The model keys of a data model name: each word holding a digit, and each pair of adjacent words holding one
    /// ("SR 22" gives "SR22"), letters and digits only, upper case.
    /// </summary>
    private static string[] ModelKeys(string modelName)
    {
        string[] tokens = [.. modelName.Split([' ', '/'], StringSplitOptions.RemoveEmptyEntries).Select(AlphaNumeric).Where(t => t.Length > 0)];
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < tokens.Length; i++)
        {
            if (tokens[i].Any(char.IsAsciiDigit))
            {
                keys.Add(tokens[i]);
            }

            if ((i + 1 < tokens.Length) && (tokens[i] + tokens[i + 1]).Any(char.IsAsciiDigit))
            {
                keys.Add(tokens[i] + tokens[i + 1]);
            }
        }

        return [.. keys];
    }

    private static string[] Words(string name) =>
        new string([.. name.ToUpperInvariant().Where(c => (c != '\'') && (c != '.')).Select(c => char.IsAsciiLetterOrDigit(c) ? c : ' ')]).Split(
            ' ',
            StringSplitOptions.RemoveEmptyEntries
        );

    private static string AlphaNumeric(string token) => new([.. token.ToUpperInvariant().Where(char.IsAsciiLetterOrDigit)]);

    private readonly record struct Phase(bool Stripped, bool Exact);

    private sealed record ModelKey(string Key, string Icao, int ModelNameLength);

    /// <summary>One source's model keys, under the first word of its manufacturer name (before any hyphen: "LANCAIR-CESSNA" is LANCAIR).</summary>
    private sealed class KeyTable
    {
        private readonly Dictionary<string, List<ModelKey>> _byManufacturer = new(StringComparer.Ordinal);

        public void Add(string? manufacturer, string? modelName, string? icao)
        {
            if (string.IsNullOrWhiteSpace(manufacturer) || string.IsNullOrWhiteSpace(modelName) || string.IsNullOrWhiteSpace(icao))
            {
                return;
            }

            string[] keys = ModelKeys(modelName);
            string[] words = Words(manufacturer.Split('-')[0]);
            if ((keys.Length == 0) || (words.Length == 0))
            {
                return;
            }

            if (!_byManufacturer.TryGetValue(words[0], out List<ModelKey>? list))
            {
                list = [];
                _byManufacturer[words[0]] = list;
            }

            string designator = icao.Trim().ToUpperInvariant();
            list.AddRange(keys.Select(k => new ModelKey(k, designator, modelName.Length)));
        }

        /// <summary>
        /// The best key across every maker that equals the model (exact) or that the model begins with (prefix), at least
        /// <paramref name="minKeyLength"/> long: the longer key, then the shorter model name (the base model before its
        /// variants), then the ICAO designator, so the choice is stable.
        /// </summary>
        public ModelKey? Find(string[] makers, RegistryModel model, bool exact, int minKeyLength) =>
            Keys(makers)
                .Where(k => (k.Key.Length >= minKeyLength) && (exact ? model.Text == k.Key : (model.Text != k.Key) && model.Matches(k.Key)))
                .OrderByDescending(k => k.Key.Length)
                .ThenBy(k => k.ModelNameLength)
                .ThenBy(k => k.Icao, StringComparer.Ordinal)
                .FirstOrDefault();

        /// <summary>Whether a longer key of another type continues <paramref name="text"/> with a digit ("PA31T" in "PA31T620").</summary>
        public bool ContinuesIntoOtherType(string[] makers, string text, string icao) =>
            Keys(makers)
                .Any(k =>
                    (k.Key.Length > text.Length)
                    && k.Key.StartsWith(text, StringComparison.Ordinal)
                    && char.IsAsciiDigit(k.Key[text.Length])
                    && (k.Icao != icao)
                );

        private IEnumerable<ModelKey> Keys(string[] makers) =>
            makers.SelectMany(m => _byManufacturer.TryGetValue(m, out List<ModelKey>? list) ? list : []);
    }

    /// <summary>
    /// A registry model reduced to upper-case letters and digits, remembering where a separator stood: "PA-34-220T" is
    /// "PA34220T" with word starts at 2 and 4, so the key "PA34" matches it but the key "PA3" does not.
    /// </summary>
    private sealed record RegistryModel(string Text, HashSet<int> WordStarts)
    {
        public static RegistryModel Parse(string model)
        {
            var text = new System.Text.StringBuilder(model.Length);
            var starts = new HashSet<int>();
            foreach (char c in model.ToUpperInvariant())
            {
                if (char.IsAsciiLetterOrDigit(c))
                {
                    text.Append(c);
                }
                else if (text.Length > 0)
                {
                    starts.Add(text.Length);
                }
            }

            return new RegistryModel(text.ToString(), starts);
        }

        /// <summary>The model from its first digit when only letters stand before it ("A36" is "36"), else null.</summary>
        public static RegistryModel? WithoutLetterPrefix(string model)
        {
            string trimmed = model.Trim();
            int firstDigit = trimmed.AsSpan().IndexOfAnyInRange('0', '9');
            return (firstDigit > 0) && trimmed[..firstDigit].All(char.IsAsciiLetter) ? Parse(trimmed[firstDigit..]) : null;
        }

        /// <summary>
        /// The key is this model, or begins it and ends where a word starts, before a letter, or with a letter of its own:
        /// "172" matches "172N" and "172-RG" but not "1720".
        /// </summary>
        public bool Matches(string key)
        {
            if (!Text.StartsWith(key, StringComparison.Ordinal))
            {
                return false;
            }

            return (Text.Length == key.Length)
                || WordStarts.Contains(key.Length)
                || !char.IsAsciiDigit(Text[key.Length])
                || !char.IsAsciiDigit(key[^1]);
        }
    }
}
