using System.Text.Json;
using System.Text.RegularExpressions;
using App.Core.Cloud;

namespace App.Shared.Services.Cloud;

public enum CloudImageApiRoute
{
    OpenAi,
    CometFlux,
    CometGemini
}

/// <summary>
/// Provider-specific image API routes and payload helpers for providers that do not expose
/// every image model on the OpenAI-compatible <c>/images</c> endpoints (CometAPI FLUX and
/// Gemini/Nano Banana models).
/// </summary>
public static class CloudImageRoutes
{
    private const string CometHost = "api.cometapi.com";

    public static CloudImageApiRoute Resolve(string? baseUrl, string? model)
    {
        if (!IsCometApi(baseUrl))
            return CloudImageApiRoute.OpenAi;

        var name = BareModelName(model).ToLowerInvariant();
        if (name.Length == 0)
            return CloudImageApiRoute.OpenAi;

        if (name.StartsWith("gemini-", StringComparison.Ordinal)
            && (name.Contains("-image", StringComparison.Ordinal)
                || name.Contains("nano-banana", StringComparison.Ordinal)))
        {
            return CloudImageApiRoute.CometGemini;
        }

        if (name.StartsWith("flux-3", StringComparison.Ordinal))
            return CloudImageApiRoute.CometFlux;

        return CloudImageApiRoute.OpenAi;
    }

    public static bool IsCometApi(string? baseUrl)
    {
        var normalized = CloudModelCatalogResolver.NormalizeBaseUrl(baseUrl);
        if (!Uri.TryCreate(normalized, UriKind.Absolute, out var uri))
            return false;

        return uri.Host.Equals(CometHost, StringComparison.OrdinalIgnoreCase)
               || uri.Host.EndsWith(".cometapi.com", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Scheme + host for native Comet routes (strips the OpenAI-compatible /v1 suffix).</summary>
    public static string Origin(string? baseUrl)
    {
        var normalized = CloudModelCatalogResolver.NormalizeBaseUrl(baseUrl);
        if (!Uri.TryCreate(normalized, UriKind.Absolute, out var uri))
            return normalized.TrimEnd('/');
        return uri.GetLeftPart(UriPartial.Authority);
    }

    public static string BareModelName(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
            return "";
        return CloudModelId.TryParse(model, out _, out var name) ? name : model.Trim();
    }

    public static string DetectImageMime(byte[]? bytes, string? fallback = null)
    {
        if (bytes is { Length: >= 3 }
            && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return "image/jpeg";
        if (bytes is { Length: >= 4 }
            && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            return "image/png";
        if (bytes is { Length: >= 12 }
            && bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F'
            && bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P')
            return "image/webp";
        return string.IsNullOrWhiteSpace(fallback) ? "image/png" : fallback!;
    }

    public static string BuildGeminiRequestJson(string prompt, byte[]? imageBytes = null, string? contentType = null)
    {
        var parts = new List<Dictionary<string, object?>>
        {
            new() { ["text"] = prompt }
        };
        if (imageBytes is { Length: > 0 })
        {
            parts.Add(new Dictionary<string, object?>
            {
                ["inline_data"] = new Dictionary<string, object?>
                {
                    ["mime_type"] = DetectImageMime(imageBytes, contentType),
                    ["data"] = Convert.ToBase64String(imageBytes)
                }
            });
        }

        var body = new Dictionary<string, object?>
        {
            ["contents"] = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["role"] = "user",
                    ["parts"] = parts
                }
            },
            ["generationConfig"] = new Dictionary<string, object?>
            {
                ["responseModalities"] = new[] { "TEXT", "IMAGE" }
            }
        };
        return JsonSerializer.Serialize(body);
    }

    public static bool TryParseGeminiImage(string json, out string? base64, out string? error)
    {
        base64 = null;
        error = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var err))
            {
                error = FormatErrorObject(err);
                return false;
            }

            if (!root.TryGetProperty("candidates", out var candidates)
                || candidates.ValueKind != JsonValueKind.Array)
            {
                error = "Gemini response returned no candidates.";
                return false;
            }

            string? lastImage = null;
            foreach (var candidate in candidates.EnumerateArray())
            {
                if (!candidate.TryGetProperty("content", out var content)
                    || content.ValueKind != JsonValueKind.Object
                    || !content.TryGetProperty("parts", out var parts)
                    || parts.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var part in parts.EnumerateArray())
                {
                    if (part.TryGetProperty("thought", out var thought)
                        && thought.ValueKind == JsonValueKind.True)
                    {
                        continue;
                    }

                    var data = ReadInlineImageData(part);
                    if (!string.IsNullOrWhiteSpace(data))
                        lastImage = data;
                }
            }

            if (string.IsNullOrWhiteSpace(lastImage))
            {
                error = "Gemini response returned no image data.";
                return false;
            }

            base64 = lastImage;
            return true;
        }
        catch (Exception ex)
        {
            error = "Could not parse Gemini image response: " + ex.Message;
            return false;
        }
    }

    private static string? ReadInlineImageData(JsonElement part)
    {
        foreach (var name in new[] { "inlineData", "inline_data" })
        {
            if (!part.TryGetProperty(name, out var inline)
                || inline.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (inline.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.String)
                return data.GetString();
        }

        return null;
    }

    public static string BuildFluxRequestJson(string prompt, byte[]? imageBytes = null, string? contentType = null)
    {
        // Submit asynchronously so Comet returns a task id instead of hitting its ~200 s
        // synchronous polling limit (504 "flux sync timed out"); the caller polls get_result.
        var body = new Dictionary<string, object?>
        {
            ["prompt"] = prompt,
            ["async"] = true,
            ["output_format"] = "png"
        };
        if (imageBytes is { Length: > 0 })
        {
            // The native BFL-compatible Comet route accepts reference images as URLs or base64.
            body["images"] = new[] { Convert.ToBase64String(imageBytes) };
        }

        return JsonSerializer.Serialize(body);
    }

    /// <summary>
    /// Recover a task id from a Comet error body such as
    /// "flux sync timed out after 200 polis (~200s): task=f7eefc2a-...".
    /// </summary>
    public static string? TryExtractFluxTaskId(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;

        var match = Regex.Match(
            body,
            @"\btask(?:[_\s]*id)?[""']?\s*[:=]\s*[""']?([A-Za-z0-9_-]{8,})",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value : null;
    }

    public static FluxRouteResult ParseFluxResult(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var status = root.TryGetProperty("status", out var statusEl)
                         && statusEl.ValueKind == JsonValueKind.String
                ? statusEl.GetString() ?? ""
                : "";

            if (root.TryGetProperty("error", out var errorEl))
            {
                var message = FormatErrorObject(errorEl);
                if (!string.IsNullOrWhiteSpace(message))
                    return new FluxRouteResult(false, null, null, message);
            }

            if (IsErrorStatus(status))
            {
                var details = root.TryGetProperty("details", out var detailsEl) ? detailsEl.ToString() : null;
                var message = string.IsNullOrWhiteSpace(details)
                    ? $"FLUX task failed ({status})."
                    : $"FLUX task failed ({status}): {details}";
                return new FluxRouteResult(false, null, null, message);
            }

            if (status.Equals("Ready", StringComparison.OrdinalIgnoreCase)
                && root.TryGetProperty("result", out var result)
                && result.ValueKind == JsonValueKind.Object
                && result.TryGetProperty("sample", out var sample)
                && sample.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(sample.GetString()))
            {
                return new FluxRouteResult(true, sample.GetString(), null, null);
            }

            var id = root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
                ? idEl.GetString()
                : null;
            if (!string.IsNullOrWhiteSpace(id))
                return new FluxRouteResult(false, null, id, null);

            return new FluxRouteResult(false, null, null,
                string.IsNullOrWhiteSpace(status)
                    ? "FLUX response did not include an image or task id."
                    : $"FLUX task did not complete ({status}).");
        }
        catch (Exception ex)
        {
            return new FluxRouteResult(false, null, null, "Could not parse FLUX response: " + ex.Message);
        }
    }

    private static bool IsErrorStatus(string status) =>
        status.Equals("Error", StringComparison.OrdinalIgnoreCase)
        || status.Equals("Failed", StringComparison.OrdinalIgnoreCase)
        || status.Equals("Failure", StringComparison.OrdinalIgnoreCase)
        || status.Equals("Task not found", StringComparison.OrdinalIgnoreCase)
        || status.Equals("Request Moderated", StringComparison.OrdinalIgnoreCase)
        || status.Equals("Content Moderated", StringComparison.OrdinalIgnoreCase);

    private static string FormatErrorObject(JsonElement error)
    {
        if (error.ValueKind == JsonValueKind.String)
            return error.GetString() ?? "";
        if (error.ValueKind == JsonValueKind.Object)
        {
            if (error.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.String)
                return msg.GetString() ?? "";
            if (error.TryGetProperty("error", out var inner))
                return FormatErrorObject(inner);
        }
        return error.ToString();
    }
}

public sealed record FluxRouteResult(bool Ready, string? ImageUrl, string? TaskId, string? Error);
