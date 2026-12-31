using System.Text;

namespace Yaat.Client.Services;

/// <summary>
/// PCM samples decoded from a WAV file, together with the sample rate its header declares. The
/// samples are exactly as stored; the caller decides whether they must be resampled for a 16 kHz
/// consumer.
/// </summary>
public readonly record struct Pcm16Audio(float[] Samples, int SampleRate);

/// <summary>
/// Writes 16-bit PCM WAV files in memory and reads them back. <see cref="WritePcm16"/> puts a minimal 44-byte RIFF/WAV
/// header before 16-bit signed little-endian mono samples, so captured Float32 audio can be saved or sent as a complete
/// file without a temp file or an audio library.
/// </summary>
public static class WavHeader
{
    public static MemoryStream WritePcm16(float[] samples, int sampleRate)
    {
        const int channels = 1;
        const int bitsPerSample = 16;
        const ushort formatPcm = 1; // WAVE_FORMAT_PCM
        int byteRate = sampleRate * channels * (bitsPerSample / 8);
        ushort blockAlign = (ushort)(channels * (bitsPerSample / 8));
        int dataSize = samples.Length * sizeof(short);

        var stream = new MemoryStream(44 + dataSize);
        var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);

        // RIFF header
        writer.Write("RIFF"u8.ToArray());
        writer.Write(36 + dataSize); // total chunk size = header (36 bytes after "RIFF<size>") + data
        writer.Write("WAVE"u8.ToArray());

        // fmt subchunk (16 bytes, PCM)
        writer.Write("fmt "u8.ToArray());
        writer.Write(16);
        writer.Write(formatPcm);
        writer.Write((ushort)channels);
        writer.Write(sampleRate);
        writer.Write(byteRate);
        writer.Write(blockAlign);
        writer.Write((ushort)bitsPerSample);

        // data subchunk
        writer.Write("data"u8.ToArray());
        writer.Write(dataSize);

        // Convert Float32 [-1.0, 1.0] → Int16 [-32767, 32767], clamping to avoid wrap on overflow.
        // short.MaxValue (32767) is used rather than 32768 because the negative extreme of int16
        // is -32768 and multiplying -1.0 by 32768 would overflow when stored back as short.
        for (int i = 0; i < samples.Length; i++)
        {
            float clamped = Math.Clamp(samples[i], -1.0f, 1.0f);
            writer.Write((short)(clamped * short.MaxValue));
        }

        writer.Flush();
        stream.Position = 0;
        return stream;
    }

    /// <summary>
    /// Inverse of <see cref="WritePcm16"/>: reads a minimal RIFF/WAV file (16-bit signed mono
    /// PCM, any sample rate) from disk and returns the samples as Float32 in the [-1, 1] range.
    /// Used by the speech sandbox tool to round-trip recorded clips across runs without needing
    /// a third-party audio library. Throws <see cref="InvalidDataException"/> if the file isn't
    /// a recognizable PCM mono WAV.
    /// </summary>
    public static float[] ReadPcm16(string path) => ReadPcm16WithRate(path).Samples;

    /// <summary>
    /// Reads a RIFF/WAV file from <paramref name="path"/> and returns its samples together with the
    /// sample rate its <c>fmt </c> chunk declares.
    /// </summary>
    public static Pcm16Audio ReadPcm16WithRate(string path)
    {
        using FileStream fs = File.OpenRead(path);
        return ReadPcm16Core(fs, path);
    }

    /// <summary>
    /// Reads a complete RIFF/WAV file already in memory. <paramref name="sourceName"/> names the input
    /// in every exception message, since there is no path to report.
    /// </summary>
    public static Pcm16Audio ReadPcm16WithRate(byte[] wav, string sourceName)
    {
        using var stream = new MemoryStream(wav, writable: false);
        return ReadPcm16Core(stream, sourceName);
    }

    private static Pcm16Audio ReadPcm16Core(Stream stream, string sourceName)
    {
        using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);

        if (Encoding.ASCII.GetString(reader.ReadBytes(4)) != "RIFF")
        {
            throw new InvalidDataException($"Not a RIFF file: {sourceName}");
        }
        _ = reader.ReadInt32(); // total chunk size — we don't trust it, just read until EOF
        if (Encoding.ASCII.GetString(reader.ReadBytes(4)) != "WAVE")
        {
            throw new InvalidDataException($"Not a WAVE file: {sourceName}");
        }

        // Walk subchunks until we find both fmt and data. Real-world WAVs sometimes have extra
        // chunks (LIST, INFO) between fmt and data, so don't assume layout.
        ushort channels = 0;
        ushort bitsPerSample = 0;
        ushort formatTag = 0;
        int sampleRate = 0;
        byte[]? pcmBytes = null;

        while (stream.Position < stream.Length - 8)
        {
            string chunkId = Encoding.ASCII.GetString(reader.ReadBytes(4));
            int chunkSize = reader.ReadInt32();
            if (chunkId == "fmt ")
            {
                formatTag = reader.ReadUInt16();
                channels = reader.ReadUInt16();
                sampleRate = reader.ReadInt32();
                _ = reader.ReadInt32(); // byte rate
                _ = reader.ReadUInt16(); // block align
                bitsPerSample = reader.ReadUInt16();
                // Skip any extra fmt bytes (extensible WAVs).
                if (chunkSize > 16)
                {
                    stream.Seek(chunkSize - 16, SeekOrigin.Current);
                }
            }
            else if (chunkId == "data")
            {
                pcmBytes = reader.ReadBytes(chunkSize);
            }
            else
            {
                // Unknown chunk — skip it. Chunks are word-aligned, so round up odd sizes.
                stream.Seek(chunkSize + (chunkSize & 1), SeekOrigin.Current);
            }
        }

        if (pcmBytes is null || formatTag == 0)
        {
            throw new InvalidDataException($"WAV is missing fmt or data chunk: {sourceName}");
        }
        if (formatTag != 1 || channels != 1 || bitsPerSample != 16)
        {
            throw new InvalidDataException(
                $"WAV must be PCM mono 16-bit, got format={formatTag} channels={channels} bits={bitsPerSample}: {sourceName}"
            );
        }

        int sampleCount = pcmBytes.Length / sizeof(short);
        float[] samples = new float[sampleCount];
        for (int i = 0; i < sampleCount; i++)
        {
            // Read little-endian int16 and rescale to [-1, 1]. Symmetric inverse of the
            // multiply-by-short.MaxValue + clamp in WritePcm16.
            byte lo = pcmBytes[i * 2];
            sbyte hi = (sbyte)pcmBytes[i * 2 + 1];
            short value = (short)((hi << 8) | lo);
            samples[i] = value / (float)short.MaxValue;
        }
        return new Pcm16Audio(samples, sampleRate);
    }
}
