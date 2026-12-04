namespace App.Core.Tools;

/// <summary>
/// Which provider the built-in web search tool should use.
/// <see cref="Automatic"/> uses Custom when configured, then Wizionic Search,
/// then DuckDuckGo. Page reading always uses Jina Reader.
/// </summary>
public enum WebSearchProviderKind
{
    Automatic = 0,
    WizionicSearch = 1,
    DuckDuckGo = 2,
    Custom = 3
}

public static class WebSearchDefaults
{
    public const WebSearchProviderKind Provider = WebSearchProviderKind.Automatic;

    /// <summary>Optional server-side SearXNG base URL, e.g. http://searxng-core:8081.</summary>
    public const string SearXngBaseUrlEnvVar = "SEARXNG_BASE_URL";
    /// <summary>Optional shared secret for a proxy in front of Wizionic Search (server-side only).</summary>
    public const string SearXngApiKeyEnvVar = "SEARXNG_API_KEY";

    /// <summary>Placeholder replaced with the URL-encoded query in a Custom search URL.</summary>
    public const string CustomQueryPlaceholder = "{query}";
    /// <summary>Default header for a Custom search API key.</summary>
    public const string CustomApiKeyHeader = "X-API-Key";

    /// <summary>Cap page text returned to the model so a huge page cannot flood the context.</summary>
    public const int MaxSummaryChars = 60_000;
}

/// <summary>Result of the Settings → Web search "Test" button.</summary>
public sealed record WebSearchTestResult(
    bool Ok,
    string Message,
    string? Provider = null,
    int ResultCount = 0);
