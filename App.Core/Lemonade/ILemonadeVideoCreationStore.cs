namespace App.Core.Lemonade;

/// <summary>
/// Stable Gallery album used for automatically saved Lemonade videos.
/// </summary>
public static class LemonadeVideoCreationDefaults
{
    public const string AlbumId = "lemonade-videos";
    public const string AlbumTitle = "Videos";
}

/// <summary>
/// Persists generated video clips into the on-device Gallery so they can be
/// replayed, downloaded, synced, and moved like other Gallery items.
/// </summary>
public interface ILemonadeVideoCreationStore
{
    Task<LemonadeVideoCreationResult> SaveAsync(
        LemonadeVideoCreationRequest request,
        CancellationToken ct = default);
}

public sealed record LemonadeVideoCreationRequest(
    byte[] VideoBytes,
    string FileName,
    string ContentType,
    string? Model = null,
    string? Prompt = null,
    double? Duration = null,
    string? ThumbnailBase64 = null);

public sealed record LemonadeVideoCreationResult(
    bool Success,
    string? AlbumId = null,
    string? ImageId = null,
    string? Error = null)
{
    public static LemonadeVideoCreationResult Fail(string error) => new(false, Error: error);

    public static LemonadeVideoCreationResult Ok(string albumId, string imageId) =>
        new(true, AlbumId: albumId, ImageId: imageId);
}
