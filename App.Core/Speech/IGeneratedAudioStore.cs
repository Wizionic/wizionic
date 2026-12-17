namespace App.Core.Speech;

/// <summary>
/// Stable Gallery album for generated audio (music, sound effects, voiceovers).
/// The album id is kept from the original Lemonade audio feature so existing
/// clips stay in the same Creations → Audio album.
/// </summary>
public static class GeneratedAudioDefaults
{
    public const string AlbumId = "lemonade-audio";
    public const string AlbumTitle = "Audio";
}

/// <summary>
/// Persists generated audio into the on-device Gallery so it can be replayed,
/// downloaded, synced, and moved like any other Gallery item.
/// </summary>
public interface IGeneratedAudioStore
{
    Task<GeneratedAudioSaveResult> SaveAsync(
        GeneratedAudioSaveRequest request,
        CancellationToken ct = default);
}

public sealed record GeneratedAudioSaveRequest(
    byte[] AudioBytes,
    string FileName,
    string? ContentType = null,
    string? Model = null,
    string? Prompt = null,
    string? Kind = null);

public sealed record GeneratedAudioSaveResult(
    bool Success,
    string? AlbumId = null,
    string? ImageId = null,
    string? Error = null)
{
    public static GeneratedAudioSaveResult Fail(string error) => new(false, Error: error);

    public static GeneratedAudioSaveResult Ok(string albumId, string imageId) =>
        new(true, AlbumId: albumId, ImageId: imageId);
}
