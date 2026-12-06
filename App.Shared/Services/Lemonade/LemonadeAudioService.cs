using System.Text;
using System.Text.Json;
using App.Core.Lemonade;
using App.Core.Storage;

namespace App.Shared.Services.Lemonade;

/// <summary>
/// Calls Lemonade <c>POST /v1/audio/generations</c>. ACE-Step produces music;
/// ThinkSound / OpenMOSS produce sound effects. The endpoint returns WAV bytes.
/// </summary>
public sealed class LemonadeAudioService : ILemonadeAudioService
{
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromMinutes(20) };

    private readonly IKeyStore _keyStore;

    public LemonadeAudioService(IKeyStore keyStore)
    {
        _keyStore = keyStore ?? throw new ArgumentNullException(nameof(keyStore));
    }

    public bool IsAvailable => ModelNames.Count > 0;

    public IReadOnlyList<string> ModelNames =>
        _keyStore.LemonadeModelSettingsList
            .Where(m => m.IsAudioGeneration)
            .Select(m => m.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public string? DefaultMusicModel
    {
        get
        {
            var names = ModelNames;
            var preferred = _keyStore.LemonadeModelSettingsList
                .Where(m => m.IsAudioGeneration && IsMusicModel(m))
                .Select(m => m.Name)
                .FirstOrDefault();
            return preferred ?? names.FirstOrDefault();
        }
    }

    public string? DefaultSfxModel
    {
        get
        {
            var names = ModelNames;
            var preferred = _keyStore.LemonadeModelSettingsList
                .Where(m => m.IsAudioGeneration && IsSfxModel(m))
                .Select(m => m.Name)
                .FirstOrDefault();
            return preferred ?? names.FirstOrDefault();
        }
    }

    public bool HasMusicModel =>
        _keyStore.LemonadeModelSettingsList.Any(m => m.IsAudioGeneration && IsMusicModel(m));

    public bool HasSfxModel =>
        _keyStore.LemonadeModelSettingsList.Any(m => m.IsAudioGeneration && IsSfxModel(m));

    public string? GetModelLabel(string model)
    {
        if (string.IsNullOrWhiteSpace(model))
            return null;
        var settings = _keyStore.GetLemonadeModelSettings(StripPrefix(model));
        return string.IsNullOrWhiteSpace(settings?.Label) ? settings?.Name : settings.Label;
    }

    public async Task<LemonadeAudioResult> GenerateAsync(
        LemonadeAudioRequest request,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var prompt = (request.Prompt ?? "").Trim();
        if (prompt.Length == 0)
            return LemonadeAudioResult.Fail("A description is required to generate audio.");

        var model = StripPrefix(string.IsNullOrWhiteSpace(request.Model) ? DefaultMusicModel : request.Model);
        if (string.IsNullOrWhiteSpace(model))
        {
            return LemonadeAudioResult.Fail(
                "No Lemonade audio-generation model is available. Install ACE-Step-Music (music) or " +
                "ThinkSound-SFX (sound effects), then refresh Lemonade models.");
        }

        if (!ModelNames.Any(n => n.Equals(model, StringComparison.OrdinalIgnoreCase)))
        {
            return LemonadeAudioResult.Fail(
                $"Lemonade model “{model}” is not an audio-generation model. Choose a model labeled audio-generation " +
                "(for example ACE-Step-Music or ThinkSound-SFX).");
        }

        var settings = _keyStore.GetLemonadeModelSettings(model);
        var endpointModel = LemonadeModelCatalogResolver.ResolveTargetModel(settings, LemonadeModelRole.Audio) ?? model;

        var origin = LemonadeModelCatalogResolver.NormalizeBaseUrl(_keyStore.LemonadeBaseUrl);
        var url = origin + "/v1/audio/generations";

        var body = new Dictionary<string, object?>
        {
            ["model"] = endpointModel,
            ["prompt"] = prompt,
            ["response_format"] = "wav"
        };

        if (request.Duration is > 0)
            body["duration"] = Math.Round(request.Duration.Value, 2);
        if (request.Steps is > 0)
            body["steps"] = request.Steps.Value;
        if (request.Cfg is > 0)
            body["cfg"] = request.Cfg.Value;
        if (request.Seed is not null)
            body["seed"] = request.Seed.Value;
        if (!string.IsNullOrWhiteSpace(request.Lyrics))
            body["lyrics"] = request.Lyrics.Trim();
        if (!string.IsNullOrWhiteSpace(request.VocalLanguage))
            body["vocal_language"] = request.VocalLanguage.Trim();

        try
        {
            progress?.Report($"Generating audio with {GetModelLabel(model) ?? model}…");
            var json = JsonSerializer.Serialize(body);
            using var req = LemonadeModelCatalogResolver.CreateRequest(HttpMethod.Post, url, _keyStore.LemonadeApiKey);
            req.Content = new StringContent(json, Encoding.UTF8, "application/json");

            using var resp = await SharedHttp.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var errBody = await resp.Content.ReadAsStringAsync(ct);
                return LemonadeAudioResult.Fail(FormatHttpError(resp.StatusCode, errBody));
            }

            var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length == 0)
                return LemonadeAudioResult.Fail("Lemonade returned an empty audio clip.");

            var contentType = resp.Content.Headers.ContentType?.MediaType;
            if (string.IsNullOrWhiteSpace(contentType)
                || !contentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
            {
                contentType = "audio/wav";
            }

            progress?.Report("Audio ready.");
            return new LemonadeAudioResult(
                true,
                AudioBytes: bytes,
                ContentType: contentType,
                Model: model);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return LemonadeAudioResult.Fail(
                "Audio generation was cancelled. Lemonade may still finish the clip in the background.");
        }
        catch (Exception ex)
        {
            return LemonadeAudioResult.Fail(FriendlyNetworkError(ex));
        }
    }

    private static bool IsMusicModel(LemonadeModelSettings m)
    {
        var key = $"{m.Name} {m.Recipe} {m.Label}";
        return key.Contains("ace", StringComparison.OrdinalIgnoreCase)
               || key.Contains("music", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSfxModel(LemonadeModelSettings m)
    {
        var key = $"{m.Name} {m.Recipe} {m.Label}";
        return key.Contains("thinksound", StringComparison.OrdinalIgnoreCase)
               || key.Contains("sfx", StringComparison.OrdinalIgnoreCase)
               || key.Contains("sound", StringComparison.OrdinalIgnoreCase)
               || key.Contains("moss", StringComparison.OrdinalIgnoreCase);
    }

    private static string StripPrefix(string? model) =>
        string.IsNullOrWhiteSpace(model)
            ? ""
            : model.StartsWith("lemonade/", StringComparison.OrdinalIgnoreCase)
                ? model.Split('/', 2)[1]
                : model.Trim();

    private static string FormatHttpError(System.Net.HttpStatusCode status, string body)
    {
        string core;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                if (err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var msg))
                    core = $"Lemonade error ({(int)status}): {msg.GetString()}";
                else if (err.ValueKind == JsonValueKind.String)
                    core = $"Lemonade error ({(int)status}): {err.GetString()}";
                else
                    core = $"Lemonade error ({(int)status}).";
            }
            else if (doc.RootElement.TryGetProperty("message", out var m))
            {
                core = $"Lemonade error ({(int)status}): {m.GetString()}";
            }
            else
            {
                var snippet = body.Length > 280 ? body[..280] + "…" : body;
                core = $"Lemonade HTTP {(int)status}: {snippet}";
            }
        }
        catch
        {
            var snippet = body.Length > 280 ? body[..280] + "…" : body;
            core = $"Lemonade HTTP {(int)status}: {snippet}";
        }

        if (core.Contains("out of memory", StringComparison.OrdinalIgnoreCase)
            || core.Contains("Vulkan", StringComparison.OrdinalIgnoreCase)
            || core.Contains("ROCm", StringComparison.OrdinalIgnoreCase))
        {
            core += "\n\nTip: audio generation is GPU-heavy. Unload other Lemonade models or use a shorter duration.";
        }

        return core;
    }

    private static string FriendlyNetworkError(Exception ex)
    {
        var msg = ex.Message;
        if (msg.Contains("CORS", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("Failed to fetch", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("Mixed Content", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("blocked", StringComparison.OrdinalIgnoreCase))
        {
            return "Could not reach Lemonade to generate audio (network/CORS/mixed content). " +
                   "On https://wizionic.com set LEMONADE_ALLOWED_ORIGINS, or use the desktop app against your Lemonade URL.";
        }

        if (msg.Contains("refused", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("No connection", StringComparison.OrdinalIgnoreCase))
        {
            return "Could not connect to Lemonade. Is the server running and the Lemonade Base URL correct?";
        }

        return "Audio generation failed: " + msg;
    }
}
