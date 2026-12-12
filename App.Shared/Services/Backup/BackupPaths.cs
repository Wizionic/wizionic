using System.Text;

namespace App.Shared.Services.Backup;

/// <summary>Folder/file naming and content-type helpers for backup runs.</summary>
public static class BackupPaths
{
    private static readonly char[] Invalid = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    public static string RunFolderName(DateTimeOffset localNow, string? label = null)
    {
        var name = "Wizionic Backup " + localNow.ToString("yyyy-MM-dd HH-mm-ss");
        if (!string.IsNullOrWhiteSpace(label))
            name += " " + Slug(label, 40);
        return name;
    }

    public static string UniqueName(string baseName, Func<string, bool> exists)
    {
        if (!exists(baseName))
            return baseName;

        for (var i = 2; i < 10_000; i++)
        {
            var candidate = $"{baseName} ({i})";
            if (!exists(candidate))
                return candidate;
        }

        return baseName + " " + Guid.NewGuid().ToString("N")[..8];
    }

    public static string Slug(string? value, int max = 60)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "untitled";

        var sb = new StringBuilder(value.Length);
        var lastDash = false;
        foreach (var ch in value.Trim())
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(ch);
                lastDash = false;
            }
            else if (!lastDash && sb.Length > 0)
            {
                sb.Append('-');
                lastDash = true;
            }

            if (sb.Length >= max)
                break;
        }

        var result = sb.ToString().Trim('-', '.', ' ');
        return string.IsNullOrWhiteSpace(result) ? "untitled" : result;
    }

    public static string SafeFileSegment(string? value)
    {
        var name = Slug(value, 80);
        foreach (var ch in Invalid)
            name = name.Replace(ch, '-');
        return name.Trim('-') is { Length: > 0 } trimmed ? trimmed : "untitled";
    }

    public static string ExtensionForContentType(string? contentType, string? fallbackName = null)
    {
        var type = (contentType ?? "").Split(';')[0].Trim().ToLowerInvariant();
        var fromType = type switch
        {
            "image/png" => ".png",
            "image/jpeg" or "image/jpg" => ".jpg",
            "image/gif" => ".gif",
            "image/webp" => ".webp",
            "image/svg+xml" => ".svg",
            "image/avif" => ".avif",
            "image/bmp" => ".bmp",
            "audio/webm" => ".webm",
            "audio/ogg" => ".ogg",
            "audio/mpeg" or "audio/mp3" => ".mp3",
            "audio/wav" or "audio/x-wav" => ".wav",
            "audio/mp4" or "audio/m4a" => ".m4a",
            "video/mp4" => ".mp4",
            "video/webm" => ".webm",
            "model/gltf-binary" => ".glb",
            "application/pdf" => ".pdf",
            _ => null
        };
        if (fromType is not null)
            return fromType;

        var extension = string.IsNullOrWhiteSpace(fallbackName) ? null : Path.GetExtension(fallbackName);
        return string.IsNullOrWhiteSpace(extension) ? ".bin" : extension.ToLowerInvariant();
    }

    public static string RelativeFrom(string fromFolder, string target)
    {
        var from = fromFolder.Replace('\\', '/').Trim('/');
        var to = target.Replace('\\', '/').Trim('/');
        if (from.Length == 0)
            return to;

        var fromParts = from.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var toParts = to.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var common = 0;
        while (common < fromParts.Length && common < toParts.Length &&
               string.Equals(fromParts[common], toParts[common], StringComparison.Ordinal))
            common++;

        var ups = Enumerable.Repeat("..", fromParts.Length - common);
        return string.Join('/', ups.Concat(toParts.Skip(common)));
    }

    public static string Bytes(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024d).ToString("0.#") + " KB";
        if (bytes < 1024L * 1024 * 1024) return (bytes / (1024d * 1024)).ToString("0.#") + " MB";
        return (bytes / (1024d * 1024 * 1024)).ToString("0.##") + " GB";
    }
}
