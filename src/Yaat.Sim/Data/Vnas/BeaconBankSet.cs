using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Data.Vnas;

/// <summary>A run of beacon codes, ends included; the decimal digits stand for octal ones.</summary>
public readonly record struct BeaconCodeRange(int Start, int End);

/// <summary>What of a flight decides which banks its beacon code comes from. <c>Destination</c> is empty for a plan with none.</summary>
public readonly record struct BeaconFlight(bool IsVfr, string Destination);

/// <summary>A facility's beacon code banks, as the ranges a flight draws from in order.</summary>
public sealed record BeaconBankSet
{
    private static readonly ILogger Log = SimLog.CreateLogger("BeaconBankSet");

    private static readonly string[] StarsTypes = ["Ifr", "Vfr", "Any"];
    private static readonly string[] EramCategories = ["Internal", "External"];
    private static readonly string[] EramPriorities = ["Primary", "Secondary", "Tertiary"];

    private readonly Func<BeaconFlight, bool> _takesFirst;
    private readonly IReadOnlyList<BeaconCodeRange> _first;
    private readonly IReadOnlyList<BeaconCodeRange> _second;

    private BeaconBankSet(Func<BeaconFlight, bool> takesFirst, IReadOnlyList<BeaconCodeRange> first, IReadOnlyList<BeaconCodeRange> second)
    {
        _takesFirst = takesFirst;
        _first = first;
        _second = second;
    }

    /// <summary>STARS banks: those of the flight's rules, then the "Any" ones, each in the order of the config.</summary>
    public static BeaconBankSet FromStars(List<BeaconCodeBankConfig> banks)
    {
        List<BeaconCodeBankConfig> usable = [.. banks.Where(IsUsable)];
        return new BeaconBankSet(flight => flight.IsVfr, StarsRanges(usable, "Vfr"), StarsRanges(usable, "Ifr"));
    }

    /// <summary>
    /// ERAM banks: the Internal ones for a flight bound for one of <paramref name="internalAirports"/>, else the External
    /// ones, ordered by priority and then subset.
    /// </summary>
    public static BeaconBankSet FromEram(List<EramBeaconCodeBankConfig> banks, IReadOnlyCollection<string> internalAirports)
    {
        List<EramBeaconCodeBankConfig> usable = [.. banks.Where(IsUsable)];
        string[] airports = [.. internalAirports];
        return new BeaconBankSet(
            flight => airports.Any(airport => NavigationDatabase.AirportIdsMatch(airport, flight.Destination)),
            EramRanges(usable, "Internal"),
            EramRanges(usable, "External")
        );
    }

    /// <summary>The ranges <paramref name="flight"/> draws from, the first to be used up first.</summary>
    public IReadOnlyList<BeaconCodeRange> For(BeaconFlight flight) => _takesFirst(flight) ? _first : _second;

    private static bool Is(string word, string expected) => word.Equals(expected, StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<BeaconCodeRange> StarsRanges(List<BeaconCodeBankConfig> banks, string rules) =>
        [.. banks.Where(b => Is(b.Type, rules)).Concat(banks.Where(b => Is(b.Type, "Any"))).Select(b => new BeaconCodeRange(b.Start, b.End))];

    private static IReadOnlyList<BeaconCodeRange> EramRanges(List<EramBeaconCodeBankConfig> banks, string category) =>
        [
            .. banks
                .Where(b => Is(b.Category, category))
                .OrderBy(b => Array.FindIndex(EramPriorities, p => Is(b.Priority, p)))
                .ThenBy(b => b.Subset)
                .Select(b => new BeaconCodeRange(b.Start, b.End)),
        ];

    private static bool IsUsable(BeaconCodeBankConfig bank)
    {
        bool usable = StarsTypes.Any(t => Is(bank.Type, t)) && (bank.Start <= bank.End);
        if (!usable)
        {
            Log.LeftOutAStarsBeaconBank(bank.Id, bank.Type, bank.Start, bank.End);
        }

        return usable;
    }

    private static bool IsUsable(EramBeaconCodeBankConfig bank)
    {
        bool knownWords = EramCategories.Any(c => Is(bank.Category, c)) && EramPriorities.Any(p => Is(bank.Priority, p));
        bool usable = knownWords && (bank.Start <= bank.End);
        if (!usable)
        {
            Log.LeftOutAnEramBeaconBank(bank.Id, bank.Category, bank.Priority, bank.Start, bank.End);
        }

        return usable;
    }
}

internal static partial class BeaconBankSetLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "STARS beacon bank '{Id}' is left out: unknown type '{Type}' or start above end ({Start}-{End})"
    )]
    internal static partial void LeftOutAStarsBeaconBank(this ILogger logger, string id, string type, int start, int end);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "ERAM beacon bank '{Id}' is left out: unknown category '{Category}' or priority '{Priority}', or start above end ({Start}-{End})"
    )]
    internal static partial void LeftOutAnEramBeaconBank(this ILogger logger, string id, string category, string priority, int start, int end);
}
