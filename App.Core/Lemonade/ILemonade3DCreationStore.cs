namespace App.Core.Lemonade;

/// <summary>
/// Stable Gallery album used for automatically saved Lemonade 3D results.
/// </summary>
public static class Lemonade3DCreationDefaults
{
    public const string AlbumId = "lemonade-3d-models";
    public const string AlbumTitle = "3D Models";
}

/// <summary>
/// Persists generated GLB meshes into the on-device Gallery so closing the
/// 3D dialog (or forgetting to download) does not lose the result.
/// </summary>
public interface ILemonade3DCreationStore
{
    Task<Lemonade3DCreationResult> SaveAsync(
        Lemonade3DCreationRequest request,
        CancellationToken ct = default);
}

public sealed record Lemonade3DCreationRequest(
    byte[] GlbBytes,
    string FileName,
    string? SourceImageBase64 = null,
    string? SourceContentType = null,
    string? ThumbnailBase64 = null,
    string? Model = null);

public sealed record Lemonade3DCreationResult(
    bool Success,
    string? AlbumId = null,
    string? ImageId = null,
    string? Error = null)
{
    public static Lemonade3DCreationResult Fail(string error) => new(false, Error: error);

    public static Lemonade3DCreationResult Ok(string albumId, string imageId) =>
        new(true, AlbumId: albumId, ImageId: imageId);
}
