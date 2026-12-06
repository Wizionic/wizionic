namespace App.Core.Lemonade;

/// <summary>
/// Client for Lemonade <c>POST /v1/3d/generations</c>: image-to-mesh (GLB/STL/OBJ).
/// </summary>
public interface ILemonade3DService
{
    /// <summary>True when at least one Lemonade model has the <c>3d</c> label.</summary>
    bool IsAvailable { get; }

    IReadOnlyList<string> ModelNames { get; }

    string? DefaultModel { get; }

    string? GetModelLabel(string model);

    /// <summary>TheNoise/Hunyuan3D can return STL/OBJ; TRELLIS is GLB only.</summary>
    bool SupportsGeometryExport(string? model);

    Task<Lemonade3DResult> GenerateAsync(
        Lemonade3DRequest request,
        IProgress<string>? progress = null,
        CancellationToken ct = default);
}

public sealed record Lemonade3DRequest(
    string ImageBase64,
    string? Model = null,
    int? Resolution = null,
    string? BgRemoval = null,
    string? Uv = null,
    int? OctreeResolution = null,
    double? Triangles = null,
    int? Steps = null,
    long? Seed = null,
    string OutputFormat = "glb");

public sealed record Lemonade3DResult(
    bool Success,
    byte[]? Bytes = null,
    string? ContentType = null,
    string? Extension = null,
    string? Model = null,
    string? Error = null)
{
    public static Lemonade3DResult Fail(string error) => new(false, Error: error);

    public string? ToBase64() =>
        Bytes is { Length: > 0 } ? Convert.ToBase64String(Bytes) : null;
}
