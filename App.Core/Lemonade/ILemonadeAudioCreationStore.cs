namespace App.Core.Lemonade;

/// <summary>
/// Stable Gallery album used for automatically saved Lemonade audio clips.
/// </summary>
public static class LemonadeAudioCreationDefaults
{
    public const string AlbumId = "lemonade-audio";
    public const string AlbumTitle = "Audio";
}

/// <summary>
/// Persists generated WAV clips into the on-device Gallery so the audio can be
/// replayed, downloaded, synced, and moved like any other Gallery item.
/// </summary>
public interface ILemonadeAudioCreationStore
{
    Task<LemonadeAudioCreationResult> SaveAsync(
        LemonadeAudioCreationRequest request,
        CancellationToken ct = default);
}

public sealed record LemonadeAudioCreationRequest(
    byte[] AudioBytes,
    string FileName,
    string? Model = null,
    string? Prompt = null,
    string? Kind = null);

public sealed record LemonadeAudioCreationResult(
    bool Success,
    string? AlbumId = null,
    string? ImageId = null,
    string? Error = null)
{
    public static LemonadeAudioCreationResult Fail(string error) => new(false, Error: error);

    public static LemonadeAudioCreationResult Ok(string albumId, string imageId) =>
        new(true, AlbumId: albumId, ImageId: imageId);
}
