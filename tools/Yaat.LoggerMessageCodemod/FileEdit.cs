using System.Text;

namespace Yaat.LoggerMessageCodemod;

/// <summary>A file's new content, written in the encoding it was read with.</summary>
internal sealed record FileEdit(string Path, string Text, Encoding Encoding)
{
    public Task WriteAsync() => File.WriteAllTextAsync(Path, Text, Encoding);
}
