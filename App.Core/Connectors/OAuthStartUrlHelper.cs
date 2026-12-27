using System.Net;
using System.Text.Json;

namespace App.Core.Connectors;

/// <summary>Pure URL and error handling for the desktop OAuth start handoff.</summary>
public static class OAuthStartUrlHelper
{
    /// <summary>Matches /api/oauth/{provider}/start without confusing it with callback/done URLs.</summary>
    public static bool IsStartUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;

        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 4
               && parts[0].Equals("api", StringComparison.OrdinalIgnoreCase)
               && parts[1].Equals("oauth", StringComparison.OrdinalIgnoreCase)
               && parts[3].Equals("start", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Resolves the provider redirect and only accepts a secure absolute destination.</summary>
    public static string? ResolveAuthorizationUrl(string? startUrl, string? location)
    {
        if (string.IsNullOrWhiteSpace(startUrl) || string.IsNullOrWhiteSpace(location)
            || location.Any(char.IsWhiteSpace)
            || !Uri.TryCreate(startUrl, UriKind.Absolute, out var startUri)
            || !Uri.TryCreate(location, UriKind.RelativeOrAbsolute, out var locationUri))
            return null;

        var resolved = locationUri.IsAbsoluteUri ? locationUri : new Uri(startUri, locationUri);
        return resolved.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            ? resolved.AbsoluteUri
            : null;
    }

    /// <summary>Turns an unsuccessful start response into a safe, actionable message.</summary>
    public static string GetErrorMessage(HttpStatusCode statusCode, string? body)
    {
        if (statusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            return "Your Wizionic session is no longer valid. Sign in again, then retry connecting the tool.";

        var detail = ReadMessage(body);
        if (!string.IsNullOrWhiteSpace(detail))
        {
            if (detail.Length > 240)
                detail = detail[..240] + "…";
            return $"Could not start OAuth: {detail}";
        }

        return $"Could not start OAuth (HTTP {(int)statusCode}).";
    }

    private static string? ReadMessage(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;

        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object
                   && document.RootElement.TryGetProperty("message", out var message)
                   && message.ValueKind == JsonValueKind.String
                ? message.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
