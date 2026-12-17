namespace App.Core.Lemonade;

/// <summary>
/// Starts a Lemonade video job, polls it, buffers the finished clip for the chat
/// player, and auto-saves it to Creations → Videos. Shared by the
/// <c>lemonade_generate_video</c> chat tool and the image-to-video dialog.
/// </summary>
public interface ILemonadeVideoGenerator
{
    Task<LemonadeVideoGenerationOutcome> GenerateAsync(
        LemonadeVideoGenerationRequest request,
        IProgress<string>? progress = null,
        CancellationToken ct = default);
}

public sealed record LemonadeVideoGenerationRequest(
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
    string Source = "lemonade_generate_video");

public sealed record LemonadeVideoGenerationOutcome(
    bool Success,
    string? Error = null,
    byte[]? Bytes = null,
    string? ContentType = null,
    string? Extension = null,
    string? FileName = null,
    string? Prompt = null,
    string? Model = null,
    double Duration = 0,
    bool SavedToCreations = false,
    string? SavedNote = null,
    string? ArtifactId = null,
    string? GalleryAlbumId = null,
    string? GalleryImageId = null)
{
    public static LemonadeVideoGenerationOutcome Fail(string error) => new(false, Error: error);
}
