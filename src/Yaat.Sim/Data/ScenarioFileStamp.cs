using System.Security.Cryptography;
using System.Text;

namespace Yaat.Sim.Data;

/// <summary>
/// The stamp of a file a writer compares before it writes: the lower-case hex SHA-256 of the file's decoded text, or
/// <see cref="Absent"/> when there is no file. A byte order mark alone does not change a stamp; a line ending does.
/// </summary>
public static class ScenarioFileStamp
{
    /// <summary>The stamp of a file that does not exist.</summary>
    public const string Absent = "absent";

    /// <summary>The stamp of a text: the lower-case hex SHA-256 of its UTF-8 bytes.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The stamp.</returns>
    public static string Of(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>The stamp of a file as it is on disk now.</summary>
    /// <param name="path">The file.</param>
    /// <returns><see cref="Absent"/> when the file does not exist, else the stamp of its decoded text.</returns>
    /// <exception cref="IOException">The file exists but could not be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file exists but may not be read.</exception>
    public static string OfFile(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return File.Exists(path) ? Of(File.ReadAllText(path)) : Absent;
    }
}
