using App.Core.Tools;
using HtmlAgilityPack;
using Microsoft.Extensions.AI;
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace App.Services.Tools;

/// <summary>
/// App-level tools exposed to models via Microsoft.Extensions.AI function calling.
/// These let capable models (many on OpenRouter, some on other providers) autonomously
/// use web search, page summarization, etc. "when they need to".
///
/// Search can use a user-configured Custom endpoint, the server's Wizionic Search
/// (SearXNG), or DuckDuckGo. Page reading always uses Jina Reader.
/// </summary>
public static class AppTools
{
    private const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36";

    private static readonly HttpClient _http = new HttpClient
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    private static string? _searXngBaseUrl;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    /// <summary>
    /// Called from Program.cs with appsettings/env so host-side tools can use Wizionic Search.
    /// Clients never receive this URL.
    /// </summary>
    public static void ConfigureSearXng(string? baseUrl)
        => _searXngBaseUrl = NormalizeBaseUrl(baseUrl);

    /// <summary>
    /// Search the web using the configured provider (Custom when configured, then Wizionic
    /// Search, otherwise DuckDuckGo). Returns numbered Title / URL / Snippet results.
    /// </summary>
    [Description("Search the web for current, recent, or upcoming/future information (e.g. sports tournaments, events, forecasts, results). Use this when the user asks about recent events, prices, facts, news, weather forecasts, or anything that may have changed or will change. You can find info about future events via search. Strongly prefer official results pages or Omnipong-style tournament sites over social media. Always consider following up the best 1-2 links with summarize_url for full details. Returns top results with titles, links, and short snippets.")]
    public static Task<string> SearchWeb(
        [Description("The search query, e.g. '2026 Butterfly MAY BTTC Tournament Omnipong winner' or 'latest news on AI regulation'")] string query,
        [Description("Maximum number of results to return (1-10). Default 5.")] int maxResults = 5)
        => SearchWebAsync(query, maxResults, WebSearchDefaults.Provider, null, null);

    /// <summary>Provider-aware search used by the WASM/MAUI tool proxy.</summary>
    public static async Task<string> SearchWebAsync(
        string query,
        int maxResults,
        WebSearchProviderKind provider,
        string? customSearchUrl,
        string? customSearchApiKey,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            return "No query provided.";

        maxResults = Math.Clamp(maxResults, 1, 10);
        var run = await RunSearchAsync(
            query.Trim(), maxResults, provider, customSearchUrl, customSearchApiKey, ct);

        return run.Ok ? run.Text : run.Error;
    }

    /// <summary>Tests the selected search configuration without running a user search.</summary>
    public static async Task<WebSearchTestResult> TestWebSearchAsync(
        WebSearchProviderKind provider,
        string? customSearchUrl,
        string? customSearchApiKey,
        CancellationToken ct = default)
    {
        var run = await RunSearchAsync(
            "OpenAI", 1, provider, customSearchUrl, customSearchApiKey, ct);

        if (!run.Ok)
        {
            // For an explicit provider, HTTP/auth/network success with an empty result
            // set still proves the configuration is reachable. Automatic keeps the full
            // error so one provider's 401 cannot be hidden by another's empty results.
            if (provider != WebSearchProviderKind.Automatic
                && (run.Error.Contains("returned no results", StringComparison.OrdinalIgnoreCase)
                    || run.Error.Contains("returned no usable results", StringComparison.OrdinalIgnoreCase)
                    || run.Error.Contains("no useful results", StringComparison.OrdinalIgnoreCase)))
            {
                return new WebSearchTestResult(
                    true,
                    $"{DisplayName(provider)} responded but returned no results for the test query.",
                    DisplayName(provider));
            }

            return new WebSearchTestResult(false, run.Error, DisplayName(provider));
        }

        var actual = run.Actual ?? provider;
        var message = provider == WebSearchProviderKind.Automatic
            ? $"Automatic used {DisplayName(actual)}."
            : $"{DisplayName(actual)} works.";

        return new WebSearchTestResult(true, message, DisplayName(actual));
    }

    /// <summary>
    /// Fetch and return clean, readable content/summary of any web page using Jina Reader.
    /// </summary>
    [Description("You have the full ability to fetch and summarize ANY specific website or URL using this tool. Use it to browse specific sites like NOAA, government pages, news articles, etc. when the user asks for content from a particular website. Returns clean text/markdown summary.")]
    public static Task<string> SummarizeUrl(
        [Description("The full http(s) URL of the page to read/summarize.")] string url)
        => SummarizeWithJinaAsync(url, CancellationToken.None);

    /// <summary>Simple always-available tool for the current UTC time.</summary>
    [Description("Get the current date and time in UTC. Use when the user or task needs to know the present moment (e.g. 'what day is it?', relative time calculations, or freshness of information).")]
    public static string GetCurrentTimeUtc()
    {
        return DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss 'UTC'");
    }

    /// <summary>Evaluate a basic arithmetic expression safely.</summary>
    [Description("Safely evaluate a simple math expression (supports + - * / parentheses and numbers). Use when the user asks to calculate something.")]
    public static string Calculate(
        [Description("The arithmetic expression to evaluate, e.g. '2 + 2 * (3 - 1)' or '15 / 3'")] string expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
            return "No expression provided.";

        try
        {
            var table = new System.Data.DataTable();
            var result = table.Compute(expression, string.Empty);
            return $"The result of {expression} is {result}.";
        }
        catch (Exception ex)
        {
            return $"Could not evaluate the expression '{expression}': {ex.Message}. Please provide a valid arithmetic expression.";
        }
    }

    /// <summary>Get current weather using the free Open-Meteo API (no key required).</summary>
    [Description("Get current weather or a short-term forecast for a geographic location by latitude and longitude. Supports current conditions and daily forecasts up to 7 days.")]
    public static async Task<string> GetCurrentWeather(
        [Description("Latitude of the location")] double latitude,
        [Description("Longitude of the location")] double longitude,
        [Description("Temperature unit: 'celsius' (default) or 'fahrenheit'")] string units = "celsius",
        [Description("Number of forecast days (0 = current conditions only, 1-7 for daily forecast including tomorrow). Default 0.")] int forecastDays = 0)
    {
        try
        {
            string tempUnit = units.Equals("fahrenheit", StringComparison.OrdinalIgnoreCase) ? "fahrenheit" : "celsius";
            string unitParam = tempUnit == "fahrenheit" ? "fahrenheit" : "celsius";

            string url;
            if (forecastDays > 0)
            {
                url = $"https://api.open-meteo.com/v1/forecast?latitude={latitude}&longitude={longitude}&daily=temperature_2m_max,temperature_2m_min,weather_code,precipitation_probability_max&forecast_days={Math.Clamp(forecastDays, 1, 7)}&temperature_unit={unitParam}";
            }
            else
            {
                url = $"https://api.open-meteo.com/v1/forecast?latitude={latitude}&longitude={longitude}&current=temperature_2m,relative_humidity_2m,weather_code,wind_speed_10m&temperature_unit={unitParam}";
            }

            var json = await _http.GetStringAsync(url);

            using var doc = JsonDocument.Parse(json);

            if (forecastDays > 0)
            {
                var daily = doc.RootElement.GetProperty("daily");
                var times = daily.GetProperty("time").EnumerateArray().Select(x => x.GetString()).ToList();
                var tmax = daily.GetProperty("temperature_2m_max").EnumerateArray().Select(x => x.GetDouble()).ToList();
                var tmin = daily.GetProperty("temperature_2m_min").EnumerateArray().Select(x => x.GetDouble()).ToList();
                var codes = daily.GetProperty("weather_code").EnumerateArray().Select(x => x.GetInt32()).ToList();
                var prec = daily.GetProperty("precipitation_probability_max").EnumerateArray().Select(x => x.GetDouble()).ToList();

                var lines = new List<string>();
                for (int i = 0; i < times.Count; i++)
                {
                    string cond = codes[i] switch
                    {
                        0 => "Clear",
                        1 => "Mainly clear",
                        2 => "Partly cloudy",
                        3 => "Overcast",
                        45 or 48 => "Fog",
                        51 or 53 or 55 => "Drizzle",
                        61 or 63 or 65 => "Rain",
                        71 or 73 or 75 => "Snow",
                        80 or 81 or 82 => "Showers",
                        _ => "Unknown"
                    };
                    lines.Add($"{times[i]}: {tmin[i]:0.0}–{tmax[i]:0.0}°{ (unitParam=="fahrenheit"?"F":"C") }, {cond}, precip chance {prec[i]:0}%");
                }

                return $"Weather forecast for lat {latitude:0.00}, lon {longitude:0.00} ({forecastDays} days):\n" + string.Join("\n", lines);
            }
            else
            {
                var current = doc.RootElement.GetProperty("current");
                double temp = current.GetProperty("temperature_2m").GetDouble();
                double humidity = current.GetProperty("relative_humidity_2m").GetDouble();
                int code = current.GetProperty("weather_code").GetInt32();
                double wind = current.GetProperty("wind_speed_10m").GetDouble();

                string condition = code switch
                {
                    0 => "Clear sky",
                    1 => "Mainly clear",
                    2 => "Partly cloudy",
                    3 => "Overcast",
                    45 or 48 => "Fog",
                    51 or 53 or 55 => "Drizzle",
                    61 or 63 or 65 => "Rain",
                    71 or 73 or 75 => "Snow",
                    80 or 81 or 82 => "Rain showers",
                    _ => "Unknown conditions"
                };

                return $"Current weather at lat {latitude:0.00}, lon {longitude:0.00}: {temp}°{(unitParam == "fahrenheit" ? "F" : "C")}, {condition}, humidity {humidity}%, wind {wind} km/h.";
            }
        }
        catch (Exception ex)
        {
            return $"Failed to retrieve weather for {latitude},{longitude}: {ex.Message}.";
        }
    }

    private sealed record SearchRun(
        WebSearchProviderKind Requested,
        WebSearchProviderKind? Actual,
        bool Ok,
        string Text,
        string Error);

    private static async Task<SearchRun> RunSearchAsync(
        string query,
        int maxResults,
        WebSearchProviderKind provider,
        string? customSearchUrl,
        string? customSearchApiKey,
        CancellationToken ct)
    {
        if (provider == WebSearchProviderKind.Custom)
        {
            var custom = await TryCustomSearchAsync(
                query, maxResults, customSearchUrl, customSearchApiKey, ct);

            return custom.Ok
                ? new SearchRun(provider, WebSearchProviderKind.Custom, true, custom.Text, "")
                : new SearchRun(provider, null, false, "", custom.Error);
        }

        if (provider == WebSearchProviderKind.WizionicSearch)
        {
            var wizionic = await TryWizionicSearchAsync(query, maxResults, ct);
            return wizionic.Ok
                ? new SearchRun(provider, WebSearchProviderKind.WizionicSearch, true, wizionic.Text, "")
                : new SearchRun(provider, null, false, "", wizionic.Error);
        }

        if (provider == WebSearchProviderKind.DuckDuckGo)
        {
            var duck = await SearchDuckDuckGoAsync(query, maxResults, ct);
            return duck.Ok
                ? new SearchRun(provider, WebSearchProviderKind.DuckDuckGo, true, duck.Text, "")
                : new SearchRun(provider, null, false, "", duck.Error);
        }

        // Automatic: Custom when configured, then Wizionic Search, then DuckDuckGo.
        var notes = new List<string>();

        if (!string.IsNullOrWhiteSpace(customSearchUrl))
        {
            var custom = await TryCustomSearchAsync(
                query, maxResults, customSearchUrl, customSearchApiKey, ct);
            if (custom.Ok)
                return new SearchRun(
                    provider, WebSearchProviderKind.Custom, true, WithNotes(custom.Text, notes), "");

            notes.Add($"Custom search was unavailable — {custom.Error}");
        }

        if (!string.IsNullOrWhiteSpace(SearXngBaseUrl()))
        {
            var wizionic = await TryWizionicSearchAsync(query, maxResults, ct);
            if (wizionic.Ok)
                return new SearchRun(
                    provider, WebSearchProviderKind.WizionicSearch, true, WithNotes(wizionic.Text, notes), "");

            notes.Add($"Wizionic Search was unavailable — {wizionic.Error}");
        }

        var fallback = await SearchDuckDuckGoAsync(query, maxResults, ct);
        if (fallback.Ok)
            return new SearchRun(
                provider, WebSearchProviderKind.DuckDuckGo, true, WithNotes(fallback.Text, notes), "");

        notes.Add($"DuckDuckGo failed — {fallback.Error}");
        return new SearchRun(
            provider, null, false, "", "No web search provider succeeded. " + string.Join(" ", notes));
    }

    private static string WithNotes(string text, IReadOnlyList<string> notes)
        => notes.Count == 0 ? text : text + "\n\n(Note: " + string.Join(" ", notes) + ")";

    private static string DisplayName(WebSearchProviderKind provider) => provider switch
    {
        WebSearchProviderKind.WizionicSearch => "Wizionic Search",
        WebSearchProviderKind.DuckDuckGo => "DuckDuckGo",
        WebSearchProviderKind.Custom => "Custom",
        _ => "Automatic"
    };

    private static string? SearXngBaseUrl()
    {
        var configured = _searXngBaseUrl;
        if (!string.IsNullOrWhiteSpace(configured))
            return configured;

        return NormalizeBaseUrl(Environment.GetEnvironmentVariable(WebSearchDefaults.SearXngBaseUrlEnvVar));
    }

    private static string? NormalizeBaseUrl(string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
            return null;

        var value = baseUrl.Trim().TrimEnd('/');
        if (!value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            value = "http://" + value;
        }

        return value;
    }

    private static async Task<(bool Ok, string Text, string Error)> TryCustomSearchAsync(
        string query,
        int maxResults,
        string? customSearchUrl,
        string? customSearchApiKey,
        CancellationToken ct)
    {
        if (!TryBuildCustomUrl(customSearchUrl, query, out var url, out var urlError))
            return (false, "", urlError);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            request.Headers.TryAddWithoutValidation("User-Agent", "Wizionic/1.0");

            var key = CleanSecret(customSearchApiKey);
            if (!string.IsNullOrEmpty(key))
                request.Headers.TryAddWithoutValidation(WebSearchDefaults.CustomApiKeyHeader, key);

            using var response = await _http.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
                return (false, "", DescribeCustomError(response.StatusCode, body));

            using var doc = JsonDocument.Parse(body);
            var array = FindResultsArray(doc.RootElement);
            if (array is null)
                return (false, "", "Custom search returned JSON without a results array.");

            var lines = new List<string>();
            foreach (var item in array.Value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;

                var title = ReadString(item, "title", "name")?.Trim();
                var link = ReadString(item, "url", "link")?.Trim();
                if (string.IsNullOrWhiteSpace(link))
                    continue;

                var snippet = ReadString(item, "content", "snippet", "description", "text")?.Trim();
                var extras = new List<string>();

                var engine = ReadString(item, "engine", "source", "publisher")?.Trim();
                if (!string.IsNullOrWhiteSpace(engine))
                    extras.Add(engine);

                var date = ReadString(item, "publishedDate", "pubdate", "date")?.Trim();
                if (!string.IsNullOrWhiteSpace(date))
                    extras.Add(date);

                var extra = extras.Count > 0 ? "\n   " + string.Join(" · ", extras) : "";
                var displayTitle = string.IsNullOrWhiteSpace(title) ? "(no title)" : title;

                lines.Add($"{lines.Count + 1}. {displayTitle}\n   URL: {link}\n   {snippet}{extra}");
                if (lines.Count >= maxResults)
                    break;
            }

            if (lines.Count == 0)
                return (false, "", "Custom search returned no usable results.");

            return (true,
                "Web search results (via Custom search; the model should call summarize_url on the 1-2 most promising official-looking links for full details):\n\n"
                + string.Join("\n\n", lines),
                "");
        }
        catch (Exception ex)
        {
            return (false, "", ex.Message);
        }
    }

    private static bool TryBuildCustomUrl(
        string? customSearchUrl,
        string query,
        out string url,
        out string error)
    {
        url = "";
        error = "";

        if (string.IsNullOrWhiteSpace(customSearchUrl))
        {
            error = "Custom search is not configured. Add an https URL in Settings → Web search.";
            return false;
        }

        var value = customSearchUrl.Trim().Trim('"', '\'');
        if (value.Contains(WebSearchDefaults.CustomQueryPlaceholder, StringComparison.OrdinalIgnoreCase))
        {
            value = value.Replace(
                WebSearchDefaults.CustomQueryPlaceholder,
                Uri.EscapeDataString(query),
                StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            var separator = value.Contains('?') ? "&" : "?";
            value += $"{separator}q={Uri.EscapeDataString(query)}";
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            error = "Custom search URL is not a valid absolute URL.";
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            error = "Custom search URL must use https://.";
            return false;
        }

        if (uri.IsLoopback
            || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("metadata.google.internal", StringComparison.OrdinalIgnoreCase))
        {
            error = "Custom search URL must be a public host, not localhost or a private name.";
            return false;
        }

        var host = uri.Host.Trim('[', ']');
        if (IPAddress.TryParse(host, out var ip) && IsPrivateOrLinkLocal(ip))
        {
            error = "Custom search URL must be a public host, not a private or link-local address.";
            return false;
        }

        url = value;
        return true;
    }

    private static bool IsPrivateOrLinkLocal(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip))
            return true;

        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            var bytes = ip.GetAddressBytes();
            return bytes[0] == 0
                || bytes[0] == 10
                || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
                || (bytes[0] == 192 && bytes[1] == 168)
                || (bytes[0] == 169 && bytes[1] == 254);
        }

        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal)
                return true;

            var bytes = ip.GetAddressBytes();
            return (bytes[0] & 0xFE) == 0xFC; // fc00::/7
        }

        return false;
    }

    private static JsonElement? FindResultsArray(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array)
            return root;

        if (root.ValueKind != JsonValueKind.Object)
            return null;

        if (root.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
            return results;

        if (root.TryGetProperty("web", out var web)
            && web.ValueKind == JsonValueKind.Object
            && web.TryGetProperty("results", out var webResults)
            && webResults.ValueKind == JsonValueKind.Array)
        {
            return webResults;
        }

        if (root.TryGetProperty("organic_results", out var organic) && organic.ValueKind == JsonValueKind.Array)
            return organic;

        if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            return data;

        return null;
    }

    private static string? ReadString(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (!element.TryGetProperty(name, out var value))
                continue;

            if (value.ValueKind == JsonValueKind.String)
                return value.GetString();

            if (value.ValueKind == JsonValueKind.Number)
                return value.ToString();
        }

        return null;
    }

    private static async Task<(bool Ok, string Text, string Error)> TryWizionicSearchAsync(
        string query,
        int maxResults,
        CancellationToken ct)
    {
        var baseUrl = SearXngBaseUrl();
        if (string.IsNullOrWhiteSpace(baseUrl))
            return (false, "", "Wizionic Search is not configured on this server.");

        try
        {
            var url = $"{baseUrl}/search?q={Uri.EscapeDataString(query)}&format=json&pageno=1&language=en&safesearch=0";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            request.Headers.TryAddWithoutValidation("User-Agent", "Wizionic/1.0");

            var apiKey = Environment.GetEnvironmentVariable(WebSearchDefaults.SearXngApiKeyEnvVar);
            if (!string.IsNullOrWhiteSpace(apiKey))
                request.Headers.TryAddWithoutValidation("X-API-Key", apiKey.Trim());

            using var response = await _http.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
                return (false, "", DescribeWizionicError(response.StatusCode, body));

            var parsed = JsonSerializer.Deserialize<WizionicSearchResponse>(body, JsonOpts);
            var results = parsed?.Results;
            if (results == null || results.Count == 0)
                return (false, "", "Wizionic Search returned no results.");

            var lines = results
                .Where(r => !string.IsNullOrWhiteSpace(r.Url))
                .Take(maxResults)
                .Select((r, i) =>
                {
                    var title = string.IsNullOrWhiteSpace(r.Title) ? "(no title)" : r.Title.Trim();
                    var snippet = string.IsNullOrWhiteSpace(r.Content) ? "" : r.Content.Trim();

                    var extras = new List<string>();
                    if (!string.IsNullOrWhiteSpace(r.Engine)) extras.Add(r.Engine.Trim());
                    var date = !string.IsNullOrWhiteSpace(r.PublishedDate) ? r.PublishedDate : r.PubDate;
                    if (!string.IsNullOrWhiteSpace(date)) extras.Add(date.Trim());
                    var extra = extras.Count > 0 ? "\n   " + string.Join(" · ", extras) : "";

                    return $"{i + 1}. {title}\n   URL: {r.Url}\n   {snippet}{extra}";
                })
                .ToList();

            if (lines.Count == 0)
                return (false, "", "Wizionic Search returned no usable results.");

            return (true,
                "Web search results (via Wizionic Search; the model should call summarize_url on the 1-2 most promising official-looking links for full details):\n\n"
                + string.Join("\n\n", lines),
                "");
        }
        catch (Exception ex)
        {
            return (false, "", ex.Message);
        }
    }

    private static async Task<(bool Ok, string Text, string Error)> SearchDuckDuckGoAsync(
        string query,
        int maxResults,
        CancellationToken ct)
    {
        var results = new List<string>();

        // 1. DuckDuckGo instant answers (clean JSON, but not a full SERP).
        try
        {
            var jsonUrl = $"https://api.duckduckgo.com/?q={Uri.EscapeDataString(query)}&format=json&no_html=1&skip_disambig=1";
            using var request = new HttpRequestMessage(HttpMethod.Get, jsonUrl);
            request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");

            using var response = await _http.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync(ct);

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("AbstractText", out var absText) && !string.IsNullOrWhiteSpace(absText.GetString()))
            {
                var absUrl = root.TryGetProperty("AbstractURL", out var u) ? u.GetString() ?? "" : "";
                if (!string.IsNullOrWhiteSpace(absUrl))
                    results.Add($"1. {absText.GetString()}\n   URL: {absUrl}");
            }

            if (root.TryGetProperty("Results", out var directResults) && directResults.ValueKind == JsonValueKind.Array)
            {
                int i = results.Count + 1;
                foreach (var r in directResults.EnumerateArray().Take(maxResults))
                {
                    var text = r.TryGetProperty("Text", out var t) ? t.GetString() : "";
                    var url = r.TryGetProperty("FirstURL", out var fu) ? fu.GetString() : "";
                    if (!string.IsNullOrWhiteSpace(text) && !string.IsNullOrWhiteSpace(url))
                    {
                        results.Add($"{i}. {text}\n   URL: {url}");
                        i++;
                    }
                }
            }

            if (root.TryGetProperty("RelatedTopics", out var topics) && topics.ValueKind == JsonValueKind.Array)
            {
                int i = results.Count + 1;
                foreach (var t in topics.EnumerateArray().Take(Math.Max(0, maxResults - results.Count)))
                {
                    if (t.TryGetProperty("Text", out var txt) && !string.IsNullOrWhiteSpace(txt.GetString()))
                    {
                        var url = t.TryGetProperty("FirstURL", out var fu) ? fu.GetString() : "";
                        results.Add($"{i}. {txt.GetString()}\n   URL: {url}");
                        i++;
                    }
                    else if (t.TryGetProperty("Topics", out var sub) && sub.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var st in sub.EnumerateArray().Take(2))
                        {
                            if (st.TryGetProperty("Text", out var stxt) && !string.IsNullOrWhiteSpace(stxt.GetString()))
                            {
                                var url = st.TryGetProperty("FirstURL", out var fu) ? fu.GetString() : "";
                                results.Add($"{i}. {stxt.GetString()}\n   URL: {url}");
                                i++;
                            }
                        }
                    }
                }
            }
        }
        catch
        {
            // Fall back to the HTML results page.
        }

        // 2. Supplement with the classic HTML results page when the instant-answer
        // API did not fill the requested result count.
        if (results.Count < maxResults)
        {
            try
            {
                var htmlUrl = $"https://html.duckduckgo.com/html/?q={Uri.EscapeDataString(query)}";
                using var request = new HttpRequestMessage(HttpMethod.Get, htmlUrl);
                request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
                request.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");

                using var response = await _http.SendAsync(request, ct);
                response.EnsureSuccessStatusCode();
                var html = await response.Content.ReadAsStringAsync(ct);

                var doc = new HtmlDocument();
                doc.LoadHtml(html);

                var nodes = doc.DocumentNode.SelectNodes("//div[contains(@class, 'result')]") ?? new HtmlNodeCollection(null);
                int i = results.Count + 1;

                foreach (var node in nodes.Take(maxResults))
                {
                    var a = node.SelectSingleNode(".//a[contains(@class, 'result__a')]");
                    var snippetNode = node.SelectSingleNode(".//a[contains(@class, 'result__snippet')]")
                                   ?? node.SelectSingleNode(".//div[contains(@class, 'result__snippet')]");
                    var snippet = snippetNode?.InnerText?.Trim();

                    if (a != null)
                    {
                        var title = a.InnerText?.Trim() ?? "(no title)";
                        var href = NormalizeDuckDuckGoHref(a.GetAttributeValue("href", ""));
                        results.Add($"{i}. {title}\n   URL: {href}\n   {snippet}");
                        i++;
                    }
                }
            }
            catch (Exception ex)
            {
                if (results.Count == 0)
                    return (false, "", $"DuckDuckGo search failed: {ex.Message}");
            }
        }

        if (results.Count == 0)
            return (false, "", "DuckDuckGo returned no useful results.");

        return (true,
            "Web search results (the model should call summarize_url on the 1-2 most promising official-looking links for full details):\n\n"
            + string.Join("\n\n", results.Take(maxResults)),
            "");
    }

    private static async Task<string> SummarizeWithJinaAsync(string url, CancellationToken ct)
    {
        try
        {
            var jina = $"https://r.jina.ai/{Uri.EscapeDataString(url)}";
            var content = await _http.GetStringAsync(jina, ct);

            if (string.IsNullOrWhiteSpace(content))
                return "Jina Reader returned empty content for that URL.";

            if (content.Length > WebSearchDefaults.MaxSummaryChars)
                content = content[..WebSearchDefaults.MaxSummaryChars] + "\n\n… (truncated)";

            return $"Content from {url} (via Jina Reader):\n\n{content}";
        }
        catch (Exception ex)
        {
            return $"Failed to summarize {url}: {ex.Message}. (You can still reason without it or the user can provide the content.)";
        }
    }

    private static string NormalizeDuckDuckGoHref(string href)
    {
        if (string.IsNullOrWhiteSpace(href))
            return href;

        // HTML results often link through /l/?uddg=<encoded target>.
        var marker = href.IndexOf("uddg=", StringComparison.OrdinalIgnoreCase);
        if (marker >= 0)
        {
            var start = marker + "uddg=".Length;
            var end = href.IndexOf('&', start);
            var raw = end >= 0 ? href[start..end] : href[start..];
            try
            {
                var decoded = Uri.UnescapeDataString(raw);
                if (Uri.TryCreate(decoded, UriKind.Absolute, out _))
                    return decoded;
            }
            catch
            {
                // Keep the original link below.
            }
        }

        if (href.StartsWith("//", StringComparison.Ordinal))
            return "https:" + href;

        return href;
    }

    private static string DescribeCustomError(HttpStatusCode status, string body)
    {
        return status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                "Custom search rejected the request (401/403). Check the URL and API key.",
            HttpStatusCode.TooManyRequests =>
                "Custom search rate limit reached (429).",
            _ => $"Custom search returned {(int)status} {status}"
                 + (string.IsNullOrWhiteSpace(body) ? "" : $": {Truncate(body, 240)}")
        };
    }

    private static string DescribeWizionicError(HttpStatusCode status, string body)
    {
        return status switch
        {
            HttpStatusCode.Forbidden =>
                "Wizionic Search returned 403. Enable `json` under `search.formats` in SearXNG's settings.yml, and check the limiter/access policy.",
            HttpStatusCode.TooManyRequests =>
                "Wizionic Search rate limit or limiter reached (429).",
            _ => $"Wizionic Search returned {(int)status} {status}"
                 + (string.IsNullOrWhiteSpace(body) ? "" : $": {Truncate(body, 240)}")
        };
    }

    private static string CleanSecret(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "";

        // Password managers sometimes include surrounding quotes; keys never do.
        return value.Trim().Trim('"', '\'');
    }

    private static string Truncate(string text, int max)
        => text.Length <= max ? text : text[..max] + "…";

    private sealed class WizionicSearchResponse
    {
        [JsonPropertyName("results")]
        public List<WizionicSearchResult>? Results { get; set; }
    }

    private sealed class WizionicSearchResult
    {
        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("url")]
        public string? Url { get; set; }

        [JsonPropertyName("content")]
        public string? Content { get; set; }

        [JsonPropertyName("engine")]
        public string? Engine { get; set; }

        [JsonPropertyName("publishedDate")]
        public string? PublishedDate { get; set; }

        [JsonPropertyName("pubdate")]
        public string? PubDate { get; set; }
    }
}
