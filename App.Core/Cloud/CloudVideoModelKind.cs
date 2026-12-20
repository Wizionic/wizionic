namespace App.Core.Cloud;

/// <summary>
/// Name-based fallbacks for cloud video models until provider metadata marks them.
/// Manual Video toggles in the cloud model editor remain authoritative.
/// </summary>
public static class CloudVideoModelKind
{
    private static readonly string[] KnownVideoPrefixes =
    [
        "wan",
        "happywan",
        "seedance",
        "veo",
        "sora",
        "vidu",
        "hailuo",
        "pixverse",
        "runway",
        "luma",
        "ray2",
        "ray-",
        "cogvideo",
        "mochi",
        "ltx-video",
        "hunyuan-video"
    ];

    private static readonly string[] KnownVideoFragments =
    [
        "image-to-video",
        "text-to-video",
        "video-generation",
        "video-gen",
        "-i2v",
        "-t2v",
        "i2v-",
        "t2v-"
    ];

    public static string BareName(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId))
            return "";

        if (CloudModelId.TryParse(modelId, out _, out var name))
            return name.Trim();

        var trimmed = modelId.Trim();
        if (trimmed.StartsWith("lemonade/", StringComparison.OrdinalIgnoreCase))
            return trimmed["lemonade/".Length..].Trim();

        var slash = trimmed.LastIndexOf('/');
        return slash >= 0 && slash < trimmed.Length - 1 ? trimmed[(slash + 1)..].Trim() : trimmed;
    }

    private static readonly string[] NonVideoRoleTokens =
    [
        "tts",
        "speech",
        "whisper",
        "transcri",
        "image",
        "edit",
        "embed",
        "rerank",
        "identify_face"
    ];

    public static bool IsLikelyVideoName(string? modelId)
    {
        var name = BareName(modelId).ToLowerInvariant();
        if (name.Length == 0)
            return false;

        // Explicit video role words win over vendor family prefixes.
        if (name.Contains("video", StringComparison.Ordinal)
            && !name.Contains("video-understanding", StringComparison.Ordinal))
        {
            return true;
        }

        if (KnownVideoFragments.Any(f => name.Contains(f, StringComparison.Ordinal)))
            return true;

        // FLUX 3 video models are sometimes listed beside FLUX 3.x image models.
        if (name == "flux-3"
            || (name.StartsWith("flux-3-", StringComparison.Ordinal)
                || name.StartsWith("flux-3.", StringComparison.Ordinal))
               && !name.Contains("image", StringComparison.Ordinal)
               && !name.Contains("edit", StringComparison.Ordinal))
        {
            return true;
        }

        // Kling (and similar mixed vendors) include TTS, image, and lip-sync
        // endpoints; never blanket-classify them as video when an explicit
        // other role is named.
        if (NonVideoRoleTokens.Any(token => HasToken(name, token)))
            return false;

        if (KnownVideoPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal)))
            return true;

        // Kling's remaining API models are predominantly video-generation tasks.
        return name.StartsWith("kling", StringComparison.Ordinal);
    }

    private static bool HasToken(string lower, string token)
    {
        var index = 0;
        while ((index = lower.IndexOf(token, index, StringComparison.Ordinal)) >= 0)
        {
            var before = index == 0 || !char.IsLetterOrDigit(lower[index - 1]);
            var end = index + token.Length;
            var after = end == lower.Length || !char.IsLetterOrDigit(lower[end]);
            if (before && after)
                return true;
            index = end;
        }

        return false;
    }

    /// <summary>
    /// Cloud video APIs generally accept a reference image on most models. Avoid
    /// offering it for ids that explicitly mark text-to-video only.
    /// </summary>
    public static bool SupportsImageToVideo(string? modelId)
    {
        var name = BareName(modelId).ToLowerInvariant();
        if (name.Length == 0)
            return false;

        if (name.Contains("image-to-video", StringComparison.Ordinal)
            || name.Contains("-i2v", StringComparison.Ordinal)
            || name.Contains("i2v-", StringComparison.Ordinal)
            || name.Contains("i2v", StringComparison.Ordinal)
            || name.Contains("first-last", StringComparison.Ordinal))
        {
            return true;
        }

        if (name.Contains("text-to-video", StringComparison.Ordinal)
            || name.Contains("-t2v", StringComparison.Ordinal)
            || name.Contains("t2v-", StringComparison.Ordinal)
            || name.EndsWith("t2v", StringComparison.Ordinal))
        {
            return false;
        }

        // Most hosted video models (Wan, Seedance, Veo, Kling, etc.) are multimodal.
        // Let the provider validate instead of hardcoding per-vendor input support.
        return true;
    }
}
