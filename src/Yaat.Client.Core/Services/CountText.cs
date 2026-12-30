namespace Yaat.Client.Services;

/// <summary>A count with its noun, in the singular for one.</summary>
public static class CountText
{
    public static string Of(int count, string one, string many) => (count == 1) ? $"1 {one}" : $"{count} {many}";
}
