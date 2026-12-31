using System.Text.RegularExpressions;

namespace Yaat.Client.Services;

/// <summary>
/// What an imported preference value must be before it is written: the range its Settings control and setter allow, a
/// colour, an enum name or a key name. A value outside the rule is rejected, never clamped.
/// </summary>
internal sealed partial class BundledPreferenceRule
{
    private readonly Func<object?, bool> _accepts;

    private BundledPreferenceRule(Type valueType, string description, Func<object?, bool> accepts)
    {
        ValueType = valueType;
        Description = description;
        _accepts = accepts;
    }

    /// <summary>The preference type the rule is written for; a test checks it matches the preference's own type.</summary>
    public Type ValueType { get; }

    /// <summary>What the value must be, in words, for the log line of a rejected value.</summary>
    public string Description { get; }

    public static BundledPreferenceRule Flag { get; } = new(typeof(bool), "true or false", v => v is bool);

    public static BundledPreferenceRule Color { get; } =
        new(typeof(string), "a colour #RRGGBB or #AARRGGBB", v => (v is string s) && ColorRegex().IsMatch(s));

    public static BundledPreferenceRule KeyName { get; } =
        new(typeof(string), "a key name such as Ctrl+T, or empty", v => (v is string s) && (s.Length <= 40) && KeyNameRegex().IsMatch(s));

    public bool Accepts(object? value) => _accepts(value);

    public static BundledPreferenceRule IntRange(int min, int max) =>
        new(typeof(int), $"a whole number from {min} to {max}", v => (v is int i) && (i >= min) && (i <= max));

    public static BundledPreferenceRule DoubleRange(double min, double max) =>
        new(typeof(double), $"a number from {min} to {max}", v => (v is double d) && (d >= min) && (d <= max));

    public static BundledPreferenceRule OptionalDoubleRange(double min, double max) =>
        new(typeof(double?), $"empty, or a number from {min} to {max}", v => (v is null) || ((v is double d) && (d >= min) && (d <= max)));

    public static BundledPreferenceRule OneOf(params string[] values) =>
        new(typeof(string), $"one of '{string.Join("', '", values)}'", v => (v is string s) && values.Contains(s, StringComparer.Ordinal));

    public static BundledPreferenceRule EnumName<TEnum>()
        where TEnum : struct, Enum =>
        new(typeof(string), $"a {typeof(TEnum).Name} name", v => (v is string s) && Enum.GetNames<TEnum>().Contains(s, StringComparer.Ordinal));

    [GeneratedRegex("^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$")]
    private static partial Regex ColorRegex();

    [GeneratedRegex(@"^([A-Za-z0-9]+(\+[A-Za-z0-9]+){0,3})?$")]
    private static partial Regex KeyNameRegex();
}
