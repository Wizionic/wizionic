using System.Text;

namespace App.Core.Speech;

/// <summary>
/// Normalizes speech/audio MIME types and file extensions so generated clips are
/// saved and downloaded with the bytes' real format.
/// </summary>
public static class AudioFileFormats
{
    public static string NormalizeContentType(string? contentType, string? fallbackFormat = null)
    {
        var ct = (contentType ?? "").Trim().ToLowerInvariant();
        var semi = ct.IndexOf(';');
        if (semi > 0)
            ct = ct[..semi].Trim();

        return ct switch
        {
            "audio/wav" or "audio/x-wav" or "audio/wave" or "audio/vnd.wave" => "audio/wav",
            "audio/mpeg" or "audio/mp3" or "audio/mpeg3" or "audio/x-mpeg" => "audio/mpeg",
            "audio/ogg" or "audio/vorbis" => "audio/ogg",
            "audio/opus" => "audio/opus",
            "audio/webm" => "audio/webm",
            "audio/mp4" or "audio/m4a" or "audio/x-m4a" => "audio/mp4",
            "audio/flac" or "audio/x-flac" => "audio/flac",
            "audio/pcm" or "audio/l16" => "audio/pcm",
            _ when ct.StartsWith("audio/", StringComparison.Ordinal) => ct,
            _ => FormatContentType(fallbackFormat)
        };
    }

    public static string ExtensionForContentType(string? contentType, string? fallbackFormat = null)
    {
        var ct = NormalizeContentType(contentType, fallbackFormat);
        return ct switch
        {
            "audio/wav" => "wav",
            "audio/mpeg" => "mp3",
            "audio/ogg" => "ogg",
            "audio/opus" => "opus",
            "audio/webm" => "webm",
            "audio/mp4" => "m4a",
            "audio/flac" => "flac",
            "audio/pcm" => "pcm",
            _ => ExtensionForFormat(fallbackFormat)
        };
    }

    public static string ExtensionForFormat(string? format) =>
        (format ?? "").Trim().ToLowerInvariant() switch
        {
            "wav" or "wave" => "wav",
            "mp3" or "mpeg" => "mp3",
            "ogg" => "ogg",
            "opus" => "opus",
            "webm" => "webm",
            "m4a" or "mp4" => "m4a",
            "flac" => "flac",
            "pcm" => "pcm",
            _ => "mp3"
        };

    public static string BuildVoiceoverFileName(
        string? voice,
        string? model,
        string? contentType,
        DateTime utcNow)
    {
        var ext = ExtensionForContentType(contentType, "wav");
        return $"voiceover-{FileSegment(voice, "default")}-{FileSegment(model, "tts")}-{utcNow:yyyyMMdd-HHmmss}.{ext}";
    }

    public static string BuildVoiceoverResultText(string selectionLabel, string fileName, string savedNote)
    {
        savedNote = string.IsNullOrWhiteSpace(savedNote) ? "" : savedNote.Trim() + " ";
        return $"OK: voiceover generated using {selectionLabel}. File name: {fileName}. {savedNote}" +
               "The audio is attached to this chat with a player and Download button " +
               "(do not re-output audio data; report the exact file name above).";
    }

    private static string FormatContentType(string? format) =>
        (format ?? "").Trim().ToLowerInvariant() switch
        {
            "wav" or "wave" => "audio/wav",
            "mp3" or "mpeg" => "audio/mpeg",
            "ogg" => "audio/ogg",
            "opus" => "audio/opus",
            "webm" => "audio/webm",
            "m4a" or "mp4" => "audio/mp4",
            "flac" => "audio/flac",
            "pcm" => "audio/pcm",
            _ => "audio/mpeg"
        };

    private static string FileSegment(string? raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;

        var sb = new StringBuilder();
        foreach (var ch in raw.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.')
                sb.Append(ch);
            else if (char.IsWhiteSpace(ch) || ch is '/' or '\\' or ':')
                sb.Append('-');

            if (sb.Length >= 28)
                break;
        }

        var result = sb.ToString().Trim('-', '.', '_');
        return string.IsNullOrEmpty(result) ? fallback : result;
    }
}

/// <summary>Shared text limit for one speech synthesis request (Lemonade and cloud).</summary>
public static class SpeechSynthesisLimits
{
    public const int MaxCharacters = 4000;
}
