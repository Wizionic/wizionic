using System.ComponentModel;
using App.Core.Storage;
using App.Core.Tools;
using App.Core.Video;
using Microsoft.Extensions.AI;

namespace App.Shared.Services.Tools;

/// <summary>
/// Native <c>generate_video</c> tool. Resolves the source image (or text
/// prompt), then delegates job start/poll/poster/attachment delivery to
/// <see cref="IVideoGenerationService"/> for the profile's Lemonade or cloud video model.
/// </summary>
public sealed class LemonadeVideoToolModule : IToolModule
{
    private readonly IVideoModelCatalog _catalog;
    private readonly IVideoGenerationService _generator;
    private readonly IConversationMediaBuffer _media;
    private readonly IToolConversationContext _convoCtx;
    private readonly IToolExecutionTrace _trace;
    private readonly IKeyStore _keyStore;

    public LemonadeVideoToolModule(
        IVideoModelCatalog catalog,
        IVideoGenerationService generator,
        IConversationMediaBuffer media,
        IToolConversationContext convoCtx,
        IToolExecutionTrace trace,
        IKeyStore keyStore)
    {
        _catalog = catalog;
        _generator = generator;
        _media = media;
        _convoCtx = convoCtx;
        _trace = trace;
        _keyStore = keyStore;
    }

    public string ModuleName => "LemonadeVideo";

    public bool IsAvailable => _catalog.HasModels;

    public IReadOnlyList<AITool> GetTools()
    {
        if (!IsAvailable)
            return Array.Empty<AITool>();

        return
        [
            AIFunctionFactory.Create(GenerateVideoAsync,
                new AIFunctionFactoryOptions
                {
                    Name = "generate_video",
                    Description =
                        "Generate a short video with the profile's video model (Lemonade or a cloud provider). " +
                        "Use for text-to-video or to animate an image. " +
                        "For “animate this image”, pass use_latest_image=true or the image's generation_id; " +
                        "for text-to-video, leave both empty. Generation runs as a job and can take minutes. " +
                        "The clip is shown in chat and listed under Creations → Videos while this chat exists. " +
                        "Returns a short artifact_id only (never re-output video data)."
                })
        ];
    }

    [Description("Generate a short video from text, an image, or both using the profile's Lemonade or cloud video model.")]
    private async Task<string> GenerateVideoAsync(
        [Description("What happens in the video. Required for text-to-video; optional when animating an image.")] string? prompt = null,
        [Description("Optional generation_id of an earlier image in this chat to animate.")] string? generationId = null,
        [Description("Set true to animate the latest image in the chat. Leave null for text-to-video.")] bool? useLatestImage = null,
        [Description("Optional video model name or catalog id; defaults to the profile Video slot or first available model.")] string? model = null,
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
        VideoModelOption? selected;
        if (explicitModel)
        {
            selected = _catalog.FindModel(model);
            if (selected == null)
            {
                return $"Video model “{model!.Trim()}” is not available. Refresh it in Cloud providers or Lemonade, " +
                       "or choose a video model in the profile Video slot.";
            }
        }
        else
        {
            selected = _catalog.DefaultModel;
            if (selected == null)
            {
                return "No video model is available. Install a Lemonade video model or add a cloud video model in " +
                       "Cloud providers, then choose it in the profile Video slot.";
            }
        }

        if (source is not null && !selected.SupportsImageToVideo)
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
            var pinned = ModelProfileId.ResolveVideoModelId(_keyStore);
            if (!string.IsNullOrWhiteSpace(pinned)
                && string.Equals(pinned.Trim(), selected.CatalogId, StringComparison.OrdinalIgnoreCase))
            {
                modelSource = "profile";
            }
        }

        var mode = source is null ? "text-to-video" : "image-to-video";
        _trace.Record($"🎬 generate_video(model={selected.DisplayLabel}, {mode}, {duration}s, source={modelSource})");

        var progress = new Progress<string>(message => _trace.Record("   " + message));
        var outcome = await _generator.GenerateAsync(new VideoGenerationRequest(
            ConversationId: convoId,
            Prompt: prompt ?? "",
            ImageBase64: source?.Base64,
            Model: selected.CatalogId,
            NegativePrompt: negativePrompt,
            DurationSeconds: duration,
            Fps: fps,
            Width: width,
            Height: height,
            Steps: steps,
            Seed: seed,
            OutputFormat: outputFormat,
            Source: "generate_video",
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
}
