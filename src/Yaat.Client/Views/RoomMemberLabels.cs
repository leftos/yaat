using Avalonia.Data.Converters;

namespace Yaat.Client.Views;

/// <summary>The room list's and the Room members panel's texts that depend on a value.</summary>
public static class RoomMemberLabels
{
    /// <summary>A room's member count, with its singular.</summary>
    public static readonly FuncValueConverter<int, string> MemberCount = new(count => count == 1 ? "1 member" : $"{count} members");

    /// <summary>Whether a CRC student's position is active.</summary>
    public static readonly FuncValueConverter<bool, string> ActiveState = new(isActive => isActive ? "Active" : "Not active");
}
