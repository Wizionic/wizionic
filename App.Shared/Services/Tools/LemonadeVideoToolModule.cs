using System.ComponentModel;
using App.Core.Lemonade;
using App.Core.Storage;
using App.Core.Tools;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace App.Shared.Services.Tools;

/// <summary>
/// Native <c>lemonade_generate_video</c> tool. Starts a Lemonade video job, polls it,
/// buffers the clip for the chat player, and auto-saves it to Creations → Videos.
/// </summary>
public sealed class LemonadeVideoToolModule : IToolModule
{
    private readonly ILemonadeVideoService _video;
    private readonly IConversationMediaBuffer _media;
    private readonly IToolConversationContext _convoCtx;
    private readonly IToolExecutionTrace _trace;
    private readonly IServiceProvider _services;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IKeyStore _keyStore;

    public LemonadeVideoToolModule(
        ILemonadeVideoService video,
        IConversationMediaBuffer media,
        IToolConversationContext convoCtx,
        IToolExecutionTrace trace,
        IServiceProvider services,
        IServiceScopeFactory scopeFactory,
        IKeyStore keyStore)
    {
        _video = video;
        _media = media;
        _convoCtx = convoCtx;
        _trace = trace;
        _services = services;
        _scopeFactory = scopeFactory;
        _keyStore = keyStore;
    }

    public string ModuleName => "LemonadeVideo";

    public bool IsAvailable => _video.IsAvailable;

    public IReadOnlyList<AITool> GetTools()
    {
        if (!IsAvailable)
            return Array.Empty<AITool>();

        return
        [
            AIFunctionFactory.Create(GenerateVideoAsync,
                new AIFunctionFactoryOptions
                {
                    Name = "lemonade_generate_video",
                    Description =
                        "Generate a short video locally with Lemonade. Use for text-to-video or to animate an image. " +
                        "For “animate this image”, pass use_latest_image=true or the image's generation_id; " +
                        "for text-to-video, leave both empty. Generation runs as a job and can take minutes. " +
                        "The clip is shown in chat and saved to Creations → Videos. " +
                        "Returns a short artifact_id only (never re-output video data)."
                })
        ];
    }

    [Description("Generate a short video from text, an image, or both using the local Lemonade server.")]
    private async Task<string> GenerateVideoAsync(
        [Description("What happens in the video. Required for text-to-video; optional when animating an image.")] string? prompt = null,
        [Description("Optional generation_id of an earlier image in this chat to animate.")] string? generationId = null,
        [Description("Set true to animate the latest image in the chat. Leave null for text-to-video.")] bool? useLatestImage = null,
        [Description("Optional Lemonade video model name; defaults to the profile or first installed video model.")] string? model = null,
        [Description("Optional clip length in seconds (default 4, max 20).")] int? durationSeconds = null,
        [Description("Optional frames per second. Defaults to the model's own.")] int? fps = null,
        [Description("Optional output width in pixels. Defaults to the model's own.")] int? width = null,
        [Description("Optional output height in pixels. Defaults to the model's own.")] int? height = null,
        [Description("Optional sampling steps. Defaults to the model's own.")] int? steps = null,
        [Description("Optional random seed for reproducibility.")] long? seed = null,
        [Description("Optional description of what to avoid.")] string? negativePrompt = null,
        [Description("Optional output format: webm (default), mp4, webp, or avi when the model supports it.")] string? outputFormat = null,
        CancellationToken ct = default)
    {
        var convoId = _convoCtx.ConversationId ?? "_default";
        BufferedImage? source = null;
        var explicitImageRequest = !string.IsNullOrWhiteSpace(generationId)
                                  || useLatestImage == true
                                  || (useLatestImage is null
                                      && ContextualRequestRouter.MessageSuggestsImageToVideo(_convoCtx.LastUserMessage));
        var wantsImage = explicitImageRequest
                         || (useLatestImage is null && string.IsNullOrWhiteSpace(prompt));

        if (!string.IsNullOrWhiteSpace(generationId))
        {
            if (!_media.TryGetImage(convoId, generationId, out source) || source is null)
            {
                // Chat history can name an image from an earlier session; use the newest one.
                _trace.Record($"   ⚠️ generation_id={generationId} is not in this session; using the latest image.");
                _media.TryGetLatestImage(convoId, out source);
                if (source is null)
                {
                    _trace.Record($"   ❌ No image with generation_id={generationId} in this chat");
                    return $"No image with generation_id={generationId} was found in this chat. " +
                           "Attach an image or generate one first, then try again.";
                }
            }
        }
        else if (wantsImage)
        {
            _media.TryGetLatestImage(convoId, out source);
            if (source is null && explicitImageRequest)
                return "I need an image to animate. Attach an image or generate one first. " +
                       "For text-to-video, leave use_latest_image empty.";
        }

        if (source is null && string.IsNullOrWhiteSpace(prompt))
            return "Describe the video, or choose an image to animate.";

        var explicitModel = !string.IsNullOrWhiteSpace(model);
        var selectedModel = explicitModel ? model!.Trim() : _video.DefaultModel;
        if (string.IsNullOrWhiteSpace(selectedModel))
        {
            return "No Lemonade video model is available. Install a video model on the Lemonade page, " +
                   "then refresh models.";
        }

        if (source is not null && !_video.SupportsImageToVideo(selectedModel))
        {
            return "The selected video model does not accept a start image. Choose an image-to-video model " +
                   "in the profile or ask for text-to-video instead.";
        }

        var duration = durationSeconds is > 0 ? durationSeconds.Value : 4;
        duration = Math.Clamp(duration, 1, 20);

        var modelSource = "auto";
        if (explicitModel)
        {
            modelSource = "explicit";
        }
        else
        {
            var pinned = SlotName(ModelProfileId.ResolveVideoModelId(_keyStore));
            if (!string.IsNullOrWhiteSpace(pinned)
                && pinned.Equals(selectedModel, StringComparison.OrdinalIgnoreCase))
                modelSource = "profile";
        }

        var mode = source is null ? "text-to-video" : "image-to-video";
        _trace.Record($"🎬 lemonade_generate_video(model={_video.GetModelLabel(selectedModel) ?? selectedModel}, {mode}, {duration}s, source={modelSource})");

        var start = await _video.StartAsync(new LemonadeVideoRequest(
            Prompt: string.IsNullOrWhiteSpace(prompt) ? "Animate the image." : prompt.Trim(),
            Model: selectedModel,
            NegativePrompt: negativePrompt,
            ImageBase64: source?.Base64,
            Duration: duration,
            Fps: fps,
            Width: width,
            Height: height,
            Steps: steps,
            Seed: seed,
            OutputFormat: outputFormat), ct);

        if (!start.Success || string.IsNullOrWhiteSpace(start.Id))
        {
            var error = start.Error ?? "unknown error";
            _trace.Record("   ❌ " + error);
            return "Video generation failed: " + error;
        }

        _trace.Record($"   🎬 job {start.Id} ({start.Status ?? "queued"})");
        var progress = new Progress<string>(message => _trace.Record("   " + message));
        var result = await _video.WaitAsync(start.Id, progress, ct);

        var bytes = result.Bytes;
        if (!result.Success || bytes is not { Length: > 0 })
        {
            var error = result.Error ?? "unknown error";
            _trace.Record("   ❌ " + error);
            return "Video generation failed: " + error;
        }

        var contentType = string.IsNullOrWhiteSpace(result.ContentType) ? "video/webm" : result.ContentType;
        var extension = string.IsNullOrWhiteSpace(result.Extension) ? "webm" : result.Extension;
        var fileName = $"lemonade-video-{DateTime.UtcNow:yyyyMMdd-HHmmss}.{extension}";
        var actualDuration = result.Duration ?? duration;

        string? poster = null;
        string savedNote;
        string? galleryAlbumId = null;
        string? galleryImageId = null;
        using var scope = App.Shared.Services.AppEnvironment.IsMaui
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
            if (!string.IsNullOrWhiteSpace(poster))
                _trace.Record("   🖼️ Video poster captured.");
        }
        catch
        {
            // Poster frames are optional; keep the icon fallback.
        }

        try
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
        catch (Exception ex)
        {
            savedNote = "Could not save to Creations: " + ex.Message + ".";
        }

        var artifactId = _media.AddArtifact(
            convoId,
            Convert.ToBase64String(bytes),
            contentType,
            fileName,
            "lemonade_generate_video",
            galleryAlbumId,
            galleryImageId);

        _trace.Record($"   ✅ Video ready → artifact_id={artifactId}. {savedNote}");
        return $"OK: video generated ({actualDuration:0.#}s). artifact_id={artifactId}. {savedNote} " +
               "The video is displayed in chat (do not re-output video data).";
    }

    private static string? SlotName(string? slot)
    {
        if (string.IsNullOrWhiteSpace(slot) || !ModelProfileId.IsLemonadeCatalog(slot))
            return null;
        var name = slot.Split('/', 2)[1].Trim();
        return name.Length == 0 ? null : name;
    }
}
