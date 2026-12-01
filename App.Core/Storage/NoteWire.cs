using System.IO.Compression;

namespace App.Core.Storage;

/// <summary>
/// Compact on-wire form for note payloads. Large JSON bodies are Brotli-compressed and
/// base64-encoded so they still fit the string-based data channel. Plain JSON is returned
/// unchanged when compression is not useful or the peer has not advertised support.
/// </summary>
public static class NoteWire
{
    private const string Prefix = "br1:";
    private const int MinCompressBytes = 1024;
    private const int MaxUncompressedBytes = 64 * 1024 * 1024;

    /// <summary>Compress when worthwhile; otherwise returns <paramref name="json"/> as-is.</summary>
    public static string Wrap(string json, bool allowCompression)
    {
        if (!allowCompression || string.IsNullOrEmpty(json) || json[0] != '{')
            return json;

        try
        {
            var raw = System.Text.Encoding.UTF8.GetBytes(json);
            if (raw.Length < MinCompressBytes)
                return json;

            using var buffer = new MemoryStream(raw.Length / 2);
            using (var brotli = new BrotliStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
                brotli.Write(raw, 0, raw.Length);

            var packed = Convert.ToBase64String(buffer.ToArray());
            // Keep it only when the saving is real; base64 costs a third back.
            return packed.Length < raw.Length - (raw.Length / 10) ? Prefix + packed : json;
        }
        catch
        {
            return json;
        }
    }

    /// <summary>Reverse of <see cref="Wrap"/>. Returns "" if the body is unreadable.</summary>
    public static string Unwrap(string content)
    {
        if (string.IsNullOrEmpty(content) || !content.StartsWith(Prefix, StringComparison.Ordinal))
            return content;

        try
        {
            var packed = Convert.FromBase64String(content[Prefix.Length..]);
            using var input = new MemoryStream(packed);
            using var brotli = new BrotliStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int read;
            while ((read = brotli.Read(chunk, 0, chunk.Length)) > 0)
            {
                if (output.Length + read > MaxUncompressedBytes)
                    return "";
                output.Write(chunk, 0, read);
            }

            return System.Text.Encoding.UTF8.GetString(output.ToArray());
        }
        catch
        {
            return "";
        }
    }
}
