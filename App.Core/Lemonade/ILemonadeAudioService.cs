namespace App.Core.Lemonade;

/// <summary>
/// Client for Lemonade <c>POST /v1/audio/generations</c>: text-to-music and
/// text-to-sound-effect. The backend returns WAV audio.
/// </summary>
public interface ILemonadeAudioService
{
    /// <summary>True when at least one Lemonade model has the <c>audio-generation</c> label.</summary>
    bool IsAvailable { get; }

    IReadOnlyList<string> ModelNames { get; }

    /// <summary>ACE-Step / music-capable model, else the first audio model.</summary>
    string? DefaultMusicModel { get; }

    /// <summary>ThinkSound / sound-effect-capable model, else the first audio model.</summary>
    string? DefaultSfxModel { get; }

    bool HasMusicModel { get; }
    bool HasSfxModel { get; }

    string? GetModelLabel(string model);

    Task<LemonadeAudioResult> GenerateAsync(
        LemonadeAudioRequest request,
        IProgress<string>? progress = null,
        CancellationToken ct = default);
}

public sealed record LemonadeAudioRequest(
    string Prompt,
    string? Model = null,
    string? Lyrics = null,
    string? VocalLanguage = null,
    double? Duration = null,
    int? Steps = null,
    double? Cfg = null,
    long? Seed = null,
    string ResponseFormat = "wav");

public sealed record LemonadeAudioResult(
    bool Success,
    byte[]? AudioBytes = null,
    string? ContentType = null,
    string? Model = null,
    string? Error = null)
{
    public static LemonadeAudioResult Fail(string error) => new(false, Error: error);

    public string? ToBase64() =>
        AudioBytes is { Length: > 0 } ? Convert.ToBase64String(AudioBytes) : null;
}
