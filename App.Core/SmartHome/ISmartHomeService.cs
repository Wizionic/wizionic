namespace App.Core.SmartHome;

/// <summary>
/// Platform-specific smart home integration (e.g. Home Assistant on MAUI).
/// </summary>
public interface ISmartHomeService
{
    bool IsConfigured { get; }

    /// <summary>
    /// Test credentials without requiring them to be saved first.
    /// </summary>
    Task<string> TestConnectionAsync(string baseUrl, string token, CancellationToken ct = default);

    Task<string> CallServiceAsync(
        string domain,
        string service,
        object serviceData,
        CancellationToken ct = default);

    /// <summary>
    /// Calls a service that supports <c>return_response</c> (todo.get_items,
    /// weather.get_forecasts, calendar.get_events, …) and returns its payload.
    /// </summary>
    Task<string> CallServiceAsync(
        string domain,
        string service,
        object serviceData,
        bool returnResponse,
        CancellationToken ct = default) =>
        CallServiceAsync(domain, service, serviceData, ct);

    Task<string> GetEntityStateAsync(string entityId, CancellationToken ct = default);

    /// <summary>
    /// List entities from GET /api/states, optionally filtered by domain and/or search text
    /// (matches entity_id, friendly_name, device name, or area). When domain is null, returns
    /// controllable domains only (derived from GET /api/services). Unavailable entities are
    /// hidden unless <paramref name="includeUnavailable"/> is set.
    /// </summary>
    Task<string> ListEntitiesAsync(
        string? domain = null,
        string? search = null,
        bool includeUnavailable = false,
        CancellationToken ct = default);

    /// <summary>
    /// Compact multi-domain catalog for settings cache / system prompt (grouped by domain).
    /// </summary>
    Task<string> BuildDeviceCatalogAsync(CancellationToken ct = default);

    /// <summary>
    /// List available services from GET /api/services, optionally filtered by domain.
    /// </summary>
    Task<string> ListServicesAsync(string? domain = null, CancellationToken ct = default);

    /// <summary>
    /// Process natural language via HA Assist (POST /api/conversation/process).
    /// Secondary path; prefer ListEntities + CallService for precise control.
    /// </summary>
    Task<string> ProcessConversationAsync(string text, string? conversationId = null, CancellationToken ct = default);

    /// <summary>
    /// Returns a human-readable list of light entities (entity_id + friendly name).
    /// Prefer <see cref="ListEntitiesAsync"/> with domain "light" for new code.
    /// </summary>
    Task<string> ListLightEntitiesAsync(CancellationToken ct = default);

    /// <summary>GET /api/config — location name, version, time zone.</summary>
    Task<HaInstanceInfo> GetInstanceInfoAsync(CancellationToken ct = default);

    /// <summary>
    /// Waits for the next state change of an entity (websocket). Returns null on timeout or
    /// when the transport has no live connection, so callers keep their polling path.
    /// </summary>
    Task<string?> WaitForStateAsync(string entityId, TimeSpan timeout, CancellationToken ct = default) =>
        Task.FromResult<string?>(null);

    /// <summary>
    /// Controllable entities with optional area names (for the Home Assistant page).
    /// </summary>
    Task<IReadOnlyList<HaDeviceRow>> GetDeviceRowsAsync(CancellationToken ct = default);
}

