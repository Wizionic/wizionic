using System.Text;
using System.Text.Json;
using App.Core.Lemonade;
using App.Core.Storage;

namespace App.Shared.Services.Lemonade;

/// <summary>
/// Lemonade video jobs. The clip is generated asynchronously; this service starts
/// the job, polls status, downloads the finished bytes, and cancels on request.
/// </summary>
public sealed class LemonadeVideoService : ILemonadeVideoService
{
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromMinutes(10) };
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan JobTimeout = TimeSpan.FromMinutes(60);

    private readonly IKeyStore _keyStore;

    public LemonadeVideoService(IKeyStore keyStore)
    {
        _keyStore = keyStore ?? throw new ArgumentNullException(nameof(keyStore));
    }

    public bool IsAvailable => ModelNames.Count > 0;

    public IReadOnlyList<string> ModelNames =>
        _keyStore.LemonadeModelSettingsList
            .Where(LemonadeVideoModelKind.IsVideoModel)
            .Select(m => m.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public string? DefaultModel
    {
        get
        {
            var names = ModelNames;
            if (names.Count == 0)
                return null;

            var pinned = StripPrefix(ModelProfileId.ResolveVideoModelId(_keyStore));
            if (!string.IsNullOrWhiteSpace(pinned)
                && names.Any(n => n.Equals(pinned, StringComparison.OrdinalIgnoreCase)))
                return pinned;

            return names[0];
        }
    }

    public string? GetModelLabel(string model)
    {
        if (string.IsNullOrWhiteSpace(model))
            return null;
        var settings = _keyStore.GetLemonadeModelSettings(StripPrefix(model));
        return string.IsNullOrWhiteSpace(settings?.Label) ? settings?.Name : settings.Label;
    }

    public bool SupportsImageToVideo(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
            return false;

        var name = StripPrefix(model);
        var settings = _keyStore.GetLemonadeModelSettings(name);
        if (settings?.SupportsImageToVideo == true)
            return true;

        return name.Contains("i2v", StringComparison.OrdinalIgnoreCase)
               || name.Contains("image-to-video", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<LemonadeVideoStartResult> StartAsync(
        LemonadeVideoRequest request,
        CancellationToken ct = default)
    {
        var prompt = (request.Prompt ?? "").Trim();
        var image = NormalizeBase64(request.ImageBase64);
        if (prompt.Length == 0 && image.Length == 0)
            return LemonadeVideoStartResult.Fail("Describe the video or provide a start image.");

        if (image.Length > 0)
        {
            var approxBytes = (long)(image.Length * 0.75);
            if (approxBytes > 8L * 1024 * 1024)
            {
                return LemonadeVideoStartResult.Fail(
                    "The start image is larger than Lemonade's 8 MiB limit. Use a smaller image.");
            }
        }

        var model = StripPrefix(string.IsNullOrWhiteSpace(request.Model) ? DefaultModel : request.Model);
        if (string.IsNullOrWhiteSpace(model))
        {
            return LemonadeVideoStartResult.Fail(
                "No Lemonade video model is available. Install a video model on the Lemonade page, then refresh models.");
        }

        if (!ModelNames.Any(n => n.Equals(model, StringComparison.OrdinalIgnoreCase)))
        {
            return LemonadeVideoStartResult.Fail(
                $"Lemonade model “{model}” is not a video model. Choose a model labeled video.");
        }

        var origin = LemonadeModelCatalogResolver.NormalizeBaseUrl(_keyStore.LemonadeBaseUrl);
        var url = origin + "/v1/videos";

        var body = new Dictionary<string, object?>
        {
            ["model"] = model
        };

        if (prompt.Length > 0)
            body["prompt"] = prompt;
        if (!string.IsNullOrWhiteSpace(request.NegativePrompt))
            body["negative_prompt"] = request.NegativePrompt.Trim();
        if (image.Length > 0)
            body["image"] = image;
        if (request.Duration is > 0)
            body["duration"] = Math.Round(request.Duration.Value, 2);
        if (request.VideoFrames is > 0)
            body["video_frames"] = request.VideoFrames.Value;
        if (request.Fps is > 0)
            body["fps"] = request.Fps.Value;
        if (request.Width is > 0)
            body["width"] = request.Width.Value;
        if (request.Height is > 0)
            body["height"] = request.Height.Value;
        if (request.Steps is > 0)
            body["steps"] = request.Steps.Value;
        if (request.CfgScale is > 0)
            body["cfg_scale"] = request.CfgScale.Value;
        if (!string.IsNullOrWhiteSpace(request.SamplingMethod))
            body["sampling_method"] = request.SamplingMethod.Trim();
        if (request.FlowShift is > 0)
            body["flow_shift"] = request.FlowShift.Value;
        if (request.Seed is not null)
            body["seed"] = request.Seed.Value;
        if (!string.IsNullOrWhiteSpace(request.OutputFormat))
            body["output_format"] = request.OutputFormat.Trim().ToLowerInvariant();

        try
        {
            var json = JsonSerializer.Serialize(body);
            using var req = LemonadeModelCatalogResolver.CreateRequest(HttpMethod.Post, url, _keyStore.LemonadeApiKey);
            req.Content = new StringContent(json, Encoding.UTF8, "application/json");

            using var resp = await SharedHttp.SendAsync(req, ct);
            var respText = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                var error = FormatHttpError(resp.StatusCode, respText);
                if (resp.StatusCode == System.Net.HttpStatusCode.NotFound
                    && (respText.Contains("endpoint", StringComparison.OrdinalIgnoreCase)
                        || respText.Contains("does not exist", StringComparison.OrdinalIgnoreCase)))
                {
                    error = "Lemonade does not expose the video job API at /v1/videos. " +
                            "Update Lemonade to a version with video support, and install a model labeled Video " +
                            "(a custom chat GGUF cannot generate video through this endpoint).";
                }
                return LemonadeVideoStartResult.Fail(error);
            }

            using var doc = JsonDocument.Parse(respText);
            var root = doc.RootElement;
            var id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(id))
                return LemonadeVideoStartResult.Fail("Lemonade did not return a video job id.");

            return new LemonadeVideoStartResult(
                true,
                Id: id,
                Status: root.TryGetProperty("status", out var st) ? st.GetString() : "queued",
                Model: root.TryGetProperty("model", out var md) ? md.GetString() : model);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return LemonadeVideoStartResult.Fail("Video generation was cancelled before it started.");
        }
        catch (Exception ex)
        {
            return LemonadeVideoStartResult.Fail(FriendlyNetworkError(ex));
        }
    }

    public async Task<LemonadeVideoStatus> GetStatusAsync(string id, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id))
            return new LemonadeVideoStatus("", "failed", Error: "Video job id is required.");

        var origin = LemonadeModelCatalogResolver.NormalizeBaseUrl(_keyStore.LemonadeBaseUrl);
        var url = origin + "/v1/videos/" + Uri.EscapeDataString(id);

        try
        {
            using var req = LemonadeModelCatalogResolver.CreateRequest(HttpMethod.Get, url, _keyStore.LemonadeApiKey);
            using var resp = await SharedHttp.SendAsync(req, ct);
            var respText = await resp.Content.ReadAsStringAsync(ct);

            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                return new LemonadeVideoStatus(id, "failed", Error: "Video job was not found on the Lemonade server.");

            if (!resp.IsSuccessStatusCode)
            {
                var retryable = resp.StatusCode is System.Net.HttpStatusCode.InternalServerError
                    or System.Net.HttpStatusCode.BadGateway
                    or System.Net.HttpStatusCode.ServiceUnavailable
                    or System.Net.HttpStatusCode.GatewayTimeout
                    or System.Net.HttpStatusCode.TooManyRequests;
                return new LemonadeVideoStatus(
                    id, "failed", Error: FormatHttpError(resp.StatusCode, respText), Retryable: retryable);
            }

            using var doc = JsonDocument.Parse(respText);
            var root = doc.RootElement;
            return new LemonadeVideoStatus(
                Id: root.TryGetProperty("id", out var ide) ? ide.GetString() ?? id : id,
                Status: root.TryGetProperty("status", out var st) ? st.GetString() ?? "unknown" : "unknown",
                Model: root.TryGetProperty("model", out var md) ? md.GetString() : null,
                Error: root.TryGetProperty("error", out var er) && er.ValueKind == JsonValueKind.String
                    ? er.GetString()
                    : null,
                MimeType: root.TryGetProperty("mime_type", out var mt) ? mt.GetString() : null,
                OutputFormat: root.TryGetProperty("output_format", out var of) ? of.GetString() : null,
                FrameCount: TryInt(root, "frame_count"),
                Fps: TryDouble(root, "fps"),
                Duration: TryDouble(root, "duration"));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new LemonadeVideoStatus(id, "failed", Error: FriendlyNetworkError(ex), Retryable: true);
        }
    }

    public async Task<LemonadeVideoResult> WaitAsync(
        string id,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id))
            return LemonadeVideoResult.Fail("Video job id is required.");

        var started = DateTime.UtcNow;
        var lastStatus = "";
        var consecutiveErrors = 0;
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();

                var status = await GetStatusAsync(id, ct);
                if (!string.IsNullOrWhiteSpace(status.Status)
                    && !string.Equals(status.Status, lastStatus, StringComparison.OrdinalIgnoreCase))
                {
                    lastStatus = status.Status;
                    progress?.Report("Video " + status.Status + "…");
                }

                if (status.Retryable)
                {
                    consecutiveErrors++;
                    if (consecutiveErrors <= 5)
                    {
                        progress?.Report("Status check failed; retrying…");
                        await Task.Delay(TimeSpan.FromSeconds(Math.Min(10, 2 * consecutiveErrors)), ct);
                        continue;
                    }

                    return LemonadeVideoResult.Fail(
                        status.Error ?? "Lost contact with the Lemonade video job.");
                }

                consecutiveErrors = 0;

                if (string.Equals(status.Status, "completed", StringComparison.OrdinalIgnoreCase))
                    return await FetchContentAsync(id, status, ct);

                if (status.IsFailure)
                {
                    return LemonadeVideoResult.Fail(
                        string.Equals(status.Status, "canceled", StringComparison.OrdinalIgnoreCase)
                            ? "Video generation was canceled."
                            : status.Error ?? "Video generation failed.");
                }

                if (DateTime.UtcNow - started > JobTimeout)
                {
                    await CancelBestEffortAsync(id);
                    return LemonadeVideoResult.Fail("Video generation timed out after 60 minutes.");
                }

                await Task.Delay(PollInterval, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await CancelBestEffortAsync(id);
            return LemonadeVideoResult.Fail(
                "Video generation was cancelled. Lemonade may keep the job briefly while it stops.");
        }
        catch (Exception ex)
        {
            return LemonadeVideoResult.Fail(FriendlyNetworkError(ex));
        }
    }

    public async Task CancelAsync(string id, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id))
            return;

        var origin = LemonadeModelCatalogResolver.NormalizeBaseUrl(_keyStore.LemonadeBaseUrl);
        var url = origin + "/v1/videos/" + Uri.EscapeDataString(id) + "/cancel";
        using var req = LemonadeModelCatalogResolver.CreateRequest(HttpMethod.Post, url, _keyStore.LemonadeApiKey);
        using var resp = await SharedHttp.SendAsync(req, ct);
        // The caller only needs best-effort cancellation; 404 means it already ended.
    }

    private async Task<LemonadeVideoResult> FetchContentAsync(
        string id,
        LemonadeVideoStatus status,
        CancellationToken ct)
    {
        var origin = LemonadeModelCatalogResolver.NormalizeBaseUrl(_keyStore.LemonadeBaseUrl);
        var url = origin + "/v1/videos/" + Uri.EscapeDataString(id) + "/content";

        using var req = LemonadeModelCatalogResolver.CreateRequest(HttpMethod.Get, url, _keyStore.LemonadeApiKey);
        using var resp = await SharedHttp.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            var body = await resp.Content.ReadAsStringAsync(ct);
            return LemonadeVideoResult.Fail(FormatHttpError(resp.StatusCode, body));
        }

        var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
        if (bytes.Length == 0)
            return LemonadeVideoResult.Fail("Lemonade returned an empty video.");

        var contentType = resp.Content.Headers.ContentType?.MediaType;
        if (string.IsNullOrWhiteSpace(contentType)
            || !contentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
        {
            contentType = string.IsNullOrWhiteSpace(status.MimeType) ? "video/webm" : status.MimeType!;
        }

        return new LemonadeVideoResult(
            true,
            Bytes: bytes,
            ContentType: contentType,
            Extension: ExtensionFor(contentType, status.OutputFormat),
            Model: status.Model,
            Duration: status.Duration);
    }

    private async Task CancelBestEffortAsync(string id)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await CancelAsync(id, cts.Token);
        }
        catch
        {
            // Job may already be done or the server may be unreachable.
        }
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

    private static string StripPrefix(string? model) =>
        string.IsNullOrWhiteSpace(model)
            ? ""
            : model.StartsWith("lemonade/", StringComparison.OrdinalIgnoreCase)
                ? model.Split('/', 2)[1]
                : model.Trim();

    private static string ExtensionFor(string? contentType, string? outputFormat)
    {
        var ct = (contentType ?? "").ToLowerInvariant();
        if (ct.Contains("mp4", StringComparison.Ordinal)) return "mp4";
        if (ct.Contains("webm", StringComparison.Ordinal)) return "webm";
        if (ct.Contains("webp", StringComparison.Ordinal)) return "webp";
        if (ct.Contains("avi", StringComparison.Ordinal)
            || ct.Contains("msvideo", StringComparison.Ordinal)) return "avi";

        return (outputFormat ?? "webm").Trim().ToLowerInvariant() switch
        {
            "mp4" => "mp4",
            "avi" => "avi",
            "webp" => "webp",
            _ => "webm"
        };
    }

    private static int? TryInt(JsonElement root, string name) =>
        root.TryGetProperty(name, out var el) && el.TryGetInt32(out var value) ? value : null;

    private static double? TryDouble(JsonElement root, string name) =>
        root.TryGetProperty(name, out var el) && el.TryGetDouble(out var value) ? value : null;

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
            core += "\n\nTip: video generation is GPU-heavy. Unload other Lemonade models, use fewer frames, or a smaller size.";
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
            return "Could not reach Lemonade for video generation (network/CORS/mixed content). " +
                   "On https://wizionic.com set LEMONADE_ALLOWED_ORIGINS, or use the desktop app against your Lemonade URL.";
        }

        if (msg.Contains("refused", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("No connection", StringComparison.OrdinalIgnoreCase))
        {
            return "Could not connect to Lemonade. Is the server running and the Lemonade Base URL correct?";
        }

        return "Video generation failed: " + msg;
    }
}
