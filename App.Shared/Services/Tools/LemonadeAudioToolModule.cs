using System.ComponentModel;
using App.Core.Lemonade;
using App.Core.Storage;
using App.Core.Tools;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace App.Shared.Services.Tools;

/// <summary>
/// Native Lemonade audio tools: music (ACE-Step) and sound effects (ThinkSound).
/// WAV results are buffered for an inline chat player and auto-saved to Creations → Audio.
/// </summary>
public sealed class LemonadeAudioToolModule : IToolModule
{
    private readonly ILemonadeAudioService _audio;
    private readonly IConversationMediaBuffer _media;
    private readonly IToolConversationContext _convoCtx;
    private readonly IToolExecutionTrace _trace;
    private readonly IServiceProvider _services;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IKeyStore _keyStore;

    public LemonadeAudioToolModule(
        ILemonadeAudioService audio,
        IConversationMediaBuffer media,
        IToolConversationContext convoCtx,
        IToolExecutionTrace trace,
        IServiceProvider services,
        IServiceScopeFactory scopeFactory,
        IKeyStore keyStore)
    {
        _audio = audio;
        _media = media;
        _convoCtx = convoCtx;
        _trace = trace;
        _services = services;
        _scopeFactory = scopeFactory;
        _keyStore = keyStore;
    }

    public string ModuleName => "LemonadeAudio";

    public bool IsAvailable => _audio.IsAvailable;

    public IReadOnlyList<AITool> GetTools()
    {
        if (!IsAvailable)
            return Array.Empty<AITool>();

        return
        [
            AIFunctionFactory.Create(GenerateMusicAsync,
                new AIFunctionFactoryOptions
                {
                    Name = "lemonade_generate_music",
                    Description =
                        "Generate a music track locally with Lemonade (ACE-Step). Use for songs, jingles, " +
                        "background music, or a soundtrack. Pass structured lyrics for vocals; omit them for " +
                        "instrumental music. The WAV is shown in chat and saved to Creations → Audio. " +
                        "Returns a short artifact_id only (never re-output audio data)."
                }),
            AIFunctionFactory.Create(GenerateSoundEffectAsync,
                new AIFunctionFactoryOptions
                {
                    Name = "lemonade_generate_sound_effect",
                    Description =
                        "Generate a short sound effect locally with Lemonade (ThinkSound). Use for impacts, " +
                        "ambience, foley, or UI sounds. The WAV is shown in chat and saved to Creations → Audio. " +
                        "Returns a short artifact_id only (never re-output audio data)."
                })
        ];
    }

    [Description("Generate a music track from a style description using the local Lemonade server.")]
    private Task<string> GenerateMusicAsync(
        [Description("Style description: genre, mood, tempo, instruments, and voice.")] string prompt,
        [Description("Optional lyrics. Use [verse]/[chorus] section tags. Omit for instrumental music.")] string? lyrics = null,
        [Description("Optional BCP-47 language for the lyrics (e.g. en, fr, ja).")] string? vocalLanguage = null,
        [Description("Optional length in seconds (default 30, max 180).")] int? durationSeconds = null,
        [Description("Optional inference steps; higher can improve quality but is slower.")] int? steps = null,
        [Description("Optional random seed for reproducibility.")] long? seed = null,
        [Description("Optional Lemonade audio model name; defaults to the configured music model.")] string? model = null,
        CancellationToken ct = default) =>
        GenerateAsync("music", prompt, lyrics, vocalLanguage, durationSeconds, steps, cfg: null, seed, model, ct);

    [Description("Generate a short sound effect from a description using the local Lemonade server.")]
    private Task<string> GenerateSoundEffectAsync(
        [Description("Description of the sound, e.g. glass shattering on a stone floor.")] string prompt,
        [Description("Optional length in seconds (default 5, max 30).")] int? durationSeconds = null,
        [Description("Optional inference steps; higher can improve quality but is slower.")] int? steps = null,
        [Description("Optional classifier-free guidance strength (ThinkSound).")] double? cfg = null,
        [Description("Optional random seed for reproducibility.")] long? seed = null,
        [Description("Optional Lemonade audio model name; defaults to the configured SFX model.")] string? model = null,
        CancellationToken ct = default) =>
        GenerateAsync("sfx", prompt, lyrics: null, vocalLanguage: null, durationSeconds, steps, cfg, seed, model, ct);

    private async Task<string> GenerateAsync(
        string kind,
        string prompt,
        string? lyrics,
        string? vocalLanguage,
        int? durationSeconds,
        int? steps,
        double? cfg,
        long? seed,
        string? model,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            return kind == "music"
                ? "I need a style or description to generate music. Try “warm acoustic folk with fingerpicked guitar”."
                : "I need a description to generate a sound effect. Try “glass shattering on a stone floor”.";

        var convoId = _convoCtx.ConversationId ?? "_default";
        var explicitModel = !string.IsNullOrWhiteSpace(model);
        var selectedModel = explicitModel
            ? model!.Trim()
            : (kind == "music" ? _audio.DefaultMusicModel : _audio.DefaultSfxModel);

        if (string.IsNullOrWhiteSpace(selectedModel))
        {
            return "No Lemonade audio-generation model is available. Install ACE-Step-Music for music " +
                   "or ThinkSound-SFX for sound effects on the Lemonade page, then refresh models.";
        }

        string? modelNote = null;
        if (!explicitModel)
        {
            if (kind == "music" && !_audio.HasMusicModel)
            {
                modelNote = "No dedicated music model is installed, so the fallback audio model was used. " +
                            "Install ACE-Step-Music for better music results.";
            }
            else if (kind == "sfx" && !_audio.HasSfxModel)
            {
                modelNote = "No dedicated sound-effect model is installed, so the fallback audio model was used. " +
                            "Install ThinkSound-SFX for better sound effects.";
            }
        }

        var modelSource = "auto";
        if (explicitModel)
        {
            modelSource = "explicit";
        }
        else
        {
            var pinnedSlot = kind == "music"
                ? ModelProfileId.ResolveMusicModelId(_keyStore)
                : ModelProfileId.ResolveSfxModelId(_keyStore);
            var pinnedName = SlotName(pinnedSlot);
            if (!string.IsNullOrWhiteSpace(pinnedName)
                && pinnedName.Equals(selectedModel, StringComparison.OrdinalIgnoreCase))
                modelSource = "profile";
        }

        var duration = durationSeconds is > 0
            ? durationSeconds.Value
            : (kind == "music" ? 30 : 5);
        duration = Math.Clamp(duration, kind == "music" ? 3 : 1, kind == "music" ? 180 : 30);

        var toolName = kind == "music" ? "lemonade_generate_music" : "lemonade_generate_sound_effect";
        _trace.Record($"{(kind == "music" ? "🎵" : "🔊")} {toolName}(model={_audio.GetModelLabel(selectedModel) ?? selectedModel}, {duration}s, source={modelSource})");
        if (!string.IsNullOrWhiteSpace(modelNote))
            _trace.Record("   ⚠️ " + modelNote);

        var progress = new Progress<string>(message => _trace.Record("   " + message));
        LemonadeAudioResult result;
        try
        {
            result = await _audio.GenerateAsync(new LemonadeAudioRequest(
                Prompt: prompt.Trim(),
                Model: selectedModel,
                Lyrics: lyrics,
                VocalLanguage: vocalLanguage,
                Duration: duration,
                Steps: steps,
                Cfg: cfg,
                Seed: seed,
                ResponseFormat: "wav"),
                progress,
                ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _trace.Record("   ⏹ Audio generation cancelled");
            return "Audio generation was cancelled.";
        }

        var bytes = result.AudioBytes;
        if (!result.Success || bytes is not { Length: > 0 })
        {
            var error = result.Error ?? "unknown error";
            _trace.Record("   ❌ " + error);
            return "Audio generation failed: " + error;
        }

        var contentType = string.IsNullOrWhiteSpace(result.ContentType) ? "audio/wav" : result.ContentType;
        var fileName = $"lemonade-{kind}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.wav";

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
            var store = provider.GetRequiredService<ILemonadeAudioCreationStore>();
            var saved = await store.SaveAsync(new LemonadeAudioCreationRequest(
                AudioBytes: bytes,
                FileName: fileName,
                Model: result.Model,
                Prompt: prompt.Trim(),
                Kind: kind), ct);

            if (saved.Success)
            {
                galleryAlbumId = saved.AlbumId;
                galleryImageId = saved.ImageId;
            }

            savedNote = saved.Success
                ? "Saved to Creations → Audio."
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
            toolName,
            galleryAlbumId,
            galleryImageId);

        _trace.Record($"   ✅ Audio ready → artifact_id={artifactId}. {savedNote}");
        var label = kind == "music" ? "Music" : "Sound effect";
        var notePart = string.IsNullOrWhiteSpace(modelNote) ? "" : " " + modelNote;
        return $"OK: {label} generated ({duration}s). artifact_id={artifactId}. {savedNote}{notePart} " +
               "The audio is displayed in chat (do not re-output audio data).";
    }

    private static string? SlotName(string? slot)
    {
        if (string.IsNullOrWhiteSpace(slot) || !ModelProfileId.IsLemonadeCatalog(slot))
            return null;
        var name = slot.Split('/', 2)[1].Trim();
        return name.Length == 0 ? null : name;
    }
}
