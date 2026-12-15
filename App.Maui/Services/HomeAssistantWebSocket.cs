using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using App.Core.SmartHome;

namespace App.Maui.Services;

/// <summary>One entity from the Home Assistant entity registry.</summary>
public sealed record HaRegistryEntity(
    string EntityId,
    string? DeviceId,
    string? AreaId,
    string? Name,
    IReadOnlyList<string> Aliases);

/// <summary>One device from the Home Assistant device registry.</summary>
public sealed record HaRegistryDevice(string Id, string? Name, string? AreaId);

/// <summary>
/// The four Home Assistant registries, read over the WebSocket after auth. These are the
/// authoritative source for device names, areas, floors, and entity aliases — REST has none
/// of them, and the old template area lookup can be disabled on a server.
/// </summary>
public sealed record HaRegistrySnapshot(
    IReadOnlyDictionary<string, string> AreaNames,
    IReadOnlyDictionary<string, string> FloorNames,
    IReadOnlyDictionary<string, string> AreaFloors,
    IReadOnlyDictionary<string, HaRegistryEntity> Entities,
    IReadOnlyDictionary<string, HaRegistryDevice> Devices);

/// <summary>
/// Read-only Home Assistant WebSocket connection: one long-lived socket per base URL + token,
/// authenticates with <c>auth_required</c>/<c>auth</c>, subscribes to <c>state_changed</c>,
/// and lets callers read the cached states or await the next state change for an entity.
///
/// Writes still go through REST (POST /api/services). This exists to stop refetching all of
/// /api/states on every ListEntities and to confirm a change by waiting for it.
/// </summary>
public sealed class HomeAssistantWebSocket : IAsyncDisposable
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StateTtl = TimeSpan.FromSeconds(30);

    private readonly string _baseUrl;
    private readonly string _token;
    private readonly Action<string>? _log;

    private readonly object _gate = new();
    private ClientWebSocket? _socket;
    private Task? _loop;
    private CancellationTokenSource? _loopCts;
    private int _nextId;
    private int _generation;

    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _awaiters = new();
    private readonly ConcurrentDictionary<string, string> _statesById = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _connectGate = new(1, 1);

    private DateTime _cacheAt = DateTime.MinValue;
    private bool _disposed;
    private bool _connectedOnce;
    private volatile HaRegistrySnapshot? _registry;

    /// <summary>Registries fetched after auth, or null until loaded / when the server lacks them.</summary>
    public HaRegistrySnapshot? Registry => _registry;

    public HomeAssistantWebSocket(string baseUrl, string token, Action<string>? log = null)
    {
        _baseUrl = baseUrl.TrimEnd('/');
        _token = token;
        _log = log;
    }

    /// <summary>Start connecting in the background if not already connected or connecting.</summary>
    public void ConnectInBackground()
    {
        if (_disposed || IsConnected || _loop is { IsCompleted: false })
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                await EnsureConnectedAsync(CancellationToken.None);
            }
            catch
            {
                // best effort; the reconnect loop owns retries
            }
        });
    }

    /// <summary>True while the socket is open, authenticated, and subscribed.</summary>
    public bool IsConnected
    {
        get
        {
            lock (_gate)
                return _socket is { State: WebSocketState.Open } && _generation > 0;
        }
    }

    /// <summary>
    /// Returns every entity state as a raw JSON array, exactly like GET /api/states, so callers
    /// can reuse their existing parsing. Never null; falls back to an empty array while connecting.
    /// </summary>
    public async Task<string> GetStatesJsonAsync(CancellationToken ct = default)
    {
        // The supervisor connects on first use and reconnects on its own; we do not block
        // the caller on the socket handshake. A cold call is served by REST below and seeds
        // the cache, so ListEntities is never slower than before.
        await EnsureConnectedAsync(ct);
        if (!IsConnected)
            return "";

        if (!HasFreshCache())
        {
            await RefreshStatesAsync(ct);
        }

        var entities = new List<string>();
        foreach (var raw in _statesById.Values)
            entities.Add(raw);

        return "[" + string.Join(",", entities) + "]";
    }

    /// <summary>Reads one entity's latest pushed state from the socket cache, if present.</summary>
    public bool TryGetCachedState(string entityId, out string json) =>
        _statesById.TryGetValue(entityId, out json!);

    /// <summary>Clears the cache (e.g. after a service call) so the next read refetches.</summary>
    public void Invalidate()
    {
        _cacheAt = DateTime.MinValue;
        // state_changed events keep an open socket's cache current on their own; the next
        // read only needs a REST seed when the socket is down.
        if (!IsConnected)
            _statesById.Clear();
    }

    private bool HasFreshCache() =>
        DateTime.UtcNow - _cacheAt <= StateTtl;

    /// <summary>
    /// Waits until the given entity reports a new state, or the timeout elapses.
    /// Returns the raw state JSON, or null on timeout. Falls back to null immediately when
    /// the socket is not connected so callers can keep their polling path.
    /// </summary>
    public async Task<JsonElement?> WaitForStateChangeAsync(string entityId, TimeSpan timeout, CancellationToken ct = default)
    {
        if (!IsConnected)
            return null;

        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _awaiters[entityId] = tcs;
        using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        delayCts.CancelAfter(timeout);
        using var reg = delayCts.Token.Register(() => tcs.TrySetCanceled());

        try
        {
            return await tcs.Task;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            _awaiters.TryRemove(entityId, out _);
        }
    }

    // ── Connection supervisor ────────────────────────────────────────────────

    private async Task EnsureConnectedAsync(CancellationToken ct)
    {
        if (IsConnected || _loop is { IsCompleted: false })
            return;

        await _connectGate.WaitAsync(ct);
        try
        {
            if (_loop is { IsCompleted: false } || _disposed)
                return;

            _loopCts?.Dispose();
            _loopCts = new CancellationTokenSource();
            var token = _loopCts.Token;
            _loop = Task.Run(() => RunAsync(token), token);
        }
        finally
        {
            _connectGate.Release();
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var socket = new ClientWebSocket();
                socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
                var wsUri = BuildWsUri(_baseUrl + "/api/websocket");

                await socket.ConnectAsync(wsUri, ct);
                lock (_gate)
                {
                    _socket = socket;
                    _generation = 0;
                }

                await ReceiveUntilClosedAsync(socket, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException)
            {
                // Per-call timeout: try again after the reconnect delay.
            }
            catch (Exception ex)
            {
                _log?.Invoke($"websocket closed: {ex.Message}");
            }
            finally
            {
                lock (_gate)
                {
                    _socket = null;
                    _generation = 0;
                }

                FailPending("Home Assistant websocket disconnected.");
            }

            try
            {
                await Task.Delay(ReconnectDelay, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task ReceiveUntilClosedAsync(ClientWebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();

        while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            ms.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", ct); }
                    catch { /* best effort */ }
                    return;
                }

                // Skip binary frames (we only ever use text JSON).
                if (result.MessageType == WebSocketMessageType.Text)
                    ms.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);

            if (result.MessageType != WebSocketMessageType.Text || ms.Length == 0)
                continue;

            HandleMessage(Encoding.UTF8.GetString(ms.ToArray()));
        }
    }

    // ── Protocol ────────────────────────────────────────────────────────────

    private async void HandleMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement.Clone();
            if (!root.TryGetProperty("type", out var typeEl) || typeEl.ValueKind != JsonValueKind.String)
                return;

            var type = typeEl.GetString() ?? "";

            switch (type)
            {
                case "auth_required":
                    await SendAsync(new { type = "auth", access_token = _token });
                    break;

                case "auth_ok":
                    await OnAuthenticatedAsync();
                    break;

                case "auth_invalid":
                    _log?.Invoke("websocket auth invalid");
                    lock (_gate)
                        _socket?.Abort();
                    break;

                case "event":
                    OnEvent(root);
                    break;

                case "result":
                case "pong":
                    CompletePending(root);
                    break;
            }
        }
        catch (Exception ex)
        {
            _log?.Invoke($"websocket message error: {ex.Message}");
        }
    }

    private int NextId() => Interlocked.Increment(ref _nextId);

    private async Task OnAuthenticatedAsync()
    {
        bool first;
        lock (_gate)
        {
            first = _generation == 0 && !_connectedOnce;
            _connectedOnce = true;
            _generation = 1;
        }

        _log?.Invoke(first ? "connected (first connect)" : "reconnected");

        // Subscribe to every state change. The result of get_states also refreshes the cache.
        await SendAsync(new { id = NextId(), type = "subscribe_events", event_type = "state_changed" });
        await SendAsync(new { id = NextId(), type = "get_states" });

        // Registries are small and give authoritative device names, areas, floors, and aliases.
        _ = Task.Run(LoadRegistriesAsync);
    }

    private async Task LoadRegistriesAsync()
    {
        try
        {
            var areas = await TryRegistryAsync("config/area_registry/list");
            var floors = await TryRegistryAsync("config/floor_registry/list");
            var devices = await TryRegistryAsync("config/device_registry/list");
            var entities = await TryRegistryAsync("config/entity_registry/list");
            if (areas is null && devices is null && entities is null)
                return;

            var areaNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var floorNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var areaFloors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (areas is { ValueKind: JsonValueKind.Array } areaArr)
            {
                foreach (var a in areaArr.EnumerateArray())
                {
                    var id = Str(a, "area_id");
                    if (string.IsNullOrWhiteSpace(id))
                        continue;
                    var name = Str(a, "name");
                    if (!string.IsNullOrWhiteSpace(name))
                        areaNames[id] = name;
                    var floor = Str(a, "floor_id");
                    if (!string.IsNullOrWhiteSpace(floor))
                        areaFloors[id] = floor;
                }
            }

            if (floors is { ValueKind: JsonValueKind.Array } floorArr)
            {
                foreach (var f in floorArr.EnumerateArray())
                {
                    var id = Str(f, "floor_id");
                    var name = Str(f, "name");
                    if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(name))
                        floorNames[id] = name;
                }
            }

            var deviceMap = new Dictionary<string, HaRegistryDevice>(StringComparer.OrdinalIgnoreCase);
            if (devices is { ValueKind: JsonValueKind.Array } deviceArr)
            {
                foreach (var d in deviceArr.EnumerateArray())
                {
                    var id = Str(d, "id");
                    if (string.IsNullOrWhiteSpace(id))
                        continue;
                    var name = Str(d, "name_by_user") ?? Str(d, "name");
                    var areaId = Str(d, "area_id");
                    deviceMap[id] = new HaRegistryDevice(id, name, areaId);
                }
            }

            var entityMap = new Dictionary<string, HaRegistryEntity>(StringComparer.OrdinalIgnoreCase);
            if (entities is { ValueKind: JsonValueKind.Array } entityArr)
            {
                foreach (var e in entityArr.EnumerateArray())
                {
                    var id = Str(e, "entity_id");
                    if (string.IsNullOrWhiteSpace(id))
                        continue;
                    var aliases = new List<string>();
                    if (e.TryGetProperty("aliases", out var al) && al.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var a in al.EnumerateArray())
                        {
                            if (a.ValueKind == JsonValueKind.String && a.GetString() is { Length: > 0 } s)
                                aliases.Add(s);
                        }
                    }

                    entityMap[id] = new HaRegistryEntity(
                        id,
                        Str(e, "device_id"),
                        Str(e, "area_id"),
                        Str(e, "name"),
                        aliases);
                }
            }

            _registry = new HaRegistrySnapshot(areaNames, floorNames, areaFloors, entityMap, deviceMap);
            _log?.Invoke($"registries loaded: {areaNames.Count} areas, {floorNames.Count} floors, {deviceMap.Count} devices, {entityMap.Count} entities");
        }
        catch (Exception ex)
        {
            _log?.Invoke("registry fetch failed: " + ex.Message);
        }
    }

    private async Task<JsonElement?> TryRegistryAsync(string type)
    {
        try
        {
            var result = await RequestAsync(new { id = NextId(), type }, CancellationToken.None);
            return result;
        }
        catch
        {
            // Older HA versions may not have floors; keep the rest.
            return null;
        }
    }

    private static string? Str(JsonElement el, string name) =>
        el.ValueKind == JsonValueKind.Object &&
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    private void OnEvent(JsonElement root)
    {
        if (!root.TryGetProperty("event", out var ev) ||
            !ev.TryGetProperty("data", out var data))
            return;

        // state_changed data: { entity_id, old_state, new_state }
        if (!data.TryGetProperty("entity_id", out var idEl) || idEl.ValueKind != JsonValueKind.String)
            return;
        var entityId = idEl.GetString() ?? "";
        if (string.IsNullOrWhiteSpace(entityId))
            return;

        if (!data.TryGetProperty("new_state", out var newState) || newState.ValueKind != JsonValueKind.Object)
            return;

        var raw = newState.GetRawText();
        _statesById[entityId] = raw;
        _cacheAt = DateTime.UtcNow;

        if (_awaiters.TryRemove(entityId, out var awaiter))
            awaiter.TrySetResult(newState.Clone());
    }

    private void CompletePending(JsonElement root)
    {
        if (!root.TryGetProperty("id", out var idEl))
            return;
        var key = idEl.ToString();
        if (!_pending.TryRemove(key, out var tcs))
            return;

        if (root.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.False)
        {
            var err = root.TryGetProperty("error", out var e) && e.TryGetProperty("message", out var m)
                ? m.GetString() ?? "error"
                : "error";
            tcs.TrySetException(new InvalidOperationException("Home Assistant websocket: " + err));
            return;
        }

        if (root.TryGetProperty("result", out var result))
            tcs.TrySetResult(result.Clone());
        else
            tcs.TrySetResult(default);
    }

    private async Task RefreshStatesAsync(CancellationToken ct)
    {
        if (IsConnected)
        {
            // get_states over the socket updates the cache; also serves as a liveness check.
            try
            {
                var result = await RequestAsync(new { id = NextId(), type = "get_states" }, ct);
                if (result is { ValueKind: JsonValueKind.Array } arr)
                    LoadStates(arr);
                return;
            }
            catch (Exception ex)
            {
                _log?.Invoke($"get_states over websocket failed: {ex.Message}");
            }
        }

        // Fallback: REST fetch, same shape as GET /api/states.
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", $"Bearer {_token}");
            var json = await http.GetStringAsync(_baseUrl + "/api/states", ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
                LoadStates(doc.RootElement);
        }
        catch (Exception ex)
        {
            _log?.Invoke($"REST /api/states fallback failed: {ex.Message}");
        }
    }

    /// <summary>Seeds the cache from a REST GET /api/states body so the next call is served locally.</summary>
    public void LoadStatesFromJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
            LoadStates(doc.RootElement);
    }

    private void LoadStates(JsonElement array)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("entity_id", out var idEl) ||
                idEl.ValueKind != JsonValueKind.String)
                continue;

            var id = idEl.GetString() ?? "";
            if (string.IsNullOrWhiteSpace(id))
                continue;

            seen.Add(id);
            _statesById[id] = item.GetRawText();
        }

        // Drop entities that disappeared from the instance.
        foreach (var existing in _statesById.Keys)
        {
            if (!seen.Contains(existing))
                _statesById.TryRemove(existing, out _);
        }

        _cacheAt = DateTime.UtcNow;
    }

    private async Task<JsonElement?> RequestAsync(object message, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        string key;
        using (var doc = JsonDocument.Parse(JsonSerializer.Serialize(message)))
        {
            key = doc.RootElement.GetProperty("id").ToString();
        }

        _pending[key] = tcs;
        try
        {
            await SendAsync(message);
            return await tcs.Task.WaitAsync(RequestTimeout, ct);
        }
        finally
        {
            _pending.TryRemove(key, out _);
        }
    }

    private Task SendAsync(object message)
    {
        ClientWebSocket? socket;
        lock (_gate)
            socket = _socket;

        if (socket is not { State: WebSocketState.Open })
            return Task.CompletedTask;

        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message));
        return socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);
    }

    private void FailPending(string reason)
    {
        foreach (var kv in _pending)
        {
            if (_pending.TryRemove(kv.Key, out var tcs))
                tcs.TrySetException(new InvalidOperationException(reason));
        }

        foreach (var kv in _awaiters)
            kv.Value.TrySetCanceled();
    }

    private static Uri BuildWsUri(string httpUrl)
    {
        var uri = new Uri(httpUrl);
        var builder = new UriBuilder(uri)
        {
            Scheme = uri.Scheme == Uri.UriSchemeHttps ? "wss" : "ws",
            Port = uri.IsDefaultPort ? -1 : uri.Port
        };
        return builder.Uri;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;

        try
        {
            _loopCts?.Cancel();
        }
        catch
        {
            // ignore
        }

        try
        {
            ClientWebSocket? socket;
            lock (_gate)
                socket = _socket;
            if (socket is { State: WebSocketState.Open })
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
        }
        catch
        {
            // best effort
        }
        finally
        {
            _loopCts?.Dispose();
        }
    }
}
