using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using App.Core.Cloud;

namespace App.Shared.Services.Cloud;

public enum CloudVideoApiRoute
{
    OpenAi,
    CometGrok,
    CometKlingModel,
    CometKlingOmni,
    Unsupported
}

public sealed record CloudVideoRouteInfo(
    CloudVideoApiRoute Route,
    string Model,
    string? Error = null);

/// <summary>
/// Pure helpers for cloud video routes: the OpenAI-style <c>/v1/videos</c> API
/// plus CometAPI's model-specific Grok and Kling endpoints.
/// </summary>
public static class CloudVideoRoutes
{
    public const string DefaultSize = "1280x720";

    private static readonly Regex SizePattern = new(@"^\d{2,5}x\d{2,5}$", RegexOptions.Compiled);

    private static readonly HashSet<string> KlingModelRouteIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "kling-4.0",
        "kling-3.0-turbo",
        "kling-3.0",
        "kling-2.6",
        "kling-2.5-turbo"
    };

    private static readonly HashSet<string> KlingOmniModelIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "kling-3.0-omni",
        "kling-o1"
    };

    public static CloudVideoRouteInfo ResolveRoute(string? baseUrl, string? model)
    {
        var raw = CloudVideoModelKind.BareName(model);
        if (string.IsNullOrWhiteSpace(raw))
            return new(CloudVideoApiRoute.OpenAi, "");

        if (!CloudImageRoutes.IsCometApi(baseUrl))
            return new(CloudVideoApiRoute.OpenAi, raw);

        var lower = raw.ToLowerInvariant();
        if (lower == "grok-imagine-video" || lower.StartsWith("grok-imagine-video-", StringComparison.Ordinal))
        {
            var effective = lower == "grok-imagine-video" ? "grok-imagine-video-1.5" : raw;
            return new(CloudVideoApiRoute.CometGrok, effective);
        }

        if (lower == "kling_video")
            return new(CloudVideoApiRoute.CometKlingModel, "kling-4.0");

        if (lower == "kling_omni_video")
            return new(CloudVideoApiRoute.CometKlingOmni, "kling-3.0-omni");

        if (KlingOmniModelIds.Contains(lower))
            return new(CloudVideoApiRoute.CometKlingOmni, raw);

        if (KlingModelRouteIds.Contains(lower))
            return new(CloudVideoApiRoute.CometKlingModel, raw);

        if (lower.StartsWith("kling", StringComparison.Ordinal))
        {
            return new(
                CloudVideoApiRoute.Unsupported,
                raw,
                $"The Kling model “{raw}” is not a standard text/image-to-video model on CometAPI. " +
                "Choose kling_video, kling_omni_video, or a concrete Kling video model such as kling-4.0.");
        }

        return new(CloudVideoApiRoute.OpenAi, raw);
    }

    public static string VideosUrl(string? baseUrl)
    {
        var normalized = CloudModelCatalogResolver.NormalizeBaseUrl(baseUrl).TrimEnd('/');
        return normalized.Length == 0 ? "" : normalized + "/videos";
    }

    public static string VideoUrl(string? baseUrl, string id) =>
        VideosUrl(baseUrl) + "/" + Uri.EscapeDataString((id ?? "").Trim());

    public static string ContentUrl(string? baseUrl, string id) =>
        VideoUrl(baseUrl, id) + "/content";

    public static string CancelUrl(string? baseUrl, string id) =>
        VideoUrl(baseUrl, id) + "/cancel";

    public static string GrokGenerationsUrl(string? baseUrl) =>
        CometOrigin(baseUrl) + "/grok/v1/videos/generations";

    public static string GrokStatusUrl(string? baseUrl, string id) =>
        CometOrigin(baseUrl) + "/grok/v1/videos/" + Uri.EscapeDataString((id ?? "").Trim());

    public static string KlingTextToVideoUrl(string? baseUrl, string model) =>
        CometOrigin(baseUrl) + "/text-to-video/" + Uri.EscapeDataString((model ?? "").Trim());

    public static string KlingImageToVideoUrl(string? baseUrl, string model) =>
        CometOrigin(baseUrl) + "/image-to-video/" + Uri.EscapeDataString((model ?? "").Trim());

    public static string KlingOmniVideoUrl(string? baseUrl, string model) =>
        CometOrigin(baseUrl) + "/omni-video/" + Uri.EscapeDataString((model ?? "").Trim());

    public static string KlingTasksUrl(string? baseUrl, string id) =>
        CometOrigin(baseUrl) + "/tasks?task_ids=" + Uri.EscapeDataString((id ?? "").Trim());

    public static string KlingLegacyQueryUrl(string? baseUrl, string action, string id) =>
        CometOrigin(baseUrl) + "/kling/v1/videos/" + action.Trim('/') + "/" +
        Uri.EscapeDataString((id ?? "").Trim());

    private static string CometOrigin(string? baseUrl) =>
        CloudImageRoutes.Origin(baseUrl).TrimEnd('/');

    public static string NormalizeSize(string? size, string fallback = DefaultSize)
    {
        var value = (size ?? "").Trim().ToLowerInvariant().Replace('×', 'x');
        return SizePattern.IsMatch(value) ? value : fallback;
    }

    public static Dictionary<string, string> BuildStartFields(
        string model,
        string prompt,
        int seconds,
        string? size = null)
    {
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["model"] = (model ?? "").Trim(),
            ["prompt"] = (prompt ?? "").Trim(),
            ["seconds"] = Math.Clamp(seconds <= 0 ? 4 : seconds, 1, 60)
                .ToString(CultureInfo.InvariantCulture),
            ["size"] = NormalizeSize(size)
        };
    }

    public static string BuildGrokRequestJson(
        string model,
        string prompt,
        int seconds,
        string? size,
        byte[]? imageBytes = null,
        string? imageContentType = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["model"] = (model ?? "grok-imagine-video-1.5").Trim(),
            ["prompt"] = (prompt ?? "").Trim(),
            ["duration"] = Math.Clamp(seconds <= 0 ? 4 : seconds, 1, 15),
            ["resolution"] = ResolutionFor(size, "480p", "720p", "1080p")
        };
        if (imageBytes is { Length: > 0 })
        {
            var mime = CloudImageRoutes.DetectImageMime(imageBytes, imageContentType);
            body["image"] = new Dictionary<string, object?>
            {
                ["url"] = $"data:{mime};base64,{Convert.ToBase64String(imageBytes)}"
            };
        }
        return JsonSerializer.Serialize(body);
    }

    public static string BuildKlingModelRequestJson(
        string model,
        string prompt,
        int seconds,
        string? size,
        bool imageToVideo,
        byte[]? imageBytes = null)
    {
        var body = new Dictionary<string, object?>();
        if (imageToVideo)
        {
            var contents = new List<Dictionary<string, object?>>();
            if (!string.IsNullOrWhiteSpace(prompt))
                contents.Add(new() { ["type"] = "prompt", ["text"] = prompt.Trim() });
            if (imageBytes is { Length: > 0 })
                contents.Add(new() { ["type"] = "first_frame", ["url"] = Convert.ToBase64String(imageBytes) });
            body["contents"] = contents;
        }
        else
        {
            body["prompt"] = (prompt ?? "").Trim();
        }

        body["settings"] = new Dictionary<string, object?>
        {
            ["resolution"] = ResolutionFor(size, "720p", "720p", "1080p"),
            ["duration"] = NormalizeKlingDuration(model, seconds)
        };
        return JsonSerializer.Serialize(body);
    }

    public static string BuildKlingOmniRequestJson(
        string model,
        string prompt,
        int seconds,
        string? size,
        byte[]? imageBytes = null)
    {
        var contents = new List<Dictionary<string, object?>>();
        if (!string.IsNullOrWhiteSpace(prompt))
            contents.Add(new() { ["type"] = "prompt", ["text"] = prompt.Trim() });
        if (imageBytes is { Length: > 0 })
            contents.Add(new() { ["type"] = "first_frame", ["url"] = Convert.ToBase64String(imageBytes) });

        var settings = new Dictionary<string, object?>
        {
            ["resolution"] = ResolutionFor(size, "720p", "720p", "1080p"),
            ["duration"] = NormalizeKlingDuration(model, seconds)
        };
        if (string.Equals(model, "kling-3.0-omni", StringComparison.OrdinalIgnoreCase))
            settings["multi_shot"] = false;
        if (!string.Equals(model, "kling-4.0", StringComparison.OrdinalIgnoreCase))
            settings["audio"] = "off";

        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["contents"] = contents,
            ["settings"] = settings
        });
    }

    public static int NormalizeKlingDuration(string model, int seconds)
    {
        var value = seconds <= 0 ? 5 : seconds;
        var lower = (model ?? "").Trim().ToLowerInvariant();
        if (lower.StartsWith("kling-2.", StringComparison.Ordinal))
            return value <= 7 ? 5 : 10;
        if (lower == "kling-o1")
            return Math.Clamp(value, 3, 10);
        if (lower == "kling-4.0")
            return Math.Clamp(value, 3, 30);
        return Math.Clamp(value, 3, 15);
    }

    public static string GrokResolution(string? size) => ResolutionFor(size, "480p", "720p", "1080p");

    public static CloudVideoStartResult ParseStartResponse(string json, string fallbackModel)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var error = ReadErrorMessage(root);
            if (!string.IsNullOrWhiteSpace(error))
                return CloudVideoStartResult.Fail(error);

            var id = ReadString(root, "id")
                     ?? ReadString(root, "task_id")
                     ?? ReadString(root, "taskId");
            if (string.IsNullOrWhiteSpace(id))
                return CloudVideoStartResult.Fail("The video provider did not return a video job id.");

            return new CloudVideoStartResult(
                true,
                Id: id,
                Status: NormalizeStatus(ReadString(root, "status") ?? "queued"),
                Model: ReadString(root, "model") ?? fallbackModel);
        }
        catch (Exception ex)
        {
            return CloudVideoStartResult.Fail("Could not parse video start response: " + ex.Message);
        }
    }

    public static CloudVideoStartResult ParseGrokStartResponse(string json, string fallbackModel)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var error = ReadEnvelopeError(root) ?? ReadErrorMessage(root);
            if (!string.IsNullOrWhiteSpace(error))
                return CloudVideoStartResult.Fail(error);

            var id = ReadString(root, "request_id")
                     ?? ReadString(root, "id")
                     ?? ReadString(root, "task_id");
            if (string.IsNullOrWhiteSpace(id))
                return CloudVideoStartResult.Fail("Grok did not return a video request id.");

            return new CloudVideoStartResult(
                true,
                Id: id,
                Status: "queued",
                Model: ReadString(root, "model") ?? fallbackModel);
        }
        catch (Exception ex)
        {
            return CloudVideoStartResult.Fail("Could not parse Grok video start response: " + ex.Message);
        }
    }

    public static CloudVideoStartResult ParseKlingStartResponse(string json, string fallbackModel)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var error = ReadEnvelopeError(root) ?? ReadErrorMessage(root);
            if (!string.IsNullOrWhiteSpace(error))
                return CloudVideoStartResult.Fail(error);

            var task = root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
                ? data
                : root;
            var id = ReadString(task, "id")
                     ?? ReadString(task, "task_id")
                     ?? ReadString(root, "id")
                     ?? ReadString(root, "task_id");
            if (string.IsNullOrWhiteSpace(id))
                return CloudVideoStartResult.Fail("Kling did not return a video task id.");

            return new CloudVideoStartResult(
                true,
                Id: id,
                Status: NormalizeStatus(
                    ReadString(task, "status")
                    ?? ReadString(task, "task_status")
                    ?? ReadString(root, "status")
                    ?? "queued"),
                Model: ReadString(task, "model") ?? ReadString(root, "model") ?? fallbackModel);
        }
        catch (Exception ex)
        {
            return CloudVideoStartResult.Fail("Could not parse Kling video start response: " + ex.Message);
        }
    }

    public static CloudVideoStatus ParseStatus(string json, string fallbackId)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var id = ReadString(root, "id")
                     ?? ReadString(root, "task_id")
                     ?? ReadString(root, "taskId")
                     ?? fallbackId;
            var rawStatus = ReadString(root, "status")
                            ?? ReadString(root, "state")
                            ?? "";
            var status = NormalizeStatus(rawStatus);
            var error = ReadErrorMessage(root);
            if (string.IsNullOrWhiteSpace(status) && !string.IsNullOrWhiteSpace(error))
                status = "failed";
            if ((status is "failed" or "canceled") && string.IsNullOrWhiteSpace(error))
                error = status == "canceled" ? "Video generation was canceled." : "Video generation failed.";

            return new CloudVideoStatus(
                Id: string.IsNullOrWhiteSpace(id) ? fallbackId : id,
                Status: status,
                Model: ReadString(root, "model"),
                Progress: ReadProgress(root),
                VideoUrl: ReadVideoUrl(root),
                Error: error,
                Duration: ReadVideoDuration(root) ?? ReadDuration(root, "duration"));
        }
        catch (Exception ex)
        {
            return new CloudVideoStatus(
                fallbackId,
                "failed",
                Error: "Could not parse video status response: " + ex.Message);
        }
    }

    public static CloudVideoStatus ParseGrokStatus(
        string json,
        string fallbackId,
        string? fallbackModel = null)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var id = ReadString(root, "request_id")
                     ?? ReadString(root, "id")
                     ?? fallbackId;
            var rawStatus = ReadString(root, "status");
            var error = ReadEnvelopeError(root) ?? ReadErrorMessage(root);
            var status = NormalizeStatus(rawStatus);
            if (string.IsNullOrWhiteSpace(status))
                status = string.IsNullOrWhiteSpace(error) ? "queued" : "failed";
            if (status == "failed" && string.IsNullOrWhiteSpace(error))
            {
                error = string.Equals(rawStatus, "expired", StringComparison.OrdinalIgnoreCase)
                    ? "The Grok video job expired before it completed."
                    : "Grok video generation failed.";
            }

            return new CloudVideoStatus(
                Id: string.IsNullOrWhiteSpace(id) ? fallbackId : id,
                Status: status,
                Model: ReadString(root, "model") ?? fallbackModel,
                Progress: ReadProgress(root),
                VideoUrl: ReadVideoUrl(root),
                Error: error,
                Duration: ReadVideoDuration(root) ?? ReadDuration(root, "duration"));
        }
        catch (Exception ex)
        {
            return new CloudVideoStatus(
                fallbackId,
                "failed",
                Model: fallbackModel,
                Error: "Could not parse Grok video status response: " + ex.Message);
        }
    }

    public static CloudVideoStatus ParseKlingTaskStatus(
        string json,
        string fallbackId,
        string? fallbackModel = null)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var envelopeError = ReadEnvelopeError(root) ?? ReadErrorMessage(root);
            var task = ResolveKlingTask(root);
            var rawStatus = ReadString(task, "status")
                            ?? ReadString(task, "task_status")
                            ?? ReadString(root, "status")
                            ?? "";
            var status = NormalizeStatus(rawStatus);
            var error = envelopeError;
            if (status == "failed" && string.IsNullOrWhiteSpace(error))
            {
                error = ReadString(task, "message")
                        ?? ReadString(task, "task_status_msg")
                        ?? ReadString(task, "error")
                        ?? "Kling video generation failed.";
            }
            if (string.IsNullOrWhiteSpace(status) && !string.IsNullOrWhiteSpace(error))
                status = "failed";

            var id = ReadString(task, "id")
                     ?? ReadString(task, "task_id")
                     ?? fallbackId;
            return new CloudVideoStatus(
                Id: string.IsNullOrWhiteSpace(id) ? fallbackId : id,
                Status: status,
                Model: ReadString(task, "model") ?? ReadString(root, "model") ?? fallbackModel,
                Progress: ReadProgress(task),
                VideoUrl: ReadKlingVideoUrl(task),
                Error: error,
                Duration: ReadKlingDuration(task));
        }
        catch (Exception ex)
        {
            return new CloudVideoStatus(
                fallbackId,
                "failed",
                Model: fallbackModel,
                Error: "Could not parse Kling video status response: " + ex.Message);
        }
    }

    public static string NormalizeStatus(string? status)
    {
        var value = (status ?? "").Trim().ToLowerInvariant().Replace('-', '_').Replace(' ', '_');
        return value switch
        {
            "queued" or "pending" or "starting" or "submitted" or "accepted" => "queued",
            "in_progress" or "processing" or "running" or "generating" => "in_progress",
            "completed" or "complete" or "succeeded" or "succeed" or "success" or "ready" or "done" => "completed",
            "failed" or "failure" or "error" or "errored" or "expired" => "failed",
            "canceled" or "cancelled" => "canceled",
            _ => value
        };
    }

    public static string ExtensionFor(string? contentType, string? url = null)
    {
        var ct = (contentType ?? "").ToLowerInvariant();
        var link = (url ?? "").ToLowerInvariant();
        if (ct.Contains("webm", StringComparison.Ordinal)
            || link.Contains(".webm", StringComparison.Ordinal))
        {
            return "webm";
        }
        if (ct.Contains("webp", StringComparison.Ordinal))
            return "webp";
        if (ct.Contains("avi", StringComparison.Ordinal)
            || ct.Contains("msvideo", StringComparison.Ordinal)
            || link.Contains(".avi", StringComparison.Ordinal))
        {
            return "avi";
        }
        if (ct.Contains("quicktime", StringComparison.Ordinal)
            || link.Contains(".mov", StringComparison.Ordinal))
        {
            return "mov";
        }
        return "mp4";
    }

    private static string ResolutionFor(string? size, string low, string mid, string high)
    {
        var normalized = NormalizeSize(size);
        var parts = normalized.Split('x');
        if (parts.Length == 2
            && int.TryParse(parts[0], out var width)
            && int.TryParse(parts[1], out var height))
        {
            var max = Math.Max(width, height);
            if (max >= 1920)
                return high;
            if (max <= 854)
                return low;
        }
        return mid;
    }

    private static JsonElement ResolveKlingTask(JsonElement root)
    {
        if (root.TryGetProperty("data", out var data))
        {
            if (data.ValueKind == JsonValueKind.Array && data.GetArrayLength() > 0
                && data[0].ValueKind == JsonValueKind.Object)
            {
                return data[0];
            }
            if (data.ValueKind == JsonValueKind.Object)
                return data;
        }
        return root;
    }

    private static string? ReadKlingVideoUrl(JsonElement task)
    {
        if (task.TryGetProperty("outputs", out var outputs) && outputs.ValueKind == JsonValueKind.Array)
        {
            string? fallback = null;
            foreach (var output in outputs.EnumerateArray())
            {
                if (output.ValueKind != JsonValueKind.Object)
                    continue;
                var url = ReadString(output, "url");
                if (string.IsNullOrWhiteSpace(url))
                    continue;
                var type = ReadString(output, "type");
                if (string.Equals(type, "video", StringComparison.OrdinalIgnoreCase))
                    return url;
                fallback ??= url;
            }
            if (!string.IsNullOrWhiteSpace(fallback))
                return fallback;
        }

        if (task.TryGetProperty("task_result", out var result) && result.ValueKind == JsonValueKind.Object
            && result.TryGetProperty("videos", out var videos)
            && videos.ValueKind == JsonValueKind.Array)
        {
            foreach (var video in videos.EnumerateArray())
            {
                var url = video.ValueKind == JsonValueKind.Object ? ReadString(video, "url") : null;
                if (!string.IsNullOrWhiteSpace(url))
                    return url;
            }
        }

        return ReadVideoUrl(task);
    }

    private static double? ReadKlingDuration(JsonElement task)
    {
        if (task.TryGetProperty("outputs", out var outputs) && outputs.ValueKind == JsonValueKind.Array)
        {
            foreach (var output in outputs.EnumerateArray())
            {
                if (output.ValueKind == JsonValueKind.Object)
                {
                    var duration = ReadDuration(output, "duration");
                    if (duration.HasValue)
                        return duration;
                }
            }
        }

        if (task.TryGetProperty("task_result", out var result) && result.ValueKind == JsonValueKind.Object
            && result.TryGetProperty("videos", out var videos)
            && videos.ValueKind == JsonValueKind.Array)
        {
            foreach (var video in videos.EnumerateArray())
            {
                if (video.ValueKind == JsonValueKind.Object)
                {
                    var duration = ReadDuration(video, "duration");
                    if (duration.HasValue)
                        return duration;
                }
            }
        }

        return ReadVideoDuration(task) ?? ReadDuration(task, "duration");
    }

    private static string? ReadVideoUrl(JsonElement root)
    {
        foreach (var name in new[] { "video_url", "videoUrl", "output_url", "result_url", "url" })
        {
            var value = ReadString(root, name);
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }

        if (root.TryGetProperty("video", out var video) && video.ValueKind == JsonValueKind.Object)
        {
            var value = ReadString(video, "url");
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }

        foreach (var containerName in new[] { "result", "output", "data" })
        {
            if (!root.TryGetProperty(containerName, out var container)
                || container.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            foreach (var name in new[] { "video_url", "videoUrl", "url" })
            {
                var value = ReadString(container, name);
                if (!string.IsNullOrWhiteSpace(value))
                    return value;
            }
        }

        return null;
    }

    private static double? ReadVideoDuration(JsonElement root)
    {
        if (root.TryGetProperty("video", out var video) && video.ValueKind == JsonValueKind.Object)
        {
            var duration = ReadDuration(video, "duration");
            if (duration.HasValue)
                return duration;
        }
        return null;
    }

    private static double? ReadDuration(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var el))
            return null;

        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var number))
            return number > 0 ? number : null;
        if (el.ValueKind == JsonValueKind.String)
        {
            var text = (el.GetString() ?? "").Trim();
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                && parsed > 0)
            {
                return parsed;
            }
        }
        return null;
    }

    private static double? ReadProgress(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("progress", out var el))
            return null;

        double? value = null;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var number))
            value = number;
        else if (el.ValueKind == JsonValueKind.String)
        {
            var text = (el.GetString() ?? "").Trim().TrimEnd('%');
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                value = parsed;
        }

        return value is null ? null : Math.Clamp(value.Value, 0, 100);
    }

    private static string? ReadErrorMessage(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return null;

        if (root.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
        {
            var message = FormatError(error);
            if (!string.IsNullOrWhiteSpace(message))
                return message;
        }

        foreach (var name in new[] { "error_message", "errorMessage", "fail_reason", "failure_reason" })
        {
            var message = ReadString(root, name);
            if (!string.IsNullOrWhiteSpace(message))
                return message;
        }

        return null;
    }

    private static string? ReadEnvelopeError(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("code", out var code))
            return null;

        var success = false;
        if (code.ValueKind == JsonValueKind.Number && code.TryGetInt64(out var numeric))
            success = numeric == 0;
        else if (code.ValueKind == JsonValueKind.String)
        {
            var text = (code.GetString() ?? "").Trim();
            success = text == "0" || text.Equals("success", StringComparison.OrdinalIgnoreCase);
        }

        if (success)
            return null;

        var message = ReadString(root, "message")
                      ?? ReadString(root, "msg")
                      ?? ReadString(root, "error");
        return string.IsNullOrWhiteSpace(message)
            ? "Video provider returned an error code " + code
            : message;
    }

    private static string FormatError(JsonElement error)
    {
        if (error.ValueKind == JsonValueKind.String)
            return error.GetString() ?? "";
        if (error.ValueKind == JsonValueKind.Object)
        {
            foreach (var name in new[] { "message", "detail", "error", "msg" })
            {
                if (!error.TryGetProperty(name, out var inner))
                    continue;
                if (inner.ValueKind == JsonValueKind.String)
                    return inner.GetString() ?? "";
                if (inner.ValueKind == JsonValueKind.Object)
                    return FormatError(inner);
            }
        }
        return error.ValueKind == JsonValueKind.Undefined || error.ValueKind == JsonValueKind.Null
            ? ""
            : error.ToString();
    }

    private static string? ReadString(JsonElement root, string property) =>
        root.ValueKind == JsonValueKind.Object
        && root.TryGetProperty(property, out var el)
        && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;
}
