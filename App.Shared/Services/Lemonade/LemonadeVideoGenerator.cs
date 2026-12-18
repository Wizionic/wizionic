using App.Core.Lemonade;
using App.Core.Storage;
using App.Core.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace App.Shared.Services.Lemonade;

public sealed class LemonadeVideoGenerator : ILemonadeVideoGenerator
{
    private readonly ILemonadeVideoService _video;
    private readonly IConversationMediaBuffer _media;
    private readonly IServiceProvider _services;
    private readonly IServiceScopeFactory _scopeFactory;

    public LemonadeVideoGenerator(
        ILemonadeVideoService video,
        IConversationMediaBuffer media,
        IServiceProvider services,
        IServiceScopeFactory scopeFactory)
    {
        _video = video;
        _media = media;
        _services = services;
        _scopeFactory = scopeFactory;
    }

    public async Task<LemonadeVideoGenerationOutcome> GenerateAsync(
        LemonadeVideoGenerationRequest request,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var prompt = (request.Prompt ?? "").Trim();
        var image = string.IsNullOrWhiteSpace(request.ImageBase64) ? null : request.ImageBase64.Trim();
        if (prompt.Length == 0 && image is null)
            return LemonadeVideoGenerationOutcome.Fail("Describe the video, or choose an image to animate.");

        var model = string.IsNullOrWhiteSpace(request.Model) ? _video.DefaultModel : request.Model.Trim();
        if (string.IsNullOrWhiteSpace(model))
        {
            return LemonadeVideoGenerationOutcome.Fail(
                "No Lemonade video model is available. Install a video model on the Lemonade page, then refresh models.");
        }

        if (image is not null && !_video.SupportsImageToVideo(model))
        {
            return LemonadeVideoGenerationOutcome.Fail(
                "The selected video model does not accept a start image. Choose an image-to-video model " +
                "in the profile or ask for text-to-video instead.");
        }

        var duration = request.DurationSeconds is > 0 ? request.DurationSeconds.Value : 4;
        duration = Math.Clamp(duration, 1, 20);

        LemonadeVideoStartResult start;
        try
        {
            start = await _video.StartAsync(new LemonadeVideoRequest(
                Prompt: prompt.Length == 0 ? "Animate the image." : prompt,
                Model: model,
                NegativePrompt: request.NegativePrompt,
                ImageBase64: image,
                Duration: duration,
                Fps: request.Fps,
                Width: request.Width,
                Height: request.Height,
                Steps: request.Steps,
                Seed: request.Seed,
                OutputFormat: request.OutputFormat), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return LemonadeVideoGenerationOutcome.Fail("Video generation was cancelled.");
        }

        if (!start.Success || string.IsNullOrWhiteSpace(start.Id))
            return LemonadeVideoGenerationOutcome.Fail(start.Error ?? "unknown error");

        progress?.Report($"job {start.Id} ({start.Status ?? "queued"})");

        LemonadeVideoResult result;
        try
        {
            result = await _video.WaitAsync(start.Id, progress, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            try { await _video.CancelAsync(start.Id, CancellationToken.None); } catch { /* job may already be done */ }
            return LemonadeVideoGenerationOutcome.Fail("Video generation was cancelled.");
        }

        var bytes = result.Bytes;
        if (!result.Success || bytes is not { Length: > 0 })
            return LemonadeVideoGenerationOutcome.Fail(result.Error ?? "unknown error");

        var contentType = string.IsNullOrWhiteSpace(result.ContentType) ? "video/webm" : result.ContentType;
        var extension = string.IsNullOrWhiteSpace(result.Extension) ? "webm" : result.Extension;
        var fileName = $"lemonade-video-{DateTime.UtcNow:yyyyMMdd-HHmmss}.{extension}";
        var actualDuration = result.Duration ?? duration;

        string? poster = null;
        string savedNote;
        string? galleryAlbumId = null;
        string? galleryImageId = null;
        using var scope = AppEnvironment.IsMaui
            ? _scopeFactory.CreateScope()
            : null;
        var provider = scope?.ServiceProvider ?? _services;

        try
        {
            var js = provider.GetRequiredService<IJSRuntime>();
            poster = await js.InvokeAsync<string?>(
                "galleryVideoPosterFromBase64",
                Convert.ToBase64String(bytes),
                contentType,
                480);
        }
        catch
        {
            // Poster frames are optional; keep the icon fallback.
        }

        try
        {
            if (request.PersistToCreations)
            {
                var store = provider.GetRequiredService<ILemonadeVideoCreationStore>();
                var saved = await store.SaveAsync(new LemonadeVideoCreationRequest(
                    VideoBytes: bytes,
                    FileName: fileName,
                    ContentType: contentType,
                    Model: result.Model,
                    Prompt: prompt,
                    Duration: actualDuration,
                    ThumbnailBase64: poster), ct);

                if (saved.Success)
                {
                    galleryAlbumId = saved.AlbumId;
                    galleryImageId = saved.ImageId;
                }

                savedNote = saved.Success
                    ? "Saved to Creations → Videos."
                    : "Could not save to Creations: " + (saved.Error ?? "unknown error") + ".";
            }
            else
            {
                savedNote = "Available in this chat and under Creations → Videos until the chat is deleted.";
            }
        }
        catch (Exception ex)
        {
            savedNote = "Could not save to Creations: " + ex.Message + ".";
        }

        string? artifactId = null;
        if (!request.PersistToCreations && !string.IsNullOrWhiteSpace(request.ConversationId))
        {
            artifactId = _media.AddArtifact(
                request.ConversationId,
                Convert.ToBase64String(bytes),
                contentType,
                fileName,
                request.Source,
                galleryAlbumId,
                galleryImageId,
                poster);
        }

        return new LemonadeVideoGenerationOutcome(
            true,
            Bytes: bytes,
            ContentType: contentType,
            Extension: extension,
            FileName: fileName,
            Prompt: prompt,
            Model: result.Model,
            Duration: actualDuration,
            SavedToCreations: galleryAlbumId is not null && galleryImageId is not null,
            SavedNote: savedNote,
            ArtifactId: artifactId,
            GalleryAlbumId: galleryAlbumId,
            GalleryImageId: galleryImageId,
            ThumbnailBase64: poster);
    }
}
