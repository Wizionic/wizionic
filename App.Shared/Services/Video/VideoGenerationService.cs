using App.Core.Cloud;
using App.Core.Lemonade;
using App.Core.Storage;
using App.Core.Tools;
using App.Core.Video;
using App.Shared.Services.Cloud;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace App.Shared.Services.Video;

/// <summary>
/// Runs a video job on the selected profile/local or cloud backend and owns the
/// shared poster → chat attachment → Creations → Videos save pipeline.
/// </summary>
public sealed class VideoGenerationService : IVideoGenerationService
{
    private readonly IVideoModelCatalog _catalog;
    private readonly ILemonadeVideoService _lemonadeVideo;
    private readonly ICloudVideoService _cloudVideo;
    private readonly IConversationMediaBuffer _media;
    private readonly IServiceProvider _services;
    private readonly IServiceScopeFactory _scopeFactory;

    public VideoGenerationService(
        IVideoModelCatalog catalog,
        ILemonadeVideoService lemonadeVideo,
        ICloudVideoService cloudVideo,
        IConversationMediaBuffer media,
        IServiceProvider services,
        IServiceScopeFactory scopeFactory)
    {
        _catalog = catalog;
        _lemonadeVideo = lemonadeVideo;
        _cloudVideo = cloudVideo;
        _media = media;
        _services = services;
        _scopeFactory = scopeFactory;
    }

    public async Task<VideoGenerationOutcome> GenerateAsync(
        VideoGenerationRequest request,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var prompt = (request.Prompt ?? "").Trim();
        var image = NormalizeBase64(request.ImageBase64);
        if (prompt.Length == 0 && image.Length == 0)
            return VideoGenerationOutcome.Fail("Describe the video, or choose an image to animate.");

        var option = string.IsNullOrWhiteSpace(request.Model)
            ? _catalog.DefaultModel
            : _catalog.FindModel(request.Model);
        if (option == null)
        {
            return VideoGenerationOutcome.Fail(string.IsNullOrWhiteSpace(request.Model)
                ? "No video model is available. Install a Lemonade video model or add a cloud video model in Cloud providers, then choose it in the profile Video slot."
                : $"The selected video model “{request.Model.Trim()}” is not available. Refresh it in Cloud providers or Lemonade, or choose another model.");
        }

        if (image.Length > 0 && !option.SupportsImageToVideo)
        {
            return VideoGenerationOutcome.Fail(
                "The selected video model does not accept a start image. Choose an image-to-video model " +
                "in the profile or ask for text-to-video instead.");
        }

        var duration = request.DurationSeconds is > 0 ? request.DurationSeconds.Value : 4;
        duration = Math.Clamp(duration, 1, 20);
        var effectivePrompt = prompt.Length == 0 ? "Animate the image." : prompt;

        byte[]? cloudImageBytes = null;
        if (option.Source == VideoModelSource.Cloud && image.Length > 0)
        {
            try
            {
                cloudImageBytes = Convert.FromBase64String(image);
            }
            catch
            {
                return VideoGenerationOutcome.Fail("The start image is not valid base64 data.");
            }
        }

        VideoBackendResult backend;
        if (option.Source == VideoModelSource.Cloud)
        {
            backend = await GenerateCloudAsync(option, request, effectivePrompt, duration, cloudImageBytes, progress, ct);
        }
        else
        {
            backend = await GenerateLemonadeAsync(option, request, effectivePrompt, duration, image.Length > 0 ? image : null, progress, ct);
        }

        if (!backend.Success || backend.Bytes is not { Length: > 0 })
            return VideoGenerationOutcome.Fail(backend.Error ?? "unknown error");

        var bytes = backend.Bytes;
        var contentType = string.IsNullOrWhiteSpace(backend.ContentType)
            ? (option.Source == VideoModelSource.Cloud ? "video/mp4" : "video/webm")
            : backend.ContentType;
        var extension = string.IsNullOrWhiteSpace(backend.Extension)
            ? (option.Source == VideoModelSource.Cloud ? "mp4" : "webm")
            : backend.Extension;
        var prefix = option.Source == VideoModelSource.Cloud ? "cloud-video" : "lemonade-video";
        var fileName = $"{prefix}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.{extension}";
        var actualDuration = backend.Duration ?? duration;
        var resultModel = string.IsNullOrWhiteSpace(backend.Model) ? option.ModelName : backend.Model;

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
                    Model: resultModel,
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

        return new VideoGenerationOutcome(
            true,
            Bytes: bytes,
            ContentType: contentType,
            Extension: extension,
            FileName: fileName,
            Prompt: prompt,
            Model: resultModel,
            ProviderLabel: option.ProviderLabel,
            Duration: actualDuration,
            SavedToCreations: galleryAlbumId is not null && galleryImageId is not null,
            SavedNote: savedNote,
            ArtifactId: artifactId,
            GalleryAlbumId: galleryAlbumId,
            GalleryImageId: galleryImageId,
            ThumbnailBase64: poster);
    }

    private async Task<VideoBackendResult> GenerateLemonadeAsync(
        VideoModelOption option,
        VideoGenerationRequest request,
        string prompt,
        int duration,
        string? image,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        LemonadeVideoStartResult start;
        try
        {
            start = await _lemonadeVideo.StartAsync(new LemonadeVideoRequest(
                Prompt: prompt,
                Model: option.ModelName,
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
            return VideoBackendResult.Fail("Video generation was cancelled.");
        }

        if (!start.Success || string.IsNullOrWhiteSpace(start.Id))
            return VideoBackendResult.Fail(start.Error ?? "unknown error");

        progress?.Report($"job {start.Id} ({start.Status ?? "queued"})");

        LemonadeVideoResult result;
        try
        {
            result = await _lemonadeVideo.WaitAsync(start.Id, progress, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            try { await _lemonadeVideo.CancelAsync(start.Id, CancellationToken.None); } catch { /* job may already be done */ }
            return VideoBackendResult.Fail("Video generation was cancelled.");
        }

        if (!result.Success || result.Bytes is not { Length: > 0 })
            return VideoBackendResult.Fail(result.Error ?? "unknown error");

        return VideoBackendResult.Ok(
            result.Bytes,
            result.ContentType,
            result.Extension,
            result.Model ?? option.ModelName,
            result.Duration ?? duration);
    }

    private async Task<VideoBackendResult> GenerateCloudAsync(
        VideoModelOption option,
        VideoGenerationRequest request,
        string prompt,
        int duration,
        byte[]? imageBytes,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(option.ProviderId))
            return VideoBackendResult.Fail("Cloud video model has no provider configured.");

        var size = request.Width is > 0 && request.Height is > 0
            ? CloudVideoRoutes.NormalizeSize($"{request.Width.Value}x{request.Height.Value}")
            : CloudVideoRoutes.DefaultSize;

        CloudVideoStartResult start;
        try
        {
            start = await _cloudVideo.StartAsync(new CloudVideoStartRequest(
                ProviderId: option.ProviderId,
                Model: option.ModelName,
                Prompt: prompt,
                Seconds: duration,
                Size: size,
                ImageBytes: imageBytes), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return VideoBackendResult.Fail("Video generation was cancelled.");
        }

        if (!start.Success || string.IsNullOrWhiteSpace(start.Id))
            return VideoBackendResult.Fail(start.Error ?? "unknown error");

        progress?.Report($"job {start.Id} ({start.Status ?? "queued"})");

        CloudVideoResult result;
        try
        {
            result = await _cloudVideo.WaitAsync(option.ProviderId, start.Id, progress, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            try { await _cloudVideo.CancelAsync(option.ProviderId, start.Id, CancellationToken.None); } catch { /* best effort */ }
            return VideoBackendResult.Fail("Video generation was cancelled.");
        }

        if (!result.Success || result.Bytes is not { Length: > 0 })
            return VideoBackendResult.Fail(result.Error ?? "unknown error");

        return VideoBackendResult.Ok(
            result.Bytes,
            result.ContentType ?? "video/mp4",
            result.Extension ?? "mp4",
            result.Model ?? option.ModelName,
            result.Duration ?? duration);
    }

    private static string NormalizeBase64(string? raw)
    {
        var value = (raw ?? "").Trim();
        var comma = value.IndexOf(',');
        if (value.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma > 0)
            value = value[(comma + 1)..];
        if (value.Contains('\n') || value.Contains('\r') || value.Contains(' '))
            value = value.Replace("\r", "").Replace("\n", "").Replace(" ", "");
        return value;
    }

    private sealed record VideoBackendResult(
        bool Success,
        byte[]? Bytes = null,
        string? ContentType = null,
        string? Extension = null,
        string? Model = null,
        double? Duration = null,
        string? Error = null)
    {
        public static VideoBackendResult Ok(
            byte[] bytes,
            string? contentType,
            string? extension,
            string? model,
            double duration) =>
            new(true, Bytes: bytes, ContentType: contentType, Extension: extension, Model: model, Duration: duration);

        public static VideoBackendResult Fail(string error) => new(false, Error: error);
    }
}
