using System.ComponentModel;
using System.Security.Cryptography;
using App.Core.Lemonade;
using App.Core.Storage;
using App.Core.Tools;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace App.Shared.Services.Tools;

/// <summary>
/// Native <c>lemonade_generate_3d</c> tool: reconstructs a GLB from the latest chat image.
/// Results are buffered for the chat attachment and auto-saved to Creations → 3D Models.
/// </summary>
public sealed class Lemonade3DToolModule : IToolModule
{
    private readonly ILemonade3DService _threeD;
    private readonly ILemonadeImageService _images;
    private readonly IConversationMediaBuffer _media;
    private readonly IToolConversationContext _convoCtx;
    private readonly IToolExecutionTrace _trace;
    private readonly IServiceProvider _services;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IKeyStore _keyStore;

    public Lemonade3DToolModule(
        ILemonade3DService threeD,
        ILemonadeImageService images,
        IConversationMediaBuffer media,
        IToolConversationContext convoCtx,
        IToolExecutionTrace trace,
        IServiceProvider services,
        IServiceScopeFactory scopeFactory,
        IKeyStore keyStore)
    {
        _threeD = threeD;
        _images = images;
        _media = media;
        _convoCtx = convoCtx;
        _trace = trace;
        _services = services;
        _scopeFactory = scopeFactory;
        _keyStore = keyStore;
    }

    public string ModuleName => "Lemonade3D";

    public bool IsAvailable => _threeD.IsAvailable;

    public IReadOnlyList<AITool> GetTools()
    {
        if (!IsAvailable)
            return Array.Empty<AITool>();

        return
        [
            AIFunctionFactory.Create(Generate3DAsync,
                new AIFunctionFactoryOptions
                {
                    Name = "lemonade_generate_3d",
                    Description =
                        "Turn an image into a textured 3D model (GLB) with Lemonade. " +
                        "Use when the user asks to make an image 3D, create a mesh/model, or reconstruct an object. " +
                        "Uses the latest image in this conversation unless generation_id is given. " +
                        "Defaults match the Make it 3D dialog (TRELLIS resolution 512, model-default background/UV, random seed). " +
                        "The model is shown in chat and saved to Creations → 3D Models. " +
                        "Returns short ids only (never re-output model data)."
                })
        ];
    }

    [Description("Generate a 3D model from an image using the local Lemonade server.")]
    private async Task<string> Generate3DAsync(
        [Description("Optional generation_id of an earlier image in this chat.")] string? generationId = null,
        [Description("Optional description used to generate a reference image when the chat has no image.")] string? prompt = null,
        [Description("Optional Lemonade 3D model name; defaults to the configured 3D model.")] string? model = null,
        [Description("Optional TRELLIS resolution: 512 (the Make it 3D default), 1024, or 1536.")] int? resolution = null,
        [Description("Optional TRELLIS background removal: auto (default), threshold, or birefnet.")] string? background = null,
        [Description("Optional TRELLIS UV atlas: auto (default), xatlas, or box.")] string? uv = null,
        [Description("Optional seed for a reproducible mesh; omit for a random seed.")] long? seed = null,
        [Description("Optional output format: glb (default), stl, or obj when the model supports it.")] string? format = null,
        CancellationToken ct = default)
    {
        var convoId = _convoCtx.ConversationId ?? "_default";

        BufferedImage? source = null;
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
        else if (!_media.TryGetLatestImage(convoId, out source) || source is null)
        {
            if (!string.IsNullOrWhiteSpace(prompt) && _images.IsGenerateAvailable)
            {
                _trace.Record("🧊 No chat image; generating a reference image first…");
                var generated = await _images.GenerateAsync(new LemonadeImageGenerateRequest(
                    Prompt: prompt,
                    Model: _images.DefaultImageModel,
                    Size: "512x512"), ct);

                if (!generated.Success || string.IsNullOrWhiteSpace(generated.Base64Png))
                {
                    var genError = generated.Error ?? "unknown error";
                    _trace.Record("   ❌ Reference image failed: " + genError);
                    return "3D generation failed: could not create a reference image. " + genError;
                }

                var sourceId = _media.AddImage(
                    convoId, generated.Base64Png, "image/png", "3d-source.png", "lemonade_generate_3d");
                _media.TryGetImage(convoId, sourceId, out source);
            }

            if (source is null)
            {
                return string.IsNullOrWhiteSpace(prompt)
                    ? "I need an image to make 3D. Attach an image or generate one first."
                    : "I need an image to make 3D. No Lemonade image model is configured to create one from your prompt, " +
                      "so attach an image or enable an image model on the Lemonade page.";
            }
        }

        var selectedModel = string.IsNullOrWhiteSpace(model) ? _threeD.DefaultModel : model.Trim();
        if (string.IsNullOrWhiteSpace(selectedModel))
            return "No Lemonade 3D model is available. Install a model labeled 3D (for example TRELLIS-3D) " +
                   "on the Lemonade page, then refresh models.";

        var modelSource = "auto";
        if (!string.IsNullOrWhiteSpace(model))
        {
            modelSource = "explicit";
        }
        else
        {
            var pinned = SlotName(ModelProfileId.Resolve3DModelId(_keyStore));
            if (!string.IsNullOrWhiteSpace(pinned)
                && pinned.Equals(selectedModel, StringComparison.OrdinalIgnoreCase))
                modelSource = "profile";
        }

        _trace.Record($"🧊 lemonade_generate_3d(model={_threeD.GetModelLabel(selectedModel) ?? selectedModel}, source={modelSource})");

        var isTrellis = IsTrellisModel(selectedModel);
        // Match the Make it 3D dialog so an unqualified request produces the same mesh settings.
        var effectiveResolution = resolution ?? (isTrellis ? 512 : (int?)null);
        var effectiveBackground = NormalizeChoice(background);
        var effectiveUv = NormalizeChoice(uv);

        _trace.Record($"   🖼️ {DescribeImage(source)}");
        _trace.Record(
            $"   ⚙️ resolution={(effectiveResolution?.ToString() ?? "model default")}, " +
            $"background={effectiveBackground}, uv={effectiveUv}, seed={(seed?.ToString() ?? "random")}");
        if (!string.IsNullOrWhiteSpace(generationId)
            && _media.TryGetLatestImage(convoId, out var newest) && newest != null
            && !newest.GenerationId.Equals(generationId, StringComparison.OrdinalIgnoreCase))
        {
            _trace.Record(
                $"   ⚠️ Using an earlier image ({generationId}); newest in this chat is " +
                $"{newest.GenerationId} ({newest.Name}).");
        }

        var progress = new Progress<string>(message => _trace.Record("   " + message));
        Lemonade3DResult result;
        try
        {
            result = await _threeD.GenerateAsync(new Lemonade3DRequest(
                ImageBase64: source.Base64,
                Model: selectedModel,
                Resolution: effectiveResolution,
                BgRemoval: effectiveBackground,
                Uv: effectiveUv,
                Seed: seed,
                OutputFormat: string.IsNullOrWhiteSpace(format) ? "glb" : format.Trim()),
                progress,
                ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _trace.Record("   ⏹ 3D generation cancelled");
            return "3D generation was cancelled.";
        }

        if (!result.Success || result.Bytes is not { Length: > 0 })
        {
            var error = result.Error ?? "unknown error";
            if (error.Contains("format", StringComparison.OrdinalIgnoreCase)
                || error.Contains("webp", StringComparison.OrdinalIgnoreCase))
            {
                error += "\n\nTip: Lemonade 3D accepts PNG or JPEG. Convert a WebP attachment to PNG and try again.";
            }
            _trace.Record("   ❌ " + error);
            return "3D generation failed: " + error;
        }

        var extension = string.IsNullOrWhiteSpace(result.Extension) ? "glb" : result.Extension;
        var fileName = $"lemonade-3d-{DateTime.UtcNow:yyyyMMdd-HHmmss}.{extension}";
        var contentType = string.IsNullOrWhiteSpace(result.ContentType)
            ? "model/gltf-binary"
            : result.ContentType;

        string savedNote;
        string? galleryAlbumId = null;
        string? galleryImageId = null;
        try
        {
            // WASM uses the app scope so the Gallery sync bridge is the live instance.
            // MAUI's tool module is a singleton, so resolve the scoped gallery store in its own scope.
            using var scope = App.Shared.Services.AppEnvironment.IsMaui
                ? _scopeFactory.CreateScope()
                : null;
            var provider = scope?.ServiceProvider ?? _services;
            var store = provider.GetRequiredService<ILemonade3DCreationStore>();
            var saved = await store.SaveAsync(new Lemonade3DCreationRequest(
                GlbBytes: result.Bytes,
                FileName: fileName,
                SourceImageBase64: source.Base64,
                SourceContentType: source.ContentType,
                Model: result.Model), ct);

            if (saved.Success)
            {
                galleryAlbumId = saved.AlbumId;
                galleryImageId = saved.ImageId;
            }

            savedNote = saved.Success
                ? "Saved to Creations → 3D Models."
                : "Could not save to Creations: " + (saved.Error ?? "unknown error") + ".";
        }
        catch (Exception ex)
        {
            savedNote = "Could not save to Creations: " + ex.Message + ".";
        }

        var artifactId = _media.AddArtifact(
            convoId,
            Convert.ToBase64String(result.Bytes),
            contentType,
            fileName,
            "lemonade_generate_3d",
            galleryAlbumId,
            galleryImageId);

        _trace.Record($"   ✅ 3D model ready → artifact_id={artifactId}. {savedNote}");
        return $"OK: 3D model generated. artifact_id={artifactId}. {savedNote} " +
               "The model is displayed in chat (do not re-output model data).";
    }

    private static string? SlotName(string? slot)
    {
        if (string.IsNullOrWhiteSpace(slot) || !ModelProfileId.IsLemonadeCatalog(slot))
            return null;
        var name = slot.Split('/', 2)[1].Trim();
        return name.Length == 0 ? null : name;
    }

    private bool IsTrellisModel(string model)
    {
        var name = model.StartsWith("lemonade/", StringComparison.OrdinalIgnoreCase)
            ? model.Split('/', 2)[1]
            : model;
        var settings = _keyStore.GetLemonadeModelSettings(name);
        var key = (settings?.Recipe ?? "") + " " + (settings?.Name ?? name);
        return key.Contains("trellis", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeChoice(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? "auto"
            : value.Trim();

    /// <summary>Image identity in the trace so "same settings, different mesh" is diagnosable.</summary>
    private static string DescribeImage(BufferedImage image)
    {
        var bytes = (long)(image.Base64.Length * 3L / 4L);
        var age = DateTime.UtcNow - image.CreatedUtc;
        var ageText = age.TotalMinutes < 1 ? $"{age.TotalSeconds:0}s"
            : age.TotalHours < 1 ? $"{age.TotalMinutes:0}m"
            : $"{age.TotalHours:0}h";
        return $"id={image.GenerationId} name=\"{image.Name ?? "image"}\" type={image.ContentType} " +
               $"~{Math.Max(1, bytes / 1024)} KB, {ageText} old, sha256={ShortHash(image.Base64)}";
    }

    private static string ShortHash(string base64)
    {
        try
        {
            var hash = SHA256.HashData(Convert.FromBase64String(base64));
            return Convert.ToHexString(hash)[..12].ToLowerInvariant();
        }
        catch
        {
            return "unknown";
        }
    }
}
