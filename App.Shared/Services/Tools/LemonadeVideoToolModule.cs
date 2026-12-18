using System.ComponentModel;
using App.Core.Lemonade;
using App.Core.Storage;
using App.Core.Tools;
using Microsoft.Extensions.AI;

namespace App.Shared.Services.Tools;

/// <summary>
/// Native <c>lemonade_generate_video</c> tool. Resolves the source image (or text
/// prompt), then delegates job start/poll/poster/attachment delivery to <see cref="ILemonadeVideoGenerator"/>.
/// </summary>
public sealed class LemonadeVideoToolModule : IToolModule
{
    private readonly ILemonadeVideoService _video;
    private readonly ILemonadeVideoGenerator _generator;
    private readonly IConversationMediaBuffer _media;
    private readonly IToolConversationContext _convoCtx;
    private readonly IToolExecutionTrace _trace;
    private readonly IKeyStore _keyStore;

    public LemonadeVideoToolModule(
        ILemonadeVideoService video,
        ILemonadeVideoGenerator generator,
        IConversationMediaBuffer media,
        IToolConversationContext convoCtx,
        IToolExecutionTrace trace,
        IKeyStore keyStore)
    {
        _video = video;
        _generator = generator;
        _media = media;
        _convoCtx = convoCtx;
        _trace = trace;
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
                        "The clip is shown in chat and listed under Creations → Videos while this chat exists. " +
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

        var progress = new Progress<string>(message => _trace.Record("   " + message));
        var outcome = await _generator.GenerateAsync(new LemonadeVideoGenerationRequest(
            ConversationId: convoId,
            Prompt: prompt ?? "",
            ImageBase64: source?.Base64,
            Model: selectedModel,
            NegativePrompt: negativePrompt,
            DurationSeconds: duration,
            Fps: fps,
            Width: width,
            Height: height,
            Steps: steps,
            Seed: seed,
            OutputFormat: outputFormat,
            Source: "lemonade_generate_video",
            PersistToCreations: false), progress, ct);

        if (!outcome.Success)
        {
            var error = outcome.Error ?? "unknown error";
            _trace.Record("   ❌ " + error);
            return "Video generation failed: " + error;
        }

        _trace.Record($"   ✅ Video ready → artifact_id={outcome.ArtifactId}. {outcome.SavedNote}");
        return $"OK: video generated ({outcome.Duration:0.#}s). artifact_id={outcome.ArtifactId}. {outcome.SavedNote} " +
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
