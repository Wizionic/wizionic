using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using App.Core.Cloud;
using App.Core.Storage;

namespace App.Shared.Services.Cloud;

/// <summary>
/// Cloud video jobs over the OpenAI-style <c>/videos</c> API and CometAPI's
/// model-specific Grok and Kling routes. Jobs are submitted, polled to
/// completion, and downloaded as an MP4 clip.
/// </summary>
public sealed class CloudVideoService : ICloudVideoService
{
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromMinutes(10) };
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan JobTimeout = TimeSpan.FromMinutes(60);

    private readonly IKeyStore _keyStore;
    private readonly ConcurrentDictionary<string, CloudVideoJobContext> _jobs = new(StringComparer.OrdinalIgnoreCase);

    public CloudVideoService(IKeyStore keyStore)
    {
        _keyStore = keyStore ?? throw new ArgumentNullException(nameof(keyStore));
    }

    public async Task<CloudVideoStartResult> StartAsync(
        CloudVideoStartRequest request,
        CancellationToken ct = default)
    {
        var provider = _keyStore.GetCloudProvider(request.ProviderId);
        if (provider == null)
            return CloudVideoStartResult.Fail("Cloud provider not found.");

        var rawModel = (request.Model ?? "").Trim();
        if (rawModel.Length == 0)
            return CloudVideoStartResult.Fail("Choose a cloud video model.");

        var route = CloudVideoRoutes.ResolveRoute(provider.BaseUrl, rawModel);
        if (route.Route == CloudVideoApiRoute.Unsupported)
            return CloudVideoStartResult.Fail(route.Error ?? "This video model is not supported by the provider route.");

        var prompt = (request.Prompt ?? "").Trim();
        if (prompt.Length == 0 && request.ImageBytes is not { Length: > 0 })
            return CloudVideoStartResult.Fail("Describe the video, or choose an image to animate.");

        try
        {
            CloudVideoStartResult start;
            if (route.Route == CloudVideoApiRoute.OpenAi)
            {
                start = await StartOpenAiAsync(provider, route.Model, prompt, request, ct);
            }
            else
            {
                start = await StartCometRouteAsync(provider, route, prompt, request, ct);
            }

            if (start.Success && !string.IsNullOrWhiteSpace(start.Id))
            {
                _jobs[JobKey(request.ProviderId, start.Id)] = new(
                    route,
                    request.ImageBytes is { Length: > 0 },
                    provider.Clone());
            }

            return start;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return CloudVideoStartResult.Fail("Video generation was cancelled before it started.");
        }
        catch (Exception ex)
        {
            return CloudVideoStartResult.Fail(FriendlyNetworkError(ex));
        }
    }

    private static async Task<CloudVideoStartResult> StartOpenAiAsync(
        CloudProviderConfig provider,
        string model,
        string prompt,
        CloudVideoStartRequest request,
        CancellationToken ct)
    {
        var url = CloudVideoRoutes.VideosUrl(provider.BaseUrl);
        if (string.IsNullOrWhiteSpace(url))
            return CloudVideoStartResult.Fail("Cloud provider has no base URL.");

        using var content = new MultipartFormDataContent();
        foreach (var field in CloudVideoRoutes.BuildStartFields(model, prompt, request.Seconds, request.Size))
            content.Add(new StringContent(field.Value, Encoding.UTF8), field.Key);

        if (request.ImageBytes is { Length: > 0 })
        {
            var bytes = request.ImageBytes;
            var mime = CloudImageRoutes.DetectImageMime(bytes, request.ImageContentType);
            var extension = mime switch
            {
                "image/jpeg" => "jpg",
                "image/webp" => "webp",
                "image/gif" => "gif",
                _ => "png"
            };
            var file = new ByteArrayContent(bytes);
            file.Headers.ContentType = new MediaTypeHeaderValue(mime);
            content.Add(file, "input_reference", "input-reference." + extension);
        }

        using var req = CloudModelCatalogResolver.CreateRequest(HttpMethod.Post, url, provider.ApiKey);
        req.Content = content;
        using var resp = await SharedHttp.SendAsync(req, ct);
        var respText = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            return CloudVideoStartResult.Fail(
                CloudModelCatalogResolver.FormatHttpError(resp.StatusCode, respText));

        return CloudVideoRoutes.ParseStartResponse(respText, model);
    }

    private static async Task<CloudVideoStartResult> StartCometRouteAsync(
        CloudProviderConfig provider,
        CloudVideoRouteInfo route,
        string prompt,
        CloudVideoStartRequest request,
        CancellationToken ct)
    {
        var hasImage = request.ImageBytes is { Length: > 0 };
        string url;
        string json;
        switch (route.Route)
        {
            case CloudVideoApiRoute.CometGrok:
                url = CloudVideoRoutes.GrokGenerationsUrl(provider.BaseUrl);
                json = CloudVideoRoutes.BuildGrokRequestJson(
                    route.Model,
                    prompt,
                    request.Seconds,
                    request.Size,
                    request.ImageBytes,
                    request.ImageContentType);
                break;

            case CloudVideoApiRoute.CometKlingModel:
                url = hasImage
                    ? CloudVideoRoutes.KlingImageToVideoUrl(provider.BaseUrl, route.Model)
                    : CloudVideoRoutes.KlingTextToVideoUrl(provider.BaseUrl, route.Model);
                json = CloudVideoRoutes.BuildKlingModelRequestJson(
                    route.Model,
                    prompt,
                    request.Seconds,
                    request.Size,
                    hasImage,
                    request.ImageBytes);
                break;

            case CloudVideoApiRoute.CometKlingOmni:
                url = CloudVideoRoutes.KlingOmniVideoUrl(provider.BaseUrl, route.Model);
                json = CloudVideoRoutes.BuildKlingOmniRequestJson(
                    route.Model,
                    prompt,
                    request.Seconds,
                    request.Size,
                    request.ImageBytes);
                break;

            default:
                return CloudVideoStartResult.Fail("Unsupported cloud video route.");
        }

        if (string.IsNullOrWhiteSpace(url) || url.StartsWith("/", StringComparison.Ordinal))
            return CloudVideoStartResult.Fail("Cloud provider has no base URL.");

        using var req = CloudModelCatalogResolver.CreateRequest(HttpMethod.Post, url, provider.ApiKey);
        req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        using var resp = await SharedHttp.SendAsync(req, ct);
        var respText = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            return CloudVideoStartResult.Fail(
                CloudModelCatalogResolver.FormatHttpError(resp.StatusCode, respText));

        return route.Route == CloudVideoApiRoute.CometGrok
            ? CloudVideoRoutes.ParseGrokStartResponse(respText, route.Model)
            : CloudVideoRoutes.ParseKlingStartResponse(respText, route.Model);
    }

    public async Task<CloudVideoStatus> GetStatusAsync(
        string providerId,
        string id,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id))
            return new CloudVideoStatus("", "failed", Error: "Video job id is required.");

        var context = ResolveJobContext(providerId, id);
        var provider = context.Provider ?? _keyStore.GetCloudProvider(providerId);
        if (provider == null)
            return new CloudVideoStatus(id, "failed", Error: "Cloud provider not found.");
        if (string.IsNullOrWhiteSpace(CloudModelCatalogResolver.NormalizeBaseUrl(provider.BaseUrl)))
            return new CloudVideoStatus(id, "failed", Error: "Cloud provider has no base URL.");

        if (context.Route.Route is CloudVideoApiRoute.CometKlingModel or CloudVideoApiRoute.CometKlingOmni)
            return await GetKlingStatusAsync(provider, context, id, ct);

        var url = context.Route.Route switch
        {
            CloudVideoApiRoute.CometGrok => CloudVideoRoutes.GrokStatusUrl(provider.BaseUrl, id),
            _ => CloudVideoRoutes.VideoUrl(provider.BaseUrl, id)
        };

        try
        {
            var status = await QueryStatusUrlAsync(
                provider,
                url,
                id,
                context.Route.Route == CloudVideoApiRoute.CometGrok
                    ? CloudVideoApiRoute.CometGrok
                    : CloudVideoApiRoute.OpenAi,
                context,
                ct);
            return status;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new CloudVideoStatus(id, "failed", Error: FriendlyNetworkError(ex), Retryable: true);
        }
    }

    private async Task<CloudVideoStatus> GetKlingStatusAsync(
        CloudProviderConfig provider,
        CloudVideoJobContext context,
        string id,
        CancellationToken ct)
    {
        try
        {
            var primary = await QueryStatusUrlAsync(
                provider,
                CloudVideoRoutes.KlingTasksUrl(provider.BaseUrl, id),
                id,
                context.Route.Route,
                context,
                ct);

            // Some Comet Kling tasks are only resolvable through Kling's legacy
            // task query path even when created through /image-to-video/{model}.
            if (primary.Status != "failed" && !string.IsNullOrWhiteSpace(primary.Status))
                return primary;

            var action = context.Route.Route == CloudVideoApiRoute.CometKlingOmni
                ? "omni-video"
                : context.ImageToVideo ? "image2video" : "text2video";
            var legacy = await QueryStatusUrlAsync(
                provider,
                CloudVideoRoutes.KlingLegacyQueryUrl(provider.BaseUrl, action, id),
                id,
                context.Route.Route,
                context,
                ct);

            if (legacy.Status is "queued" or "in_progress" or "completed")
                return legacy;
            if (legacy.Status == "failed" && !string.IsNullOrWhiteSpace(legacy.Error)
                && IsTaskLookupFailure(primary.Error))
            {
                return legacy;
            }
            return primary;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new CloudVideoStatus(id, "failed", Error: FriendlyNetworkError(ex), Retryable: true);
        }
    }

    private static async Task<CloudVideoStatus> QueryStatusUrlAsync(
        CloudProviderConfig provider,
        string url,
        string id,
        CloudVideoApiRoute route,
        CloudVideoJobContext context,
        CancellationToken ct)
    {
        using var req = CloudModelCatalogResolver.CreateRequest(HttpMethod.Get, url, provider.ApiKey);
        using var resp = await SharedHttp.SendAsync(req, ct);
        var respText = await resp.Content.ReadAsStringAsync(ct);
        if (resp.StatusCode == HttpStatusCode.NotFound)
            return new CloudVideoStatus(id, "failed", Error: "Video job was not found on the video provider.");
        if (!resp.IsSuccessStatusCode)
        {
            return new CloudVideoStatus(
                id,
                "failed",
                Error: CloudModelCatalogResolver.FormatHttpError(resp.StatusCode, respText),
                Retryable: IsRetryable(resp.StatusCode));
        }

        return route switch
        {
            CloudVideoApiRoute.CometGrok =>
                CloudVideoRoutes.ParseGrokStatus(respText, id, context.Route.Model),
            CloudVideoApiRoute.CometKlingModel or CloudVideoApiRoute.CometKlingOmni =>
                CloudVideoRoutes.ParseKlingTaskStatus(respText, id, context.Route.Model),
            _ => CloudVideoRoutes.ParseStatus(respText, id)
        };
    }

    private static bool IsTaskLookupFailure(string? error) =>
        !string.IsNullOrWhiteSpace(error)
        && (error.Contains("provider not found", StringComparison.OrdinalIgnoreCase)
            || error.Contains("not found", StringComparison.OrdinalIgnoreCase)
            || error.Contains("invalid", StringComparison.OrdinalIgnoreCase));

    public async Task<CloudVideoResult> WaitAsync(
        string providerId,
        string id,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id))
            return CloudVideoResult.Fail("Video job id is required.");

        var started = DateTime.UtcNow;
        var lastStatus = "";
        string? lastProgress = null;
        var consecutiveErrors = 0;

        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();

                var status = await GetStatusAsync(providerId, id, ct);
                var statusText = string.IsNullOrWhiteSpace(status.Status) ? "unknown" : status.Status;
                var progressText = status.Progress is { } pct
                    ? $"{Math.Round(pct):0}%"
                    : null;
                if (!string.Equals(statusText, lastStatus, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(progressText, lastProgress, StringComparison.Ordinal))
                {
                    lastStatus = statusText;
                    lastProgress = progressText;
                    var message = "Video " + statusText.Replace('_', ' ') + "…";
                    if (progressText != null)
                        message = "Video " + statusText.Replace('_', ' ') + $" ({progressText})…";
                    progress?.Report(message);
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

                    return CloudVideoResult.Fail(
                        status.Error ?? "Lost contact with the cloud video job.");
                }

                consecutiveErrors = 0;

                if (string.Equals(status.Status, "completed", StringComparison.OrdinalIgnoreCase))
                    return await FetchContentAsync(providerId, id, status, ct);

                if (status.IsFailure)
                {
                    return CloudVideoResult.Fail(
                        string.Equals(status.Status, "canceled", StringComparison.OrdinalIgnoreCase)
                            ? "Video generation was canceled."
                            : status.Error ?? "Video generation failed.");
                }

                if (DateTime.UtcNow - started > JobTimeout)
                {
                    await CancelBestEffortAsync(providerId, id);
                    return CloudVideoResult.Fail("Video generation timed out after 60 minutes.");
                }

                await Task.Delay(PollInterval, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await CancelBestEffortAsync(providerId, id);
            return CloudVideoResult.Fail("Video generation was cancelled.");
        }
        catch (Exception ex)
        {
            return CloudVideoResult.Fail(FriendlyNetworkError(ex));
        }
    }

    public async Task CancelAsync(string providerId, string id, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id))
            return;

        var context = ResolveJobContext(providerId, id);
        var provider = context.Provider ?? _keyStore.GetCloudProvider(providerId);
        if (provider == null)
            return;
        if (context.Route.Route != CloudVideoApiRoute.OpenAi)
            return; // Grok/Kling routes do not document a cancel endpoint.

        var url = CloudVideoRoutes.CancelUrl(provider.BaseUrl, id);
        using var req = CloudModelCatalogResolver.CreateRequest(HttpMethod.Post, url, provider.ApiKey);
        using var resp = await SharedHttp.SendAsync(req, ct);
    }

    private async Task<CloudVideoResult> FetchContentAsync(
        string providerId,
        string id,
        CloudVideoStatus status,
        CancellationToken ct)
    {
        var context = ResolveJobContext(providerId, id);
        var provider = context.Provider ?? _keyStore.GetCloudProvider(providerId);
        if (provider == null)
            return CloudVideoResult.Fail("Cloud provider not found.");

        if (context.Route.Route != CloudVideoApiRoute.OpenAi)
            return await DownloadDirectAsync(status, ct);

        var contentUrl = CloudVideoRoutes.ContentUrl(provider.BaseUrl, id);
        string? contentError = null;
        try
        {
            using var req = CloudModelCatalogResolver.CreateRequest(HttpMethod.Get, contentUrl, provider.ApiKey);
            using var resp = await SharedHttp.SendAsync(req, ct);
            if (resp.IsSuccessStatusCode)
            {
                var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
                if (bytes.Length == 0)
                    return CloudVideoResult.Fail("The video provider returned an empty video.");
                return BuildContentResult(bytes, resp.Content.Headers.ContentType?.MediaType, status);
            }

            var body = await resp.Content.ReadAsStringAsync(ct);
            contentError = CloudModelCatalogResolver.FormatHttpError(resp.StatusCode, body);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            contentError = FriendlyNetworkError(ex);
        }

        if (!string.IsNullOrWhiteSpace(status.VideoUrl))
        {
            try
            {
                using var fallbackResp = await SharedHttp.GetAsync(status.VideoUrl, ct);
                if (fallbackResp.IsSuccessStatusCode)
                {
                    var bytes = await fallbackResp.Content.ReadAsByteArrayAsync(ct);
                    if (bytes.Length > 0)
                        return BuildContentResult(bytes, fallbackResp.Content.Headers.ContentType?.MediaType, status);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Prefer the original content endpoint error if both paths fail.
            }
        }

        return CloudVideoResult.Fail(contentError ?? "Could not download the generated video.");
    }

    private static async Task<CloudVideoResult> DownloadDirectAsync(
        CloudVideoStatus status,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(status.VideoUrl))
            return CloudVideoResult.Fail("Video generation completed but the provider did not return a video URL.");

        try
        {
            using var resp = await SharedHttp.GetAsync(status.VideoUrl, ct);
            if (!resp.IsSuccessStatusCode)
                return CloudVideoResult.Fail($"Could not download the generated video ({(int)resp.StatusCode}).");
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length == 0)
                return CloudVideoResult.Fail("The video provider returned an empty video.");
            return BuildContentResult(bytes, resp.Content.Headers.ContentType?.MediaType, status);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return CloudVideoResult.Fail("Video download failed: " + ex.Message);
        }
    }

    private static CloudVideoResult BuildContentResult(
        byte[] bytes,
        string? responseContentType,
        CloudVideoStatus status)
    {
        var contentType = string.IsNullOrWhiteSpace(responseContentType)
                          || !responseContentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase)
            ? "video/mp4"
            : responseContentType;
        return new CloudVideoResult(
            true,
            Bytes: bytes,
            ContentType: contentType,
            Extension: CloudVideoRoutes.ExtensionFor(contentType, status.VideoUrl),
            Model: status.Model,
            Duration: status.Duration);
    }

    private async Task CancelBestEffortAsync(string providerId, string id)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await CancelAsync(providerId, id, cts.Token);
        }
        catch
        {
            // Providers without a cancel route may return 404; cancellation is best effort.
        }
    }

    private CloudVideoJobContext ResolveJobContext(string providerId, string id) =>
        _jobs.TryGetValue(JobKey(providerId, id), out var context)
            ? context
            : new CloudVideoJobContext(
                new CloudVideoRouteInfo(CloudVideoApiRoute.OpenAi, ""),
                ImageToVideo: false,
                Provider: null);

    private static string JobKey(string providerId, string id) =>
        (providerId ?? "").Trim() + "|" + (id ?? "").Trim();

    private static bool IsRetryable(HttpStatusCode status) =>
        status is HttpStatusCode.RequestTimeout
            or HttpStatusCode.TooManyRequests
            or HttpStatusCode.InternalServerError
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout;

    private static string FriendlyNetworkError(Exception ex) =>
        "Cloud video generation failed: " + ex.Message;

    private sealed record CloudVideoJobContext(
        CloudVideoRouteInfo Route,
        bool ImageToVideo,
        CloudProviderConfig? Provider);
}
