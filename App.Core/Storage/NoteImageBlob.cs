using System.Security.Cryptography;
using System.Text;

namespace App.Core.Storage;

/// <summary>One image referenced by note HTML, stored once per device and synced by hash.</summary>
public sealed record NoteImageBlob(string Hash, string ContentType, string DataBase64, long Size);

/// <summary>Device-local store for note images, keyed by content hash.</summary>
public interface INoteImageBlobStore
{
    Task<NoteImageBlob?> GetAsync(string hash, CancellationToken ct = default);
    Task PutAsync(NoteImageBlob blob, CancellationToken ct = default);
    Task<bool> HasAsync(string hash, CancellationToken ct = default);
}

/// <summary>
/// Converts Quill's inline base64 images into compact hash references and back.
/// Storage and sync keep the reference; the editor and rendered view get the data URL.
/// </summary>
public static class NoteImageBlobCodec
{
    public const string Scheme = "wizionic-blob:";
    private const string DataPrefix = "data:image/";
    private const string Base64Marker = ";base64,";

    /// <summary>Replaces every base64 image in <paramref name="html"/> with a hash reference.</summary>
    public static async Task<string> ExtractAsync(string? html, INoteImageBlobStore store, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(html) || html.IndexOf(DataPrefix, StringComparison.OrdinalIgnoreCase) < 0)
            return html ?? "";

        var sb = new StringBuilder(html.Length);
        var index = 0;
        while (true)
        {
            var at = html.IndexOf(DataPrefix, index, StringComparison.OrdinalIgnoreCase);
            if (at < 0)
            {
                sb.Append(html, index, html.Length - index);
                return sb.ToString();
            }

            var end = at;
            while (end < html.Length && html[end] is not ('"' or '\'' or ')' or ' ' or '>' or '\r' or '\n'))
                end++;

            var url = html[at..end];
            var parsed = TryParseDataUrl(url);
            if (parsed is null)
            {
                sb.Append(html, index, end - index);
                index = end;
                continue;
            }

            var (contentType, base64) = parsed.Value;
            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(base64);
            }
            catch
            {
                sb.Append(html, index, end - index);
                index = end;
                continue;
            }

            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            await store.PutAsync(new NoteImageBlob(hash, contentType, base64, bytes.LongLength), ct);

            sb.Append(html, index, at - index).Append(Scheme).Append(hash);
            index = end;
        }
    }

    /// <summary>Puts the data URLs back so Quill and the read-only view can display them.</summary>
    public static string Inline(string? html, IReadOnlyDictionary<string, string> dataUrls)
    {
        if (string.IsNullOrEmpty(html) || dataUrls.Count == 0)
            return html ?? "";
        if (html.IndexOf(Scheme, StringComparison.Ordinal) < 0)
            return html;

        var sb = new StringBuilder(html.Length);
        var index = 0;
        while (true)
        {
            var at = html.IndexOf(Scheme, index, StringComparison.Ordinal);
            if (at < 0)
            {
                sb.Append(html, index, html.Length - index);
                return sb.ToString();
            }

            var start = at + Scheme.Length;
            var end = start;
            while (end < html.Length && Uri.IsHexDigit(html[end]))
                end++;

            sb.Append(html, index, at - index);
            var hash = html[start..end];
            if (dataUrls.TryGetValue(hash, out var url))
                sb.Append(url);
            else
                sb.Append(Scheme).Append(hash);
            index = end;
        }
    }

    /// <summary>Hashes referenced by an entry body.</summary>
    public static IReadOnlyList<string> ReferencedHashes(string? html)
    {
        if (string.IsNullOrEmpty(html) || html.IndexOf(Scheme, StringComparison.Ordinal) < 0)
            return [];

        var found = new List<string>();
        var index = 0;
        while (true)
        {
            var at = html.IndexOf(Scheme, index, StringComparison.Ordinal);
            if (at < 0)
                break;
            var start = at + Scheme.Length;
            var end = start;
            while (end < html.Length && Uri.IsHexDigit(html[end]))
                end++;
            if (end > start)
                found.Add(html[start..end]);
            index = end > start ? end : start;
        }
        return found;
    }

    /// <summary>Count and size of inline images still embedded in a body.</summary>
    public static (int Count, long Bytes) CountInline(string? html)
    {
        if (string.IsNullOrEmpty(html) || html.IndexOf(DataPrefix, StringComparison.OrdinalIgnoreCase) < 0)
            return (0, 0);

        var count = 0;
        long bytes = 0;
        var index = 0;
        while (true)
        {
            var at = html.IndexOf(DataPrefix, index, StringComparison.OrdinalIgnoreCase);
            if (at < 0)
                break;
            var end = at;
            while (end < html.Length && html[end] is not ('"' or '\'' or ')' or ' ' or '>' or '\r' or '\n'))
                end++;
            count++;
            bytes += end - at;
            index = end;
        }
        return (count, bytes);
    }

    public static string DataUrl(NoteImageBlob blob) =>
        $"data:{blob.ContentType}{Base64Marker}{blob.DataBase64}";

    private static (string ContentType, string Base64)? TryParseDataUrl(string url)
    {
        if (!url.StartsWith(DataPrefix, StringComparison.OrdinalIgnoreCase))
            return null;

        var marker = url.IndexOf(Base64Marker, StringComparison.OrdinalIgnoreCase);
        if (marker < 0)
            return null;

        var contentType = url[5..marker];
        if (contentType.Length == 0)
            return null;

        var base64 = url[(marker + Base64Marker.Length)..];
        if (base64.Length == 0)
            return null;

        // Strip whitespace some clients insert into long data URLs.
        var clean = new StringBuilder(base64.Length);
        foreach (var ch in base64)
        {
            if (!char.IsWhiteSpace(ch))
                clean.Append(ch);
        }
        return clean.Length == 0 ? null : (contentType, clean.ToString());
    }
}
