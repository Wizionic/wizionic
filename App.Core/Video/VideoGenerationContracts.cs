namespace App.Core.Video;

public enum VideoModelSource
{
    Lemonade,
    Cloud
}

/// <summary>
/// A selectable video model. <see cref="CatalogId"/> is the profile slot value:
/// <c>lemonade/{model}</c> or <c>cloud/{provider}/{model}</c>.
/// </summary>
public sealed record VideoModelOption(
    string CatalogId,
    string ModelName,
    string Label,
    string ProviderLabel,
    VideoModelSource Source,
    string? ProviderId,
    bool SupportsImageToVideo)
{
    public string DisplayLabel =>
        string.IsNullOrWhiteSpace(ProviderLabel)
            ? Label
            : $"{ProviderLabel} · {Label}";
}

public interface IVideoModelCatalog
{
    IReadOnlyList<VideoModelOption> Models { get; }

    IReadOnlyList<VideoModelOption> ImageToVideoModels { get; }

    bool HasModels { get; }

    bool HasImageToVideoModels { get; }

    /// <summary>Profile Video slot model when it resolves, otherwise the first available model.</summary>
    VideoModelOption? DefaultModel { get; }

    /// <summary>The profile Video slot model only, when it resolves to an available model.</summary>
    VideoModelOption? ProfileModel { get; }

    VideoModelOption? FindModel(string? catalogIdOrModel);

    string? GetModelLabel(string? catalogIdOrModel);
}

public interface IVideoGenerationService
{
    Task<VideoGenerationOutcome> GenerateAsync(
        VideoGenerationRequest request,
        IProgress<string>? progress = null,
        CancellationToken ct = default);
}

public sealed record VideoGenerationRequest(
    string ConversationId,
    string Prompt,
    string? ImageBase64 = null,
    string? Model = null,
    string? NegativePrompt = null,
    int? DurationSeconds = null,
    int? Fps = null,
    int? Width = null,
    int? Height = null,
    int? Steps = null,
    long? Seed = null,
    string? OutputFormat = null,
    string Source = "generate_video",
    bool PersistToCreations = false);

public sealed record VideoGenerationOutcome(
    bool Success,
    string? Error = null,
    byte[]? Bytes = null,
    string? ContentType = null,
    string? Extension = null,
    string? FileName = null,
    string? Prompt = null,
    string? Model = null,
    string? ProviderLabel = null,
    double Duration = 0,
    bool SavedToCreations = false,
    string? SavedNote = null,
    string? ArtifactId = null,
    string? GalleryAlbumId = null,
    string? GalleryImageId = null,
    string? ThumbnailBase64 = null)
{
    public static VideoGenerationOutcome Fail(string error) => new(false, Error: error);
}
