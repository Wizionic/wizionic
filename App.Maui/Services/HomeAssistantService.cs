using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using App.Core.SmartHome;
using App.Core.Storage;
using Microsoft.Extensions.Logging;

namespace App.Maui.Services;

/// <summary>
/// Direct LAN client for a local Home Assistant instance.
/// </summary>
public sealed class HomeAssistantService : ISmartHomeService, IDisposable
{
    /// <summary>
    /// Domains the assistant can control when GET /api/services is unavailable.
    /// The live set is derived from the household's own services, so new integrations
    /// (automation, counter, timer, select, todo, …) appear without a code change.
    /// </summary>
    private static readonly HashSet<string> FallbackControllableDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "light", "switch", "media_player", "climate", "cover", "fan", "lock",
        "scene", "script", "input_boolean", "input_button", "input_select", "input_number",
        "button", "remote", "vacuum", "humidifier", "water_heater",
        "alarm_control_panel", "siren", "valve", "lawn_mower", "number", "select", "todo",
        "automation", "counter", "timer", "input_datetime", "input_text", "schedule"
    };

    private static readonly TimeSpan ServiceDomainsTtl = TimeSpan.FromMinutes(10);
    private readonly object _serviceDomainsGate = new();
    private HashSet<string>? _serviceDomains;
    private DateTime _serviceDomainsAt;

    private const int MaxCatalogChars = 10_000;
    private const int MaxListLines = 200;
    private const int MaxEntitiesPerDomainInCatalog = 40;
    private const string NotConfigured =
        "Home Assistant is not configured. Add base URL and token on the Home Assistant page.";

    private static readonly HashSet<string> ToggleDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "light", "switch", "fan", "input_boolean", "cover", "lock", "remote", "siren", "humidifier"
    };

    private const string AreasTemplate =
        "{% for a in areas() %}{{ a }}|{{ area_name(a) }}|{% for e in area_entities(a) %}{{ e }},{% endfor %}\n{% endfor %}";

    private readonly IKeyStore _keyStore;
    private readonly ILogger<HomeAssistantService> _logger;
    private readonly HttpClient _http;

    private readonly object _wsGate = new();
    private HomeAssistantWebSocket? _ws;
    private string? _wsKey;

    public HomeAssistantService(IKeyStore keyStore, ILogger<HomeAssistantService> logger)
    {
        _keyStore = keyStore ?? throw new ArgumentNullException(nameof(keyStore));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _http = CreateHttpClient();
    }

    /// <summary>
    /// One socket per base URL + token, created lazily and recreated if the token changes.
    /// Returns null when not configured.
    /// </summary>
    private HomeAssistantWebSocket? GetSocket()
    {
        if (!HomeAssistantCredentials.TryNormalize(_keyStore.HomeAssistantBaseUrl, _keyStore.HomeAssistantToken, out var url, out var token))
            return null;

        var key = url + "|" + token;
        lock (_wsGate)
        {
            if (_ws is not null && _wsKey == key)
                return _ws;

            var stale = _ws;
            _ws = null;
            _wsKey = null;
            if (stale is not null)
                _ = stale.DisposeAsync();

            _ws = new HomeAssistantWebSocket(url, token, msg => Log("[ws] " + msg));
            _wsKey = key;
            return _ws;
        }
    }

    public bool IsConfigured =>
        HomeAssistantCredentials.TryNormalize(_keyStore.HomeAssistantBaseUrl, _keyStore.HomeAssistantToken, out _, out _);

    public async Task<string> TestConnectionAsync(string baseUrl, string token, CancellationToken ct = default)
    {
        if (!HomeAssistantCredentials.TryNormalize(baseUrl, token, out var url, out var normalizedToken))
            return "Enter both base URL and access token.";

        Log($"TestConnection starting → {DescribeEndpoint(url)}/api/ (token length {normalizedToken.Length})");

        var apiResult = await SendAsync(HttpMethod.Get, $"{url}/api/", normalizedToken, content: null, ct, "TestConnection/api");
        if (IsHaFailure(apiResult))
            return apiResult;

        Log("TestConnection /api/ OK — probing sun.sun entity state");
        var stateResult = await SendAsync(
            HttpMethod.Get,
            $"{url}/api/states/sun.sun",
            normalizedToken,
            content: null,
            ct,
            "TestConnection/sun.sun");

        if (IsHaFailure(stateResult))
            return stateResult;

        Log("TestConnection completed successfully");
        return stateResult;
    }

    public Task<string> CallServiceAsync(
        string domain,
        string service,
        object serviceData,
        CancellationToken ct = default) =>
        CallServiceAsync(domain, service, serviceData, returnResponse: false, ct);

    public async Task<string> CallServiceAsync(
        string domain,
        string service,
        object serviceData,
        bool returnResponse,
        CancellationToken ct = default)
    {
        if (!HomeAssistantCredentials.TryNormalize(_keyStore.HomeAssistantBaseUrl, _keyStore.HomeAssistantToken, out var url, out var token))
            return NotConfigured;

        if (string.IsNullOrWhiteSpace(domain) || string.IsNullOrWhiteSpace(service))
            return "Domain and service are required (e.g. media_player / media_play).";

        domain = domain.Trim();
        service = service.Trim();

        var endpoint = $"{url}/api/services/{Uri.EscapeDataString(domain)}/{Uri.EscapeDataString(service)}";
        if (returnResponse)
            endpoint += "?return_response";
        var raw = await SendAsync(HttpMethod.Post, endpoint, token, JsonContent.Create(serviceData), ct, $"CallService/{domain}.{service}");
        if (!string.IsNullOrWhiteSpace(raw) && IsHaFailure(raw))
            return raw;

        // The state changed, so the cached list is stale for the next read.
        GetSocket()?.Invalidate();

        var summary = FormatServiceSuccess(domain, service, raw);

        // Some HA versions return an empty body/array for a service call. Fetch the
        // affected entity's state once so the model gets a confirmed result instead
        // of having to remember a follow-up GetEntityState call.
        if (summary == $"Called {domain}.{service} successfully.")
        {
            var entityId = TryGetEntityId(serviceData);
            if (!string.IsNullOrWhiteSpace(entityId) && StateDomains.Contains(domain))
            {
                // Prefer the websocket's next state_changed for this entity; fall back to a GET.
                LastConfirmTransport = "rest";
                var changed = await WaitForStateAsync(entityId, TimeSpan.FromMilliseconds(800), ct);
                if (changed is not null)
                    LastConfirmTransport = "ws-event";
                var state = changed ?? await GetEntityStateAsync(entityId, ct);
                if (!IsHaFailure(state))
                {
                    summary += "\nConfirmed state:\n" + state;
                    if (state.Contains("is unavailable", StringComparison.OrdinalIgnoreCase))
                    {
                        summary += "\nNote: this entity is unavailable in Home Assistant, so the command may not " +
                                   "have reached the device. Call ListEntities with includeUnavailable to see " +
                                   "other candidates.";
                    }
                }
            }
        }

        return summary;
    }

    private static readonly HashSet<string> StateDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "light", "switch", "media_player", "climate", "cover", "fan", "vacuum", "input_boolean",
        "lock", "humidifier", "valve", "water_heater", "siren", "alarm_control_panel",
        "select", "input_select", "number", "input_number", "todo", "scene", "script", "automation"
    };

    private static string? TryGetEntityId(object? serviceData)
    {
        if (serviceData is null)
            return null;

        try
        {
            var el = JsonSerializer.SerializeToElement(serviceData);
            if (el.ValueKind != JsonValueKind.Object ||
                !el.TryGetProperty("entity_id", out var id))
                return null;

            if (id.ValueKind == JsonValueKind.String)
                return id.GetString();

            if (id.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in id.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                        return item.GetString();
            }
        }
        catch
        {
            // Best effort only.
        }

        return null;
    }

    public async Task<string> GetEntityStateAsync(string entityId, CancellationToken ct = default)
    {
        if (!HomeAssistantCredentials.TryNormalize(_keyStore.HomeAssistantBaseUrl, _keyStore.HomeAssistantToken, out var url, out var token))
            return NotConfigured;

        if (string.IsNullOrWhiteSpace(entityId))
            return "Entity ID is required.";

        var endpoint = $"{url}/api/states/{Uri.EscapeDataString(entityId.Trim())}";
        var raw = await SendAsync(HttpMethod.Get, endpoint, token, content: null, ct, $"GetEntityState/{entityId}");
        if (IsHaFailure(raw))
            return raw;
        return DescribeState(raw) ?? Truncate(raw, 400);
    }

    /// <summary>Temperature unit from the last successful /api/config read (e.g. "°F"), or null.</summary>
    public string? LastUnitSystem { get; private set; }

    /// <summary>
    /// Cached device_class for an entity (only "garage" is used, for the garage-door gate).
    /// Reads the pushed state from the socket; null when the socket is down or unknown.
    /// </summary>
    public string? GetCachedDeviceClass(string entityId)
    {
        var ws = GetSocket();
        if (ws is null || !ws.IsConnected)
            return null;
        if (!ws.TryGetCachedState(entityId.Trim(), out var raw))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("attributes", out var attrs) &&
                attrs.ValueKind == JsonValueKind.Object &&
                attrs.TryGetProperty("device_class", out var dc) &&
                dc.ValueKind == JsonValueKind.String)
                return dc.GetString();
        }
        catch
        {
            // treat as unknown
        }

        return null;
    }

    /// <summary>Latest pushed state for one entity from the socket cache, or null when unavailable.</summary>
    public string? GetCachedEntityState(string entityId)
    {
        var ws = GetSocket();
        if (ws is null)
            return null;
        if (!ws.IsConnected)
        {
            ws.ConnectInBackground();
            return null;
        }

        return ws.TryGetCachedState(entityId.Trim(), out var raw) ? DescribeState(raw) : null;
    }

    /// <summary>
    /// Waits for the next state change of an entity over the websocket. Used to confirm a
    /// light change without polling. Returns the state as a string, or null on timeout /
    /// when the socket is not connected (callers then poll as before).
    /// </summary>
    public async Task<string?> WaitForStateAsync(string entityId, TimeSpan timeout, CancellationToken ct = default)
    {
        var ws = GetSocket();
        if (ws is null)
            return null;
        if (!ws.IsConnected)
        {
            // First call in a new chat: start the socket so the next confirmation has the push path.
            ws.ConnectInBackground();
            return null;
        }

        var state = await ws.WaitForStateChangeAsync(entityId.Trim(), timeout, ct);
        return state is { } s ? DescribeState(s) : null;
    }

    public Task<string> ListLightEntitiesAsync(CancellationToken ct = default) =>
        ListEntitiesAsync(domain: "light", search: null, ct: ct);

    public Task<string> ListEntitiesAsync(
        string? domain = null,
        string? search = null,
        bool includeUnavailable = false,
        CancellationToken ct = default) =>
        ListEntitiesCoreAsync(domain, search, includeUnavailable, ct);

    public async Task<HaInstanceInfo> GetInstanceInfoAsync(CancellationToken ct = default)
    {
        if (!HomeAssistantCredentials.TryNormalize(_keyStore.HomeAssistantBaseUrl, _keyStore.HomeAssistantToken, out var url, out var token))
            return new HaInstanceInfo(false, null, null, null, NotConfigured);

        var raw = await SendAsync(HttpMethod.Get, $"{url}/api/config", token, content: null, ct, "GetConfig");
        if (IsHaFailure(raw))
            return new HaInstanceInfo(false, null, null, null, raw);

        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            var location = root.TryGetProperty("location_name", out var loc) ? loc.GetString() : null;
            var version = root.TryGetProperty("version", out var ver) ? ver.GetString() : null;
            var tz = root.TryGetProperty("time_zone", out var tzEl) ? tzEl.GetString() : null;

            var unit = "";
            if (root.TryGetProperty("unit_system", out var us))
            {
                if (us.ValueKind == JsonValueKind.Object &&
                    us.TryGetProperty("temperature", out var tempUnit) &&
                    tempUnit.ValueKind == JsonValueKind.String)
                {
                    unit = tempUnit.GetString() ?? "";
                }
                else if (us.ValueKind == JsonValueKind.String)
                {
                    unit = us.GetString() ?? "";
                }
            }

            var language = root.TryGetProperty("language", out var langEl) &&
                           langEl.ValueKind == JsonValueKind.String
                ? langEl.GetString()
                : null;

            LastUnitSystem = unit;
            return new HaInstanceInfo(true, location, version, tz, null, unit, language);
        }
        catch (Exception ex)
        {
            return new HaInstanceInfo(false, null, null, null, $"Could not parse Home Assistant config: {ex.Message}");
        }
    }

    /// <summary>
    /// Controllable domains for this household: domains that expose at least one service,
    /// unioned with the known fallback set. Cached for ten minutes.
    /// </summary>
    private async Task<HashSet<string>> GetControllableDomainsAsync(
        string url, string token, CancellationToken ct, bool refresh = false)
    {
        lock (_serviceDomainsGate)
        {
            if (!refresh && _serviceDomains is not null
                && DateTime.UtcNow - _serviceDomainsAt <= ServiceDomainsTtl)
                return _serviceDomains;
        }

        var domains = new HashSet<string>(FallbackControllableDomains, StringComparer.OrdinalIgnoreCase);
        try
        {
            var json = await SendAsync(
                HttpMethod.Get, $"{url}/api/services", token, content: null, ct, "ControllableDomains");
            if (!IsHaFailure(json) && !string.IsNullOrWhiteSpace(json))
            {
                using var doc = JsonDocument.Parse(json);
                foreach (var entry in doc.RootElement.EnumerateArray())
                {
                    if (!entry.TryGetProperty("domain", out var domainEl) ||
                        domainEl.ValueKind != JsonValueKind.String)
                        continue;

                    var domain = domainEl.GetString();
                    if (string.IsNullOrWhiteSpace(domain))
                        continue;

                    // A domain with no services cannot be controlled.
                    if (!entry.TryGetProperty("services", out var servicesEl) ||
                        servicesEl.ValueKind != JsonValueKind.Object ||
                        !servicesEl.EnumerateObject().Any())
                        continue;

                    domains.Add(domain);
                }
            }
        }
        catch
        {
            // Keep the fallback set.
        }

        lock (_serviceDomainsGate)
        {
            _serviceDomains = domains;
            _serviceDomainsAt = DateTime.UtcNow;
        }

        return domains;
    }

    public async Task<IReadOnlyList<HaDeviceRow>> GetDeviceRowsAsync(CancellationToken ct = default)
    {
        if (!HomeAssistantCredentials.TryNormalize(_keyStore.HomeAssistantBaseUrl, _keyStore.HomeAssistantToken, out var url, out var token))
            return [];

        var (ok, _, entities) = await LoadEntitiesAsync(url, token, ct, "GetDeviceRows");
        if (!ok)
            return [];

        var areas = await LoadAreasAsync(url, token, ct);
        ApplyAreas(entities, areas);
        ApplyRegistryInfo(entities);
        var domains = await GetControllableDomainsAsync(url, token, ct);

        return entities
            .Where(e => domains.Contains(DomainOf(e.EntityId)))
            .OrderBy(e => IsUnavailableState(e.State) ? 1 : 0)
            .ThenBy(e => e.AreaName ?? "zzz", StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => DomainOf(e.EntityId), StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.FriendlyName, StringComparer.OrdinalIgnoreCase)
            .Select(e => new HaDeviceRow(
                e.EntityId,
                e.FriendlyName,
                DomainOf(e.EntityId),
                e.State,
                e.AreaName,
                ToggleDomains.Contains(DomainOf(e.EntityId))))
            .ToList();
    }

    public async Task<string> BuildDeviceCatalogAsync(CancellationToken ct = default)
    {
        if (!HomeAssistantCredentials.TryNormalize(_keyStore.HomeAssistantBaseUrl, _keyStore.HomeAssistantToken, out var url, out var token))
            return NotConfigured;

        var (ok, error, entities) = await LoadEntitiesAsync(url, token, ct, "BuildDeviceCatalog");
        if (!ok)
            return error ?? "Could not load Home Assistant entities.";

        var areas = await LoadAreasAsync(url, token, ct);
        ApplyAreas(entities, areas);
        ApplyRegistryInfo(entities);

        var domains = await GetControllableDomainsAsync(url, token, ct);
        var controllable = entities
            .Where(e => domains.Contains(DomainOf(e.EntityId)))
            .Where(e => !IsUnavailableState(e.State))
            .ToList();
        if (controllable.Count == 0)
            return "No controllable entities found in Home Assistant.";

        var byDomain = controllable
            .GroupBy(e => DomainOf(e.EntityId), StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var reg = GetSocket()?.Registry;

        // Devices with more than one controllable entity: show device_id so the model can
        // target the whole device (e.g. a receiver and its zone 2) in one service call.
        var deviceEntityCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var entityDeviceId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (reg is not null)
        {
            foreach (var e in controllable)
            {
                if (!reg.Entities.TryGetValue(e.EntityId, out var ent) || string.IsNullOrWhiteSpace(ent.DeviceId))
                    continue;
                entityDeviceId[e.EntityId] = ent.DeviceId;
                deviceEntityCounts[ent.DeviceId] = deviceEntityCounts.GetValueOrDefault(ent.DeviceId) + 1;
            }
        }

        string DeviceBit(string entityId)
        {
            if (entityDeviceId.TryGetValue(entityId, out var deviceId) &&
                deviceEntityCounts.TryGetValue(deviceId, out var count) && count > 1)
                return $" · device_id={deviceId}";
            return "";
        }

        var sb = new StringBuilder();
        var info = await GetInstanceInfoAsync(ct);
        var location = string.IsNullOrWhiteSpace(info.LocationName) ? "" : $" · {info.LocationName}";
        var units = string.IsNullOrWhiteSpace(info.UnitSystem) ? "" : $" · temperatures in {info.UnitSystem}";
        var language = string.IsNullOrWhiteSpace(info.Language) ? "" : $" · language {info.Language}";
        sb.AppendLine($"Home Assistant{location}{units}{language}");
        sb.AppendLine($"Controllable devices ({controllable.Count} entities, {byDomain.Count} domains). Use ListEntities(domain, search) for full/filtered lists; search matches friendly name, entity_id, device name, alias, and area.");
        sb.AppendLine("To act on several entities at once, pass \"area_id\" or \"floor_id\" instead of \"entity_id\" in a CallService payload; an entity marked device_id belongs to a multi-entity device you can target with \"device_id\".");

        if (areas.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"Areas ({areas.Count}):");
            foreach (var area in areas.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Take(40))
            {
                var names = area.EntityIds
                    .Select(id => controllable.FirstOrDefault(e => e.EntityId.Equals(id, StringComparison.OrdinalIgnoreCase)))
                    .Where(e => e is not null)
                    .Take(8)
                    .Select(e => e!.FriendlyName);
                var listed = string.Join(", ", names);
                var areaId = string.IsNullOrWhiteSpace(area.Id) ? "" : $" (area_id={area.Id})";
                sb.AppendLine(string.IsNullOrWhiteSpace(listed)
                    ? $"  • {area.Name}{areaId}"
                    : $"  • {area.Name}{areaId} → {listed}");
            }
        }

        if (reg is not null && reg.FloorNames.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Floors: " + string.Join(", ",
                reg.FloorNames
                    .OrderBy(kv => kv.Value, StringComparer.OrdinalIgnoreCase)
                    .Select(kv => $"{kv.Value} (floor_id={kv.Key})")));
        }

        foreach (var group in byDomain)
        {
            var list = group.OrderBy(e => e.FriendlyName, StringComparer.OrdinalIgnoreCase).ToList();
            sb.AppendLine();
            sb.AppendLine($"{group.Key} ({list.Count}):");
            var take = Math.Min(list.Count, MaxEntitiesPerDomainInCatalog);
            for (var i = 0; i < take; i++)
            {
                var e = list[i];
                var areaBit = string.IsNullOrWhiteSpace(e.AreaName) ? "" : $" [{e.AreaName}]";
                sb.AppendLine($"  • {e.FriendlyName}{areaBit} → {e.EntityId} ({e.State}){DeviceBit(e.EntityId)}");
            }

            if (list.Count > take)
                sb.AppendLine($"  … and {list.Count - take} more (call ListEntities domain=\"{group.Key}\")");
        }

        var catalog = sb.ToString().TrimEnd();
        if (catalog.Length <= MaxCatalogChars)
            return catalog;

        var compact = new StringBuilder();
        compact.AppendLine($"Home Assistant{location}{units}{language}");
        compact.AppendLine($"Controllable devices ({controllable.Count} entities, {byDomain.Count} domains) — catalog truncated for size.");
        compact.AppendLine("Call ListEntities with domain and/or search (including area names) to resolve devices.");
        if (areas.Count > 0)
        {
            compact.AppendLine("Areas (use area_id in a CallService payload): " + string.Join(", ",
                areas.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Take(24)
                    .Select(a => $"{a.Name} ({a.Id})")));
        }
        if (reg is not null && reg.FloorNames.Count > 0)
        {
            compact.AppendLine("Floors (use floor_id): " + string.Join(", ",
                reg.FloorNames.OrderBy(kv => kv.Value, StringComparer.OrdinalIgnoreCase).Take(12)
                    .Select(kv => $"{kv.Value} ({kv.Key})")));
        }
        foreach (var group in byDomain)
            compact.AppendLine($"  • {group.Key}: {group.Count()} entity(ies)");
        return compact.ToString().TrimEnd();
    }

    public async Task<string> ListServicesAsync(string? domain = null, CancellationToken ct = default)
    {
        if (!HomeAssistantCredentials.TryNormalize(_keyStore.HomeAssistantBaseUrl, _keyStore.HomeAssistantToken, out var url, out var token))
            return NotConfigured;

        var json = await SendAsync(HttpMethod.Get, $"{url}/api/services", token, content: null, ct, "ListServices");
        if (IsHaFailure(json))
            return json;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var sb = new StringBuilder();
            var domainFilter = domain?.Trim();
            var matchCount = 0;

            foreach (var domainObj in doc.RootElement.EnumerateArray())
            {
                if (!domainObj.TryGetProperty("domain", out var domainEl))
                    continue;

                var domainName = domainEl.GetString() ?? "";
                if (!string.IsNullOrWhiteSpace(domainFilter) &&
                    !domainName.Equals(domainFilter, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!domainObj.TryGetProperty("services", out var servicesEl))
                    continue;

                var serviceNames = new List<string>();
                var serviceFields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (servicesEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in servicesEl.EnumerateObject())
                    {
                        serviceNames.Add(prop.Name);
                        if (!string.IsNullOrWhiteSpace(domainFilter))
                        {
                            var fields = ReadFieldNames(prop.Value);
                            if (fields.Count > 0)
                                serviceFields[prop.Name] = string.Join(", ", fields);
                        }
                    }
                }
                else if (servicesEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var s in servicesEl.EnumerateArray())
                    {
                        if (s.ValueKind == JsonValueKind.String)
                            serviceNames.Add(s.GetString() ?? "");
                    }
                }

                serviceNames.Sort(StringComparer.OrdinalIgnoreCase);
                if (serviceNames.Count == 0)
                    continue;

                if (string.IsNullOrWhiteSpace(domainFilter) && matchCount >= 40)
                {
                    sb.AppendLine($"{domainName}: … omitted; call ListServices with a domain to see it.");
                    continue;
                }

                matchCount++;
                if (!string.IsNullOrWhiteSpace(domainFilter))
                {
                    // A single domain can afford field names: this is how the model learns
                    // "percentage" vs "brightness_pct", "option", or "item".
                    var entries = serviceNames.Select(n =>
                        serviceFields.TryGetValue(n, out var f) ? $"{n}({f})" : n);
                    sb.AppendLine($"{domainName}: {string.Join(", ", entries)}");
                }
                else if (serviceNames.Count > 8)
                {
                    sb.AppendLine($"{domainName}: {string.Join(", ", serviceNames.Take(8))}, … ({serviceNames.Count} total)");
                }
                else
                {
                    sb.AppendLine($"{domainName}: {string.Join(", ", serviceNames)}");
                }
            }

            if (matchCount == 0)
            {
                return string.IsNullOrWhiteSpace(domainFilter)
                    ? "No services returned by Home Assistant."
                    : $"No services found for domain '{domainFilter}'.";
            }

            var header = string.IsNullOrWhiteSpace(domainFilter)
                ? $"Available services ({matchCount} domains):"
                : $"Services for domain '{domainFilter}':";

            return $"{header}\n{sb.ToString().TrimEnd()}";
        }
        catch (Exception ex)
        {
            return $"Could not parse Home Assistant services: {ex.Message}";
        }
    }

    public async Task<string> ProcessConversationAsync(string text, string? conversationId = null, CancellationToken ct = default)
    {
        if (!HomeAssistantCredentials.TryNormalize(_keyStore.HomeAssistantBaseUrl, _keyStore.HomeAssistantToken, out var url, out var token))
            return NotConfigured;

        if (string.IsNullOrWhiteSpace(text))
            return "Conversation text is required.";

        var payload = new Dictionary<string, object?>
        {
            ["text"] = text.Trim(),
            ["language"] = await ResolveAssistLanguageAsync(ct)
        };
        if (!string.IsNullOrWhiteSpace(conversationId))
            payload["conversation_id"] = conversationId.Trim();

        var raw = await SendAsync(
            HttpMethod.Post,
            $"{url}/api/conversation/process",
            token,
            JsonContent.Create(payload),
            ct,
            "ProcessConversation");

        if (IsHaFailure(raw))
            return raw;

        return FormatConversationResponse(raw);
    }

    private string? _assistLanguage;
    private DateTime _assistLanguageAt;
    private static readonly TimeSpan AssistLanguageTtl = TimeSpan.FromHours(1);

    /// <summary>
    /// Assist should be asked in the instance's language, not a hardcoded "en".
    /// Cached for an hour; falls back to English if /api/config is unreachable.
    /// </summary>
    private async Task<string> ResolveAssistLanguageAsync(CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(_assistLanguage) &&
            DateTime.UtcNow - _assistLanguageAt <= AssistLanguageTtl)
            return _assistLanguage;

        try
        {
            var info = await GetInstanceInfoAsync(ct);
            _assistLanguage = string.IsNullOrWhiteSpace(info.Language) ? "en" : info.Language.Trim();
        }
        catch
        {
            _assistLanguage = "en";
        }

        _assistLanguageAt = DateTime.UtcNow;
        return _assistLanguage;
    }

    // ── Entity fetch / format helpers ──────────────────────────────────────

    private async Task<string> FetchStatesJsonAsync(string url, string token, CancellationToken ct, string operation)
    {
        // Prefer the websocket cache: the socket stays subscribed to state_changed and
        // refreshes via get_states, so ListEntities / catalog builds stop downloading
        // every entity on every call. Falls back to REST when the socket is not up yet.
        var ws = GetSocket();
        if (ws is not null)
        {
            try
            {
                var cached = await ws.GetStatesJsonAsync(ct);
                // Empty means not connected yet and the REST fallback also failed.
                if (!string.IsNullOrWhiteSpace(cached) && cached.Length > 2)
                {
                    Log("[ws] states served from socket cache");
                    LastTransport = "ws-cache";
                    return cached;
                }
            }
            catch (Exception ex)
            {
                Log("[ws] state cache failed, falling back to REST: " + ex.Message);
            }
        }

        var rest = await SendAsync(HttpMethod.Get, $"{url}/api/states", token, content: null, ct, operation);
        if (ws is not null && !IsHaFailure(rest) && !string.IsNullOrWhiteSpace(rest) && rest.Length > 2)
        {
            try
            {
                ws.LoadStatesFromJson(rest);
            }
            catch
            {
                // cache seeding is best effort
            }
        }

        Log(ws is { IsConnected: false }
            ? "[ws] state cache seeded from REST (socket not connected yet)"
            : "[ws] states fetched from REST");
        LastTransport = ws is { IsConnected: false } ? "rest-seed" : "rest";
        return rest;
    }

    /// <summary>
    /// What the last state read used: <c>ws-cache</c>, <c>rest-seed</c> (first call while the
    /// socket connects), or <c>rest</c>. The Home Assistant tool trace shows this so a
    /// screenshot tells whether the WebSocket is doing the work.
    /// </summary>
    public string LastTransport { get; private set; } = "rest";

    /// <summary>
    /// How the last service-call confirmation was served: <c>ws-event</c> (the entity's next
    /// state_changed arrived) or <c>rest</c> (a GET after the call).
    /// </summary>
    public string LastConfirmTransport { get; private set; } = "rest";

    private async Task<List<HaAreaInfo>> LoadAreasAsync(string url, string token, CancellationToken ct)
    {
        try
        {
            var raw = await SendAsync(
                HttpMethod.Post,
                $"{url}/api/template",
                token,
                JsonContent.Create(new { template = AreasTemplate }),
                ct,
                "ListAreas");
            if (IsHaFailure(raw) || string.IsNullOrWhiteSpace(raw))
                return [];

            var areas = new List<HaAreaInfo>();
            foreach (var line in raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = line.Split('|', 3);
                if (parts.Length < 2)
                    continue;
                var id = parts[0].Trim();
                var name = parts[1].Trim();
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
                    continue;
                var entityIds = parts.Length < 3
                    ? Array.Empty<string>()
                    : parts[2].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                areas.Add(new HaAreaInfo(id, name, entityIds));
            }

            return areas;
        }
        catch
        {
            return [];
        }
    }

    /// <summary>
    /// Overlays authoritative registry data on the REST entity list: area from the entity or
    /// its device, and device name / registry display name / aliases / floor name folded into
    /// search text. No-op until the WebSocket has fetched the registries.
    /// </summary>
    private void ApplyRegistryInfo(List<EntitySnapshot> entities)
    {
        var reg = GetSocket()?.Registry;
        if (reg is null)
            return;

        for (var i = 0; i < entities.Count; i++)
        {
            var e = entities[i];
            if (!reg.Entities.TryGetValue(e.EntityId, out var ent))
                continue;

            string? areaName = null;
            if (!string.IsNullOrWhiteSpace(ent.AreaId))
                reg.AreaNames.TryGetValue(ent.AreaId, out areaName);

            HaRegistryDevice? device = null;
            if (!string.IsNullOrWhiteSpace(ent.DeviceId))
                reg.Devices.TryGetValue(ent.DeviceId, out device);

            if (areaName is null && device is not null && !string.IsNullOrWhiteSpace(device.AreaId))
                reg.AreaNames.TryGetValue(device.AreaId, out areaName);

            var extras = new List<string>();
            if (!string.IsNullOrWhiteSpace(e.ExtraSearchText))
                extras.Add(e.ExtraSearchText);
            if (!string.IsNullOrWhiteSpace(ent.Name))
                extras.Add(ent.Name);
            foreach (var alias in ent.Aliases)
                if (!string.IsNullOrWhiteSpace(alias))
                    extras.Add(alias);
            if (!string.IsNullOrWhiteSpace(device?.Name))
                extras.Add(device.Name);

            // Floor name so "upstairs" can find devices, e.g. "turn off everything upstairs".
            var areaId = !string.IsNullOrWhiteSpace(ent.AreaId) ? ent.AreaId : device?.AreaId;
            if (!string.IsNullOrWhiteSpace(areaId) &&
                reg.AreaFloors.TryGetValue(areaId, out var floorId) &&
                reg.FloorNames.TryGetValue(floorId, out var floorName))
            {
                extras.Add(floorName);
            }

            entities[i] = e with
            {
                AreaName = areaName ?? e.AreaName,
                ExtraSearchText = extras.Count == 0 ? e.ExtraSearchText : string.Join(" ", extras)
            };
        }
    }

    private static void ApplyAreas(List<EntitySnapshot> entities, List<HaAreaInfo> areas)
    {
        if (areas.Count == 0)
            return;

        var byEntity = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var area in areas)
        {
            foreach (var id in area.EntityIds)
                byEntity[id] = area.Name;
        }

        for (var i = 0; i < entities.Count; i++)
        {
            var e = entities[i];
            if (!byEntity.TryGetValue(e.EntityId, out var areaName))
                continue;
            var extra = string.IsNullOrWhiteSpace(e.ExtraSearchText)
                ? areaName
                : $"{e.ExtraSearchText} {areaName}";
            entities[i] = e with { ExtraSearchText = extra, AreaName = areaName };
        }
    }

    private async Task<(bool Ok, string? Error, List<EntitySnapshot> Entities)> LoadEntitiesAsync(
        string url, string token, CancellationToken ct, string operation)
    {
        var json = await FetchStatesJsonAsync(url, token, ct, operation);
        if (IsHaFailure(json))
            return (false, json, []);

        try
        {
            using var doc = JsonDocument.Parse(json);
            var list = new List<EntitySnapshot>();
            foreach (var entity in doc.RootElement.EnumerateArray())
            {
                if (TryParseEntity(entity, out var snap))
                    list.Add(snap);
            }

            return (true, null, list);
        }
        catch (Exception ex)
        {
            return (false, $"Could not parse Home Assistant states: {ex.Message}", []);
        }
    }

    private async Task<string> ListEntitiesCoreAsync(
        string? domain, string? search, bool includeUnavailable, CancellationToken ct)
    {
        if (!HomeAssistantCredentials.TryNormalize(_keyStore.HomeAssistantBaseUrl, _keyStore.HomeAssistantToken, out var url, out var token))
            return NotConfigured;

        var (ok, error, entities) = await LoadEntitiesAsync(url, token, ct, "ListEntities");
        if (!ok)
            return error ?? "Could not load Home Assistant entities.";

        var areas = await LoadAreasAsync(url, token, ct);
        ApplyAreas(entities, areas);
        ApplyRegistryInfo(entities);

        var domains = await GetControllableDomainsAsync(url, token, ct);
        var filtered = FilterEntities(
            entities, domain, search,
            controllableOnly: string.IsNullOrWhiteSpace(domain),
            controllableDomains: domains,
            includeUnavailable: includeUnavailable);
        if (filtered.Count == 0)
        {
            var scope = string.IsNullOrWhiteSpace(domain) ? "controllable domains" : $"domain '{domain.Trim()}'";
            var searchPart = string.IsNullOrWhiteSpace(search) ? "" : $" matching '{search.Trim()}'";
            return includeUnavailable
                ? $"No entities found in {scope}{searchPart}. Try a different domain or search term, or ListEntities without filters."
                : $"No available entities found in {scope}{searchPart}. Call ListEntities with includeUnavailable=true to see offline devices.";
        }

        return FormatEntityList(filtered, domain, search);
    }

    private static bool IsUnavailableState(string? state) =>
        string.Equals(state, "unavailable", StringComparison.OrdinalIgnoreCase);

    private static List<EntitySnapshot> FilterEntities(
        List<EntitySnapshot> entities,
        string? domain,
        string? search,
        bool controllableOnly,
        ISet<string> controllableDomains,
        bool includeUnavailable)
    {
        IEnumerable<EntitySnapshot> q = entities;

        if (!string.IsNullOrWhiteSpace(domain))
        {
            var d = domain.Trim();
            q = q.Where(e => DomainOf(e.EntityId).Equals(d, StringComparison.OrdinalIgnoreCase));
        }
        else if (controllableOnly)
        {
            q = q.Where(e => controllableDomains.Contains(DomainOf(e.EntityId)));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var terms = search.Trim().Split([' ', '\t', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            q = q.Where(e => terms.All(term =>
                e.EntityId.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                e.FriendlyName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (e.AreaName is not null && e.AreaName.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                (e.ExtraSearchText is not null && e.ExtraSearchText.Contains(term, StringComparison.OrdinalIgnoreCase))));
        }

        if (!includeUnavailable)
            q = q.Where(e => !IsUnavailableState(e.State));

        var list = q.ToList();
        list.Sort((a, b) =>
        {
            var byAvailability = (IsUnavailableState(a.State) ? 1 : 0)
                .CompareTo(IsUnavailableState(b.State) ? 1 : 0);
            if (byAvailability != 0)
                return byAvailability;
            var byName = string.Compare(a.FriendlyName, b.FriendlyName, StringComparison.OrdinalIgnoreCase);
            return byName != 0 ? byName : string.Compare(a.EntityId, b.EntityId, StringComparison.OrdinalIgnoreCase);
        });
        return list;
    }

    private static string FormatEntityList(List<EntitySnapshot> entities, string? domain, string? search)
    {
        var sb = new StringBuilder();
        var scope = string.IsNullOrWhiteSpace(domain) ? "controllable" : domain.Trim();
        var searchPart = string.IsNullOrWhiteSpace(search) ? "" : $", search=\"{search.Trim()}\"";
        var total = entities.Count;
        var shown = Math.Min(total, MaxListLines);

        sb.AppendLine($"Found {total} {scope} entity(ies){searchPart}:");

        // Group by domain for readability when multi-domain
        var grouped = entities.Take(shown).GroupBy(e => DomainOf(e.EntityId), StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

        foreach (var group in grouped)
        {
            if (string.IsNullOrWhiteSpace(domain))
                sb.AppendLine($"[{group.Key}]");
            foreach (var e in group)
            {
                var areaBit = string.IsNullOrWhiteSpace(e.AreaName) ? "" : $" [{e.AreaName}]";
                var availabilityBit = IsUnavailableState(e.State) ? " — offline (unavailable)" : "";
                sb.AppendLine($"  • {e.FriendlyName}{areaBit} → {e.EntityId} (currently {e.State}){availabilityBit}");
            }
        }

        if (total > shown)
            sb.AppendLine($"… and {total - shown} more. Narrow with domain or search.");

        return sb.ToString().TrimEnd();
    }

    private static bool TryParseEntity(JsonElement entity, out EntitySnapshot snap)
    {
        snap = default!;
        if (!entity.TryGetProperty("entity_id", out var idEl))
            return false;

        var entityId = idEl.GetString() ?? "";
        if (string.IsNullOrWhiteSpace(entityId))
            return false;

        var state = entity.TryGetProperty("state", out var stateEl) ? stateEl.GetString() ?? "unknown" : "unknown";
        var friendly = entityId;
        string? extra = null;

        if (entity.TryGetProperty("attributes", out var attrs))
        {
            if (attrs.TryGetProperty("friendly_name", out var fn))
                friendly = fn.GetString() ?? entityId;

            // Help media_player search by source names
            if (attrs.TryGetProperty("source_list", out var sources) && sources.ValueKind == JsonValueKind.Array)
            {
                var parts = new List<string>();
                foreach (var s in sources.EnumerateArray())
                {
                    if (s.ValueKind == JsonValueKind.String && s.GetString() is { } v)
                        parts.Add(v);
                }

                if (parts.Count > 0)
                    extra = string.Join(' ', parts);
            }

            if (attrs.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.String)
                extra = string.IsNullOrEmpty(extra) ? source.GetString() : $"{extra} {source.GetString()}";
        }

        snap = new EntitySnapshot(entityId, friendly, state, extra);
        return true;
    }

    private static string DomainOf(string entityId)
    {
        var dot = entityId.IndexOf('.');
        return dot > 0 ? entityId[..dot] : entityId;
    }

    /// <summary>
    /// Field names for one service from GET /api/services (e.g. select_option → option).
    /// Capped so a service with many optional fields does not bloat the list.
    /// </summary>
    private static List<string> ReadFieldNames(JsonElement service)
    {
        var names = new List<string>();
        if (service.ValueKind != JsonValueKind.Object ||
            !service.TryGetProperty("fields", out var fields) ||
            fields.ValueKind != JsonValueKind.Object)
            return names;

        foreach (var field in fields.EnumerateObject())
        {
            names.Add(field.Name);
            if (names.Count >= 6)
                break;
        }

        return names;
    }

    /// <summary>
    /// Formats a return_response payload. Todo lists become a compact numbered list
    /// (summary + status, no uids); anything else is raw JSON, truncated.
    /// </summary>
    private static string FormatServiceResponse(JsonElement el)
    {
        if (TryFormatTodoItems(el, out var todoText))
            return todoText;

        return "Service response:\n" + Truncate(el.GetRawText(), 1500);
    }

    private static bool TryFormatTodoItems(JsonElement el, out string text)
    {
        text = "";
        var sections = new List<string>();

        void Collect(JsonElement items, string name)
        {
            if (items.ValueKind != JsonValueKind.Array)
                return;

            var lines = new List<string>();
            foreach (var item in items.EnumerateArray())
            {
                if (lines.Count >= 40 || item.ValueKind != JsonValueKind.Object)
                    continue;
                if (!item.TryGetProperty("summary", out var summaryEl) || summaryEl.ValueKind != JsonValueKind.String)
                    continue;
                var summary = summaryEl.GetString();
                if (string.IsNullOrWhiteSpace(summary))
                    continue;

                var status = item.TryGetProperty("status", out var statusEl) && statusEl.ValueKind == JsonValueKind.String
                    ? statusEl.GetString()
                    : null;
                lines.Add(string.IsNullOrWhiteSpace(status) || string.Equals(status, "needs_action", StringComparison.OrdinalIgnoreCase)
                    ? summary
                    : $"{summary} ({status})");
            }

            if (lines.Count == 0)
                return;

            var sb = new StringBuilder($"{name} — {lines.Count} item{(lines.Count == 1 ? "" : "s")}:");
            for (var i = 0; i < lines.Count; i++)
                sb.Append('\n').Append(i + 1).Append(". ").Append(lines[i]);
            sections.Add(sb.ToString());
        }

        if (el.ValueKind != JsonValueKind.Object)
            return false;

        foreach (var prop in el.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.Object && prop.Value.TryGetProperty("items", out var items))
                Collect(items, prop.Name);
        }

        if (sections.Count == 0 && el.TryGetProperty("items", out var topItems))
            Collect(topItems, "Items");

        if (sections.Count == 0)
            return false;

        text = string.Join("\n", sections);
        return true;
    }

    private static string FormatServiceSuccess(string domain, string service, string body)
    {
        var preview = SummarizeChangedStates(body);
        if (string.IsNullOrWhiteSpace(preview))
            return $"Called {domain}.{service} successfully.";

        return $"Called {domain}.{service} successfully.\n{preview}";
    }

    private static string SummarizeChangedStates(string body)
    {
        if (string.IsNullOrWhiteSpace(body) || body is "null" or "[]" or "{}")
            return "";

        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            // Return-response services (todo.get_items, weather.get_forecasts, …)
            // put their payload here; it is usually what the model asked for.
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("service_response", out var serviceResponse))
            {
                return FormatServiceResponse(serviceResponse);
            }

            // Newer HA with return_response shape, or plain array of states
            JsonElement states = root;
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("changed_states", out var changed))
                states = changed;

            if (states.ValueKind != JsonValueKind.Array)
            {
                var single = DescribeState(states);
                return string.IsNullOrWhiteSpace(single)
                    ? Truncate(body, 400)
                    : "Changed states:\n  • " + single;
            }

            var lines = new List<string>();
            foreach (var item in states.EnumerateArray())
            {
                var described = DescribeState(item);
                if (string.IsNullOrWhiteSpace(described))
                    continue;

                lines.Add("  • " + described);
                if (lines.Count >= 8)
                    break;
            }

            if (lines.Count == 0)
                return "";

            return "Changed states:\n" + string.Join('\n', lines);
        }
        catch
        {
            return Truncate(body, 400);
        }
    }

    /// <summary>
    /// Compact one-line state for the model: state plus the attributes a user is
    /// likely to ask about. Never the whole HA attribute blob.
    /// </summary>
    private static string? DescribeState(string raw)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            return DescribeState(doc.RootElement);
        }
        catch
        {
            return null;
        }
    }

    private static string? DescribeState(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
            return null;

        var id = item.TryGetProperty("entity_id", out var idEl) && idEl.ValueKind == JsonValueKind.String
            ? idEl.GetString() ?? ""
            : "";
        if (string.IsNullOrWhiteSpace(id))
            return null;

        var state = item.TryGetProperty("state", out var st) && st.ValueKind == JsonValueKind.String
            ? st.GetString() ?? "?"
            : "?";

        var friendly = id;
        var attrs = default(JsonElement);
        if (item.TryGetProperty("attributes", out var attrsEl) && attrsEl.ValueKind == JsonValueKind.Object)
        {
            attrs = attrsEl;
            if (attrs.TryGetProperty("friendly_name", out var fn) && fn.ValueKind == JsonValueKind.String)
                friendly = fn.GetString() ?? id;
        }

        var sb = new StringBuilder($"{friendly} ({id}) is {state}");
        if (attrs.ValueKind == JsonValueKind.Object)
            AppendKeyAttributes(sb, DomainOf(id), attrs);

        if (item.TryGetProperty("last_updated", out var lu) && lu.ValueKind == JsonValueKind.String)
        {
            var updated = lu.GetString();
            if (!string.IsNullOrWhiteSpace(updated))
                sb.Append(", updated=").Append(updated.Length >= 19 ? updated[..19] : updated);
        } else if (item.TryGetProperty("last_changed", out var lc) && lc.ValueKind == JsonValueKind.String)
        {
            var changed = lc.GetString();
            if (!string.IsNullOrWhiteSpace(changed))
                sb.Append(", updated=").Append(changed.Length >= 19 ? changed[..19] : changed);
        }

        var text = sb.ToString();
        return text.Length <= 500 ? text : text[..500] + "…";
    }

    private static void AppendKeyAttributes(StringBuilder sb, string domain, JsonElement attrs)
    {
        void Add(string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                sb.Append(", ").Append(name).Append('=').Append(value);
        }

        void AddNumber(string name, string property)
        {
            if (attrs.TryGetProperty(property, out var el) && el.ValueKind == JsonValueKind.Number)
                Add(name, el.GetRawText());
        }

        void AddString(string name, string property)
        {
            if (attrs.TryGetProperty(property, out var el) && el.ValueKind == JsonValueKind.String)
                Add(name, el.GetString());
        }

        void AddArray(string name, string property)
        {
            if (!attrs.TryGetProperty(property, out var el) || el.ValueKind != JsonValueKind.Array)
                return;

            var values = el.EnumerateArray()
                .Where(x => x.ValueKind is JsonValueKind.Number or JsonValueKind.String)
                .Take(8)
                .Select(x => x.ValueKind == JsonValueKind.Number ? x.GetRawText() : x.GetString())
                .Where(x => !string.IsNullOrWhiteSpace(x));
            var joined = string.Join(",", values);
            if (!string.IsNullOrWhiteSpace(joined))
                Add(name, "[" + joined + "]");
        }

        switch (domain)
        {
            case "light":
                AddNumber("brightness", "brightness");
                if (attrs.TryGetProperty("rgb_color", out var rgbEl) && rgbEl.ValueKind == JsonValueKind.Array)
                    AddArray("rgb_color", "rgb_color");
                else
                    AddArray("hs_color", "hs_color");
                AddNumber("color_temp_kelvin", "color_temp_kelvin");
                AddString("color_mode", "color_mode");
                AddString("effect", "effect");
                AddArray("modes", "supported_color_modes");
                break;

            case "media_player":
                if (attrs.TryGetProperty("volume_level", out var vol) && vol.ValueKind == JsonValueKind.Number)
                    Add("volume", $"{Math.Round(vol.GetDouble() * 100)}%");
                if (attrs.TryGetProperty("is_volume_muted", out var muted) &&
                    muted.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    Add("muted", muted.GetBoolean() ? "true" : "false");
                AddString("media_title", "media_title");
                AddString("source", "source");
                AddString("app_name", "app_name");
                AddString("sound_mode", "sound_mode");
                AddArray("sources", "source_list");
                AddArray("sound_modes", "sound_mode_list");
                break;

            case "climate":
                AddNumber("current_temperature", "current_temperature");
                AddNumber("temperature", "temperature");
                AddString("hvac_mode", "hvac_mode");
                AddString("hvac_action", "hvac_action");
                AddString("fan_mode", "fan_mode");
                AddString("preset_mode", "preset_mode");
                AddArray("hvac_modes", "hvac_modes");
                AddArray("fan_modes", "fan_modes");
                AddArray("preset_modes", "preset_modes");
                AddNumber("min_temp", "min_temp");
                AddNumber("max_temp", "max_temp");
                AddNumber("temp_step", "target_temp_step");
                break;

            case "select":
            case "input_select":
                AddArray("options", "options");
                break;

            case "number":
            case "input_number":
                AddNumber("min", "min");
                AddNumber("max", "max");
                AddNumber("step", "step");
                break;

            case "cover":
                AddNumber("position", "current_position");
                AddNumber("tilt", "current_tilt_position");
                break;

            case "vacuum":
                AddNumber("battery", "battery_level");
                AddString("fan_speed", "fan_speed");
                break;
        }

        AddString("unit", "unit_of_measurement");
    }

    private static string FormatConversationResponse(string raw)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            var sb = new StringBuilder();

            string? conversationId = null;
            if (root.TryGetProperty("conversation_id", out var cid))
                conversationId = cid.GetString();

            if (root.TryGetProperty("response", out var response))
            {
                var responseType = response.TryGetProperty("response_type", out var rt) ? rt.GetString() : null;
                string? speech = null;
                if (response.TryGetProperty("speech", out var speechObj))
                {
                    if (speechObj.TryGetProperty("plain", out var plain) &&
                        plain.TryGetProperty("speech", out var plainText))
                        speech = plainText.GetString();
                    else if (speechObj.TryGetProperty("ssml", out var ssml) &&
                             ssml.TryGetProperty("speech", out var ssmlText))
                        speech = ssmlText.GetString();
                }

                if (string.Equals(responseType, "error", StringComparison.OrdinalIgnoreCase))
                {
                    var code = "unknown";
                    if (response.TryGetProperty("data", out var data) &&
                        data.TryGetProperty("code", out var codeEl))
                        code = codeEl.GetString() ?? code;

                    sb.AppendLine($"Assist could not handle this (code: {code}).");
                    if (!string.IsNullOrWhiteSpace(speech))
                        sb.AppendLine(speech);
                    sb.AppendLine("Fall back to ListEntities + the matching control tool, or CallService for precise control.");
                }
                else
                {
                    sb.AppendLine($"Assist result ({responseType ?? "ok"}):");
                    if (!string.IsNullOrWhiteSpace(speech))
                        sb.AppendLine(speech);

                    if (response.TryGetProperty("data", out var data) &&
                        data.TryGetProperty("success", out var success) &&
                        success.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var t in success.EnumerateArray())
                        {
                            var name = t.TryGetProperty("name", out var n) ? n.GetString() : null;
                            var type = t.TryGetProperty("type", out var ty) ? ty.GetString() : null;
                            var id = t.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                            if (!string.IsNullOrWhiteSpace(name) || !string.IsNullOrWhiteSpace(id))
                                sb.AppendLine($"  • {name ?? id} ({type}{(id is null ? "" : $", {id}")})");
                        }
                    }
                }
            }
            else
            {
                sb.AppendLine(Truncate(raw, 600));
            }

            if (!string.IsNullOrWhiteSpace(conversationId))
                sb.AppendLine($"conversation_id: {conversationId}");

            return sb.ToString().TrimEnd();
        }
        catch
        {
            return Truncate(raw, 600);
        }
    }

    private static string Truncate(string text, int max)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= max)
            return text;
        return text[..max] + "…";
    }

    public static bool IsHaFailure(string? result) =>
        HomeAssistantResult.IsFailure(result);

    private async Task<string> SendAsync(
        HttpMethod method,
        string url,
        string token,
        HttpContent? content,
        CancellationToken ct,
        string operation)
    {
        var sw = Stopwatch.StartNew();
        Log($"HTTP {method} {DescribeEndpoint(url)} [{operation}]");

        try
        {
            using var request = new HttpRequestMessage(method, url) { Content = content };
            request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");

            using var resp = await _http.SendAsync(request, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            sw.Stop();

            Log($"HTTP {method} {DescribeEndpoint(url)} → {(int)resp.StatusCode} {resp.StatusCode} in {sw.ElapsedMilliseconds}ms, body {body.Length} chars [{operation}]");

            if (resp.IsSuccessStatusCode)
                return body;

            if (resp.StatusCode == HttpStatusCode.Unauthorized)
            {
                return $"HA error Unauthorized: token rejected (length {token.Length} chars). " +
                       "Re-paste the long-lived token from HA Profile → Security, then test again. " +
                       "Note: MAUI talks to Home Assistant directly — these calls won't appear in browser DevTools.";
            }

            return $"HA error {resp.StatusCode}: {body}";
        }
        catch (Exception ex)
        {
            sw.Stop();
            Log($"HTTP {method} {DescribeEndpoint(url)} FAILED after {sw.ElapsedMilliseconds}ms [{operation}]: {DescribeException(ex)}");
            return FormatNetworkError(ex, url, sw.Elapsed, operation, ct);
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            // LAN IPs must not go through the system proxy (common cause of 15s+ hangs).
            UseProxy = false,
            Proxy = null,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };

        return new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(45)
        };
    }

    private string FormatNetworkError(Exception ex, string url, TimeSpan elapsed, string operation, CancellationToken ct)
    {
        var endpoint = DescribeEndpoint(url);
        var root = ex.InnerException ?? ex;

        if (ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            return $"Connection timed out after {elapsed.TotalSeconds:0.#}s reaching {endpoint} [{operation}]. " +
                   "Checks: Home Assistant is running, the IP/port is correct, this PC is on the same LAN, " +
                   "and Windows Firewall allows Wizionic on Private networks. " +
                   $"Details: {DescribeException(root)}";
        }

        if (root is HttpRequestException or SocketException)
        {
            return $"Connection failed to {endpoint} after {elapsed.TotalSeconds:0.#}s [{operation}]. " +
                   $"Details: {DescribeException(root)}";
        }

        return $"Connection failed to {endpoint} [{operation}]: {DescribeException(ex)}";
    }

    private void Log(string message)
    {
        _logger.LogInformation("{Message}", message);
        Console.WriteLine($"[HomeAssistant] {message}");
        Debug.WriteLine($"[HomeAssistant] {message}");
    }

    private static string DescribeEndpoint(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return url;

        return $"{uri.Scheme}://{uri.Authority}{uri.AbsolutePath}";
    }

    private static string DescribeException(Exception ex)
    {
        var parts = new List<string> { $"{ex.GetType().Name}: {ex.Message}" };
        if (ex.InnerException != null)
            parts.Add($"inner {ex.InnerException.GetType().Name}: {ex.InnerException.Message}");
        return string.Join(" | ", parts);
    }

    private sealed record EntitySnapshot(
        string EntityId,
        string FriendlyName,
        string State,
        string? ExtraSearchText,
        string? AreaName = null);

    public void Dispose()
    {
        HomeAssistantWebSocket? ws;
        lock (_wsGate)
        {
            ws = _ws;
            _ws = null;
        }

        if (ws is not null)
            _ = ws.DisposeAsync();
    }
}
