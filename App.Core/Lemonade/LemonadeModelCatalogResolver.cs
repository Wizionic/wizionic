using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using App.Core.ModelsDev;
using App.Core.Storage;

namespace App.Core.Lemonade;

/// <summary>
/// Fetches and maps Lemonade <c>GET /v1/models</c> entries into <see cref="LemonadeModelSettings"/>.
/// </summary>
public static class LemonadeModelCatalogResolver
{
    /// <summary>
    /// Floor for chat loads. Lemonade auto-load is often 4096, which cannot hold
    /// Home Assistant tool schemas. Advertised <c>max_context_window</c> is used when larger.
    /// </summary>
    public const int MinChatContextSize = 16_384;

    private const int DefaultContextSize = MinChatContextSize;

    /// <summary>
    /// Context to send on <c>/v1/load</c>: advertised/saved size, never the 4096 auto-load default.
    /// Explicit user saves below the floor are kept.
    /// </summary>
    public static int ResolveLoadCtxSize(LemonadeModelSettings? settings)
    {
        var ctx = settings?.ContextSize ?? 0;
        if (ctx <= 0)
            return MinChatContextSize;
        if (ctx < MinChatContextSize && settings?.UserOverrideContext != true)
            return MinChatContextSize;
        return ctx;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static string NormalizeBaseUrl(string? baseUrl)
    {
        var url = (baseUrl ?? "http://localhost:13305").Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(url))
            return "http://localhost:13305";

        // Scheme-less values (e.g. "localhost:13305") must not stay relative — in the browser
        // they become same-origin paths like https://wizionic.com/localhost:13305 → NotFound.
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            // Repair a scheme missing its slashes ("http:host:port", "http:/host:port") instead of
            // prepending a second scheme, which used to produce "http://http:..." (invalid port).
            if (url.StartsWith("http:", StringComparison.OrdinalIgnoreCase))
                url = "http://" + url["http:".Length..].TrimStart('/');
            else if (url.StartsWith("https:", StringComparison.OrdinalIgnoreCase))
                url = "https://" + url["https:".Length..].TrimStart('/');
            else
                url = "http://" + url.TrimStart('/');
        }

        // Accept users pasting /v1 or /api/v1; store the server origin only.
        if (url.EndsWith("/api/v1", StringComparison.OrdinalIgnoreCase))
            url = url[..^"/api/v1".Length].TrimEnd('/');
        else if (url.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            url = url[..^"/v1".Length].TrimEnd('/');

        return string.IsNullOrWhiteSpace(url) ? "http://localhost:13305" : url;
    }

    /// <summary>
    /// True for an absolute http(s) URL with a host and a valid port. Guards native WebView
    /// navigation and normalization from malformed values such as "http://http:host:1335".
    /// </summary>
    public static bool IsValidBaseUrl(string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
            return false;

        return Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && !string.IsNullOrWhiteSpace(uri.Host);
    }

    /// <summary>
    /// True when a Lemonade Base URL is set and valid. A blank, whitespace, or malformed value
    /// means "not configured"; it must never silently fall back to the default localhost URL.
    /// </summary>
    public static bool IsConfigured(string? baseUrl) => IsValidBaseUrl(NormalizeOptionalBaseUrl(baseUrl));

    /// <summary>
    /// Like <see cref="NormalizeBaseUrl"/> but keeps a blank <em>or malformed</em> value blank
    /// instead of falling back to the default. A cleared/invalid Base URL stays unconfigured.
    /// </summary>
    public static string NormalizeOptionalBaseUrl(string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
            return "";

        var normalized = NormalizeBaseUrl(baseUrl);
        return IsValidBaseUrl(normalized) ? normalized : "";
    }

    /// <summary>
    /// Normalized origin, or a clear error when Lemonade has no valid Base URL configured. Use
    /// this at call sites that must not talk to a server (instead of <see cref="NormalizeBaseUrl"/>,
    /// which would fall back to localhost).
    /// </summary>
    public static string RequireBaseUrl(string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
            throw new InvalidOperationException(
                "Lemonade is not configured. Open the Lemonade page and enter a Base URL.");

        var normalized = NormalizeBaseUrl(baseUrl);
        if (!IsValidBaseUrl(normalized))
            throw new InvalidOperationException(
                "Lemonade Base URL is not valid. Open the Lemonade page and enter a URL like http://localhost:13305.");

        return normalized;
    }

    public static string OpenAiV1Base(string baseUrl) =>
        NormalizeBaseUrl(baseUrl).TrimEnd('/') + "/v1/";

    private const string ApiKeyTransportError =
        "Lemonade API keys are only sent over HTTPS to non-local servers. Use an https:// Base URL, connect to localhost, or clear the API key.";

    /// <summary>
    /// True when an API key may be sent to <paramref name="url"/>: HTTPS, or HTTP on loopback.
    /// </summary>
    public static bool IsSecureApiKeyTransport(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;

        return Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            && !string.IsNullOrWhiteSpace(uri.Host)
            && (uri.Scheme == Uri.UriSchemeHttps
                || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback));
    }

    /// <summary>
    /// A blank key or blank URL is allowed (nothing will be sent). A configured key requires
    /// HTTPS unless the URL is a loopback address.
    /// </summary>
    public static bool TryValidateApiKeyTransport(string? baseUrl, string? apiKey, out string error)
    {
        error = "";
        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(baseUrl))
            return true;

        if (IsSecureApiKeyTransport(NormalizeBaseUrl(baseUrl)))
            return true;

        error = ApiKeyTransportError;
        return false;
    }

    public static void EnsureApiKeyTransportAllowed(string url, string? apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            return;

        var error = ApiKeyTransportError;
        if (string.IsNullOrWhiteSpace(url) || !TryValidateApiKeyTransport(url, apiKey, out error))
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? ApiKeyTransportError : error);
    }

    public static HttpRequestMessage CreateRequest(HttpMethod method, string url, string? apiKey)
    {
        if (!string.IsNullOrWhiteSpace(apiKey))
            EnsureApiKeyTransportAllowed(url, apiKey);

        var req = new HttpRequestMessage(method, url);
        if (!string.IsNullOrWhiteSpace(apiKey))
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey.Trim());
        return req;
    }

    public static async Task<LemonadeHealthInfo?> FetchHealthAsync(
        HttpClient http,
        string baseUrl,
        string? apiKey = null,
        CancellationToken ct = default)
    {
        var origin = NormalizeBaseUrl(baseUrl);
        using var req = CreateRequest(HttpMethod.Get, origin + "/v1/health", apiKey);
        using var resp = await http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var status = root.TryGetProperty("status", out var s) ? s.GetString() : null;
        var version = root.TryGetProperty("version", out var v) ? v.GetString() : null;
        var modelLoaded = root.TryGetProperty("model_loaded", out var m) ? m.GetString() : null;
        return new LemonadeHealthInfo(status ?? "ok", version, modelLoaded);
    }

    public static async Task<IReadOnlyList<LemonadeModelSettings>> FetchModelsAsync(
        HttpClient http,
        string baseUrl,
        string? apiKey = null,
        bool showAll = false,
        CancellationToken ct = default)
    {
        var origin = NormalizeBaseUrl(baseUrl);
        var url = origin + "/v1/models" + (showAll ? "?show_all=true" : "");
        using var req = CreateRequest(HttpMethod.Get, url, apiKey);
        using var resp = await http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var payload = await resp.Content.ReadFromJsonAsync<LemonadeModelsResponse>(JsonOptions, ct);
        if (payload?.Data == null)
            return Array.Empty<LemonadeModelSettings>();

        var models = payload.Data
            .Where(m => !string.IsNullOrWhiteSpace(m.Id))
            .Select(m => FromApiModel(m))
            .ToList();

        // models.dev is optional enrichment; Lemonade's labels/context remain authoritative.
        try
        {
            var index = await ModelsDevCatalogClient.TryGetModelsIndexAsync(
                http, TimeSpan.FromSeconds(3), ct);
            if (index != null)
            {
                foreach (var model in models)
                {
                    var meta = ModelsDevMatcher.ResolveCanonical(index, model.Name);
                    if (meta != null)
                        ModelsDevEnricher.ApplyLemonade(model, meta, overwrite: false);
                }
            }
        }
        catch
        {
            // Catalog unavailable: keep Lemonade-reported metadata.
        }

        return models;
    }

    public static LemonadeModelSettings FromApiModel(LemonadeApiModel model)
    {
        var labels = model.Labels ?? new List<string>();
        var labelSet = new HashSet<string>(labels, StringComparer.OrdinalIgnoreCase);
        var recipe = model.Recipe ?? "";
        var isOmni = recipe.Equals("collection.omni", StringComparison.OrdinalIgnoreCase);

        bool has(string l) => labelSet.Contains(l);

        // Deployment labels (mutually exclusive with plain LLM for modality-only models).
        bool isEdit = has("edit");
        bool isTts = has("tts") || recipe.Equals("kokoro", StringComparison.OrdinalIgnoreCase);
        bool isTranscription = has("transcription") || recipe.Equals("whispercpp", StringComparison.OrdinalIgnoreCase);
        bool isAudioGeneration = has("audio-generation")
            || recipe.Equals("acestep", StringComparison.OrdinalIgnoreCase)
            || recipe.Equals("thinksound", StringComparison.OrdinalIgnoreCase)
            || (recipe.Equals("openmoss", StringComparison.OrdinalIgnoreCase)
                && (model.Id ?? "").Contains("sound", StringComparison.OrdinalIgnoreCase));
        bool isVideo = has("video") || has("image-to-video");
        bool is3D = has("3d")
                    || (!isVideo && (recipe.Equals("trellis", StringComparison.OrdinalIgnoreCase)
                                     || recipe.Equals("thenoise", StringComparison.OrdinalIgnoreCase)));
        bool isImage = (has("image") || recipe.Equals("sd-cpp", StringComparison.OrdinalIgnoreCase))
                       && !isVideo;
        bool supportsImageToVideo = has("image-to-video");
        bool isEmbeddings = has("embeddings");
        bool isReranking = has("reranking");
        bool isVision = has("vision");

        bool isModalityOnly = isImage || isEdit || isTts || isTranscription || isAudioGeneration
                              || is3D || isVideo || isEmbeddings || isReranking;

        // Chat LLMs and omni collections support tools by default; pure modality models do not.
        bool supportsTools = !isModalityOnly || isOmni;
        bool supportsChat = has("chat") || isOmni || !isModalityOnly;

        // Omni collections carry their concrete modalities as component models.
        var components = (model.Models ?? new List<LemonadeApiModel>())
            .Where(c => !string.IsNullOrWhiteSpace(c.Id))
            .Select(FromComponent)
            .ToList();
        if (components.Count == 0 && model.Components is { Count: > 0 })
        {
            components = model.Components
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Select(c => new LemonadeComponentInfo { Name = c.Trim() })
                .ToList();
        }

        bool componentHas(Func<LemonadeComponentInfo, bool> predicate) => components.Any(predicate);

        var imageComponent = components.FirstOrDefault(c => c.IsImage);
        var editComponent = components.FirstOrDefault(c => c.IsEdit);
        var ttsComponent = components.FirstOrDefault(c => c.IsTts);
        var sttComponent = components.FirstOrDefault(c => c.IsTranscription);

        int context = model.MaxContextWindow is > 0 ? model.MaxContextWindow.Value : DefaultContextSize;

        var imageDefaultsComponent = imageComponent ?? editComponent;
        var resolvedDefaults = ResolveImageDefaults(
            model.Id ?? "",
            model.ImageDefaults,
            isImage || isEdit || imageDefaultsComponent != null);

        int? defSteps = imageDefaultsComponent?.DefaultSteps ?? resolvedDefaults.Steps;
        double? defCfg = imageDefaultsComponent?.DefaultCfgScale ?? resolvedDefaults.CfgScale;
        int? defW = imageDefaultsComponent?.DefaultWidth ?? resolvedDefaults.Width;
        int? defH = imageDefaultsComponent?.DefaultHeight ?? resolvedDefaults.Height;

        return new LemonadeModelSettings
        {
            Name = model.Id!.Trim(),
            Label = model.Id.Trim(),
            SupportsChat = supportsChat,
            SupportsTools = supportsTools,
            SupportsVision = isVision || isOmni || componentHas(c => c.SupportsVision),
            ContextSize = context,
            IsImage = isImage || componentHas(c => c.IsImage),
            IsEdit = isEdit || componentHas(c => c.IsEdit),
            IsTts = isTts || componentHas(c => c.IsTts),
            IsTranscription = isTranscription || componentHas(c => c.IsTranscription),
            IsAudioGeneration = isAudioGeneration,
            Is3D = is3D,
            IsVideo = isVideo,
            SupportsImageToVideo = supportsImageToVideo,
            IsEmbeddings = isEmbeddings,
            IsReranking = isReranking,
            IsOmniCollection = isOmni,
            ImageTargetModel = imageComponent?.Name,
            EditTargetModel = editComponent?.Name,
            TtsTargetModel = ttsComponent?.Name,
            SttTargetModel = sttComponent?.Name,
            Components = components,
            Recipe = string.IsNullOrWhiteSpace(recipe) ? null : recipe,
            Labels = labels.ToList(),
            SizeGb = model.Size,
            DefaultSteps = defSteps,
            DefaultCfgScale = defCfg,
            DefaultWidth = defW,
            DefaultHeight = defH
        };
    }

    private static LemonadeComponentInfo FromComponent(LemonadeApiModel model)
    {
        var labels = model.Labels ?? new List<string>();
        var labelSet = new HashSet<string>(labels, StringComparer.OrdinalIgnoreCase);

        bool has(string l) => labelSet.Contains(l);
        var recipe = model.Recipe ?? "";
        bool isImage = has("image") || recipe.Equals("sd-cpp", StringComparison.OrdinalIgnoreCase);
        bool isEdit = has("edit");
        bool isTts = has("tts") || recipe.Equals("kokoro", StringComparison.OrdinalIgnoreCase);
        bool isTranscription = has("transcription") || recipe.Equals("whispercpp", StringComparison.OrdinalIgnoreCase);
        bool isEmbeddings = has("embeddings");
        bool isReranking = has("reranking");
        bool isModalityOnly = isImage || isEdit || isTts || isTranscription || isEmbeddings || isReranking
                              || has("audio-generation") || has("3d") || has("video");

        var defaults = ResolveImageDefaults(model.Id ?? "", model.ImageDefaults, isImage || isEdit);

        return new LemonadeComponentInfo
        {
            Name = model.Id!.Trim(),
            Label = model.Id.Trim(),
            Recipe = string.IsNullOrWhiteSpace(model.Recipe) ? null : model.Recipe,
            Labels = labels.ToList(),
            SupportsChat = has("chat") || !isModalityOnly,
            SupportsVision = has("vision"),
            IsImage = isImage,
            IsEdit = isEdit,
            IsTts = isTts,
            IsTranscription = isTranscription,
            DefaultSteps = defaults.Steps,
            DefaultCfgScale = defaults.CfgScale,
            DefaultWidth = defaults.Width,
            DefaultHeight = defaults.Height
        };
    }

    private static (int? Steps, double? CfgScale, int? Width, int? Height) ResolveImageDefaults(
        string id, LemonadeImageDefaultsDto? defaults, bool isImageModel)
    {
        var steps = defaults?.Steps;
        var cfg = defaults?.CfgScale;
        var width = defaults?.Width;
        var height = defaults?.Height;

        // Fallbacks for known turbo-style models when the server omits image_defaults.
        if (isImageModel && steps is null)
        {
            if (id.Contains("Z-Image", StringComparison.OrdinalIgnoreCase))
            {
                steps = 9;
                cfg ??= 1.0;
                width ??= 1024;
                height ??= 1024;
            }
            else if (id.Contains("Turbo", StringComparison.OrdinalIgnoreCase))
            {
                steps = 4;
                cfg ??= 1.0;
                width ??= 512;
                height ??= 512;
            }
            else
            {
                steps = 20;
                cfg ??= 7.0;
                width ??= 512;
                height ??= 512;
            }
        }

        return (steps, cfg, width, height);
    }

    /// <summary>
    /// Resolve the concrete Lemonade endpoint model for a role. Omni collections
    /// expose components; ordinary models resolve to themselves.
    /// </summary>
    public static string? ResolveTargetModel(LemonadeModelSettings? settings, LemonadeModelRole role)
    {
        if (settings == null)
            return null;

        return role switch
        {
            LemonadeModelRole.Image => (settings.IsImage || settings.IsEdit)
                ? FirstNonEmpty(settings.ImageTargetModel, settings.EditTargetModel, settings.Name)
                : null,
            LemonadeModelRole.Edit => settings.IsEdit
                ? FirstNonEmpty(settings.EditTargetModel, settings.ImageTargetModel, settings.Name)
                : null,
            LemonadeModelRole.Tts => settings.IsTts
                ? FirstNonEmpty(settings.TtsTargetModel, settings.Name)
                : null,
            LemonadeModelRole.Stt => settings.IsTranscription
                ? FirstNonEmpty(settings.SttTargetModel, settings.Name)
                : null,
            LemonadeModelRole.Audio => settings.IsAudioGeneration
                ? FirstNonEmpty(settings.Name)
                : null,
            _ => settings.Name
        };
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    public static LemonadeModelSettings ResolveSettings(
        LemonadeModelSettings discovered,
        LemonadeModelSettings? existing = null)
    {
        if (existing == null)
            return discovered;

        // Preserve user label and overrides; refresh modality flags from server.
        return new LemonadeModelSettings
        {
            Name = discovered.Name,
            Label = string.IsNullOrWhiteSpace(existing.Label) ? discovered.Label : existing.Label,
            SupportsChat = existing.UserOverrideChat
                ? existing.SupportsChat
                : discovered.SupportsChat ?? existing.SupportsChat,
            SupportsTools = existing.UserOverrideTools ? existing.SupportsTools : discovered.SupportsTools,
            SupportsVision = existing.UserOverrideVision ? existing.SupportsVision : discovered.SupportsVision,
            ContextSize = existing.UserOverrideContext ? existing.ContextSize : discovered.ContextSize,
            ModelsDevId = discovered.ModelsDevId ?? existing.ModelsDevId,
            MaxOutputTokens = discovered.MaxOutputTokens > 0 ? discovered.MaxOutputTokens : existing.MaxOutputTokens,
            SupportsReasoning = discovered.SupportsReasoning || existing.SupportsReasoning,
            KnowledgeCutoff = discovered.KnowledgeCutoff ?? existing.KnowledgeCutoff,
            ReleaseDate = discovered.ReleaseDate ?? existing.ReleaseDate,
            IsImage = discovered.IsImage,
            IsEdit = discovered.IsEdit,
            IsTts = discovered.IsTts,
            IsTranscription = discovered.IsTranscription,
            IsAudioGeneration = discovered.IsAudioGeneration,
            Is3D = discovered.Is3D,
            IsVideo = discovered.IsVideo,
            SupportsImageToVideo = discovered.SupportsImageToVideo,
            IsEmbeddings = discovered.IsEmbeddings,
            IsReranking = discovered.IsReranking,
            IsOmniCollection = discovered.IsOmniCollection,
            ImageTargetModel = discovered.IsImage
                ? FirstNonEmpty(discovered.ImageTargetModel, discovered.IsOmniCollection ? existing.ImageTargetModel : null)
                : null,
            EditTargetModel = discovered.IsEdit
                ? FirstNonEmpty(discovered.EditTargetModel, discovered.IsOmniCollection ? existing.EditTargetModel : null)
                : null,
            TtsTargetModel = discovered.IsTts
                ? FirstNonEmpty(discovered.TtsTargetModel, discovered.IsOmniCollection ? existing.TtsTargetModel : null)
                : null,
            SttTargetModel = discovered.IsTranscription
                ? FirstNonEmpty(discovered.SttTargetModel, discovered.IsOmniCollection ? existing.SttTargetModel : null)
                : null,
            Components = discovered.Components?.Select(c => c.Clone()).ToList()
                ?? existing.Components?.Select(c => c.Clone()).ToList()
                ?? new List<LemonadeComponentInfo>(),
            Recipe = discovered.Recipe,
            Labels = discovered.Labels?.ToList() ?? new List<string>(),
            SizeGb = discovered.SizeGb,
            DefaultSteps = discovered.DefaultSteps,
            DefaultCfgScale = discovered.DefaultCfgScale,
            DefaultWidth = discovered.DefaultWidth,
            DefaultHeight = discovered.DefaultHeight,
            UserOverrideChat = existing.UserOverrideChat,
            UserOverrideTools = existing.UserOverrideTools,
            UserOverrideVision = existing.UserOverrideVision,
            UserOverrideContext = existing.UserOverrideContext
        };
    }

    public static LemonadeModelSettings CreateDefaultSettings(string modelName, LemonadeModelSettings? existing = null)
    {
        var discovered = new LemonadeModelSettings
        {
            Name = modelName.Trim(),
            Label = existing?.Label is { Length: > 0 } ? existing.Label : modelName.Trim(),
            SupportsChat = true,
            SupportsTools = true,
            SupportsVision = false,
            ContextSize = DefaultContextSize
        };
        return existing == null ? discovered : ResolveSettings(discovered, existing);
    }

    /// <summary>
    /// Pick first matching modality model name, preferring an existing default if still valid.
    /// </summary>
    public static string? PickDefault(
        string? current,
        IEnumerable<LemonadeModelSettings> models,
        Func<LemonadeModelSettings, bool> predicate)
    {
        var list = models.Where(predicate).Select(m => m.Name).ToList();
        if (list.Count == 0)
            return null;
        if (!string.IsNullOrWhiteSpace(current) &&
            list.Any(n => n.Equals(current, StringComparison.OrdinalIgnoreCase)))
            return current;
        return list[0];
    }

    /// <summary>
    /// Persist <c>ctx_size</c> into Lemonade's per-model recipe options (merged, no load).
    /// Returns null on success, otherwise a short error.
    /// </summary>
    /// <summary>
    /// Write each chat model's context size into Lemonade recipe options so auto-load
    /// is not stuck at 4096. Failures are ignored (server down / old Lemonade).
    /// </summary>
    public static async Task PersistChatCtxSizesAsync(
        HttpClient http,
        string baseUrl,
        string? apiKey,
        IEnumerable<LemonadeModelSettings> models,
        CancellationToken ct = default)
    {
        foreach (var m in models)
        {
            if (m is not { IsChatEligible: true, ContextSize: > 0 })
                continue;
            var ctx = Math.Max(m.ContextSize, MinChatContextSize);
            try
            {
                await SaveCtxSizeOptionAsync(http, baseUrl, apiKey, m.Name, ctx, ct);
            }
            catch
            {
                // Refresh must still succeed if options POST is missing on older Lemonade.
            }
        }
    }

    public static async Task<string?> SaveCtxSizeOptionAsync(
        HttpClient http,
        string baseUrl,
        string? apiKey,
        string modelName,
        int ctxSize,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(modelName) || ctxSize <= 0)
            return null;

        var origin = NormalizeBaseUrl(baseUrl);
        var url = origin + "/v1/models/" + Uri.EscapeDataString(modelName.Trim()) + "/options";
        using var req = CreateRequest(HttpMethod.Post, url, apiKey);
        req.Content = JsonContent.Create(new Dictionary<string, object?> { ["ctx_size"] = ctxSize });
        using var resp = await http.SendAsync(req, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        return resp.IsSuccessStatusCode ? null : LemonadeHttpError(resp, text);
    }

    /// <summary>
    /// <c>POST /v1/load</c>. Pass <paramref name="ctxSize"/> so llama.cpp is not left at the
    /// 4096 auto-load default. Chat completions do not apply Wizionic's context field.
    /// Returns null on success.
    /// </summary>
    public static async Task<string?> LoadModelAsync(
        HttpClient http,
        string baseUrl,
        string? apiKey,
        string modelName,
        int? ctxSize,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(modelName))
            return "Model name is required.";

        var origin = NormalizeBaseUrl(baseUrl);
        var body = new Dictionary<string, object?> { ["model_name"] = modelName.Trim() };
        if (ctxSize is > 0)
            body["ctx_size"] = ctxSize.Value;

        using var req = CreateRequest(HttpMethod.Post, origin + "/v1/load", apiKey);
        req.Content = JsonContent.Create(body);
        var started = DateTime.UtcNow;
        using var resp = await http.SendAsync(req, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        App.Core.Chat.ChatHttpInspector.Record(
            "load",
            "POST",
            origin + "/v1/load",
            body,
            text,
            (int)resp.StatusCode,
            (int)(DateTime.UtcNow - started).TotalMilliseconds,
            model: modelName.Trim(),
            ctxSize: ctxSize,
            error: resp.IsSuccessStatusCode ? null : LemonadeHttpError(resp, text));
        if (!resp.IsSuccessStatusCode)
            return LemonadeHttpError(resp, text);

        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
            if (doc.RootElement.TryGetProperty("status", out var status)
                && status.ValueKind == JsonValueKind.String
                && status.GetString()?.Equals("error", StringComparison.OrdinalIgnoreCase) == true)
            {
                var msg = doc.RootElement.TryGetProperty("message", out var m) ? m.GetString() : text;
                return string.IsNullOrWhiteSpace(msg) ? "Lemonade load failed." : msg;
            }
        }
        catch (JsonException)
        {
            // Non-JSON success body is still success.
        }

        return null;
    }

    private static string LemonadeHttpError(HttpResponseMessage resp, string body)
    {
        var snippet = (body ?? "").Trim().Replace('\n', ' ');
        if (snippet.Length > 240)
            snippet = snippet[..240] + "…";
        return string.IsNullOrWhiteSpace(snippet)
            ? $"Lemonade HTTP {(int)resp.StatusCode}"
            : $"Lemonade HTTP {(int)resp.StatusCode}: {snippet}";
    }
}

public enum LemonadeModelRole
{
    Image,
    Edit,
    Tts,
    Stt,
    Audio
}

public sealed record LemonadeHealthInfo(string Status, string? Version, string? ModelLoaded);

public sealed class LemonadeModelsResponse
{
    [JsonPropertyName("object")]
    public string? Object { get; set; }

    [JsonPropertyName("data")]
    public List<LemonadeApiModel>? Data { get; set; }
}

public sealed class LemonadeApiModel
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("recipe")]
    public string? Recipe { get; set; }

    [JsonPropertyName("size")]
    public double? Size { get; set; }

    [JsonPropertyName("max_context_window")]
    public int? MaxContextWindow { get; set; }

    [JsonPropertyName("downloaded")]
    public bool? Downloaded { get; set; }

    [JsonPropertyName("labels")]
    public List<string>? Labels { get; set; }

    /// <summary>Omni collection: ordered component model names.</summary>
    [JsonPropertyName("components")]
    public List<string>? Components { get; set; }

    /// <summary>Omni collection: full component model objects, parallel to <see cref="Components"/>.</summary>
    [JsonPropertyName("models")]
    public List<LemonadeApiModel>? Models { get; set; }

    [JsonPropertyName("checkpoint")]
    public string? Checkpoint { get; set; }

    [JsonPropertyName("image_defaults")]
    public LemonadeImageDefaultsDto? ImageDefaults { get; set; }
}

public sealed class LemonadeImageDefaultsDto
{
    [JsonPropertyName("steps")]
    public int? Steps { get; set; }

    [JsonPropertyName("cfg_scale")]
    public double? CfgScale { get; set; }

    [JsonPropertyName("width")]
    public int? Width { get; set; }

    [JsonPropertyName("height")]
    public int? Height { get; set; }
}
