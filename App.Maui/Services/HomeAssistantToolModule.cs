using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using App.Core.SmartHome;
using App.Core.Tools;
using App.Shared.Services.Tools;
using Microsoft.Extensions.AI;

namespace App.Maui.Services;

/// <summary>
/// Home Assistant tools: generic entity discovery and service control for any domain,
/// plus light convenience and Assist conversation as a secondary path.
/// </summary>
public sealed class HomeAssistantToolModule : IToolModule
{
    private readonly ISmartHomeService _ha;
    private readonly IToolExecutionTrace _trace;
    private readonly IToolConversationContext _convo;
    private readonly IReadOnlyList<AITool> _tools;

    /// <summary>Transport label for the last ListEntities call, or null when unknown.</summary>
    public string? LastTransport => (_ha as HomeAssistantService)?.LastTransport;

    public string ModuleName => "HomeAssistant";
    public bool IsAvailable => _ha.IsConfigured;

    public HomeAssistantToolModule(
        ISmartHomeService ha,
        IToolExecutionTrace trace,
        IToolConversationContext convo)
    {
        _ha = ha ?? throw new ArgumentNullException(nameof(ha));
        _trace = trace ?? throw new ArgumentNullException(nameof(trace));
        _convo = convo ?? throw new ArgumentNullException(nameof(convo));

        _tools =
        [
            AIFunctionFactory.Create(ListEntities),
            AIFunctionFactory.Create(ListServices),
            AIFunctionFactory.Create(ControlLight),
            AIFunctionFactory.Create(ControlMediaPlayer),
            AIFunctionFactory.Create(ControlClimate),
            AIFunctionFactory.Create(ControlCover),
            AIFunctionFactory.Create(ActivateScene),
            AIFunctionFactory.Create(RunScript),
            AIFunctionFactory.Create(GetEntityState),
            AIFunctionFactory.Create(CallService),
            AIFunctionFactory.Create(ProcessConversation)
        ];
    }

    public IReadOnlyList<AITool> GetTools() => IsAvailable ? _tools : [];

    [Description(
        "Find Home Assistant entity_ids by domain and/or search (room, device, or friendly name). " +
        "Unavailable entities are hidden unless includeUnavailable is true. Never invent entity_ids.")]
    private async Task<string> ListEntities(
        [Description("Optional HA domain filter, e.g. 'media_player', 'light', 'switch', 'climate', 'cover', 'scene', 'select', 'todo'")] string? domain = null,
        [Description("Optional search text matching friendly name, entity_id, or area, e.g. 'kitchen', 'denon', 'living room'")] string? search = null,
        [Description("Include entities that are currently unavailable or unknown. Default false.")] bool includeUnavailable = false)
    {
        _trace.Record($"🏠 list_entities(domain=\"{domain ?? ""}\", search=\"{search ?? ""}\"{(includeUnavailable ? ", includeUnavailable" : "")})");
        var result = await _ha.ListEntitiesAsync(domain, search, includeUnavailable);
        RecordStateTransport();
        TraceResult(result);
        return result;
    }

    /// <summary>One line saying how the last state read was served (WebSocket cache or REST).</summary>
    private void RecordStateTransport()
    {
        var transport = LastTransport;
        if (string.IsNullOrWhiteSpace(transport))
            return;

        _trace.Record(transport switch
        {
            "ws-cache" => "🔌 [ws] states served from socket cache",
            "rest-seed" => "🔌 [ws] cache seeded from REST (socket still connecting)",
            _ => "🔌 [ws] states fetched from REST"
        });
    }

    [Description(
        "List the services a Home Assistant domain exposes (for example fan, vacuum, select, todo, remote, button, timer). " +
        "Pass a domain to also see each service's field names in parentheses — use those keys in CallService's service_data. " +
        "Use this when no convenience tool covers the device, then call CallService with domain + service.")]
    private async Task<string> ListServices(
        [Description("Optional domain, e.g. 'fan', 'vacuum', 'select', 'todo', 'remote', 'button'")] string? domain = null)
    {
        _trace.Record($"🏠 list_services(domain=\"{domain ?? ""}\")");
        var result = await _ha.ListServicesAsync(domain);
        TraceResult(result);
        return result;
    }

    [Description("Turn a light on/off with optional brightness percent, relative brightness change, color, or color temperature.")]
    private async Task<string> ControlLight(
        [Description("Entity ID, e.g. 'light.kitchen'")] string entityId,
        [Description("State: 'on' or 'off'")] string state,
        [Description("Optional color name (e.g. 'purple', 'violet', 'magenta') or hex like '#8000FF'. Vivid colors are sent as rgb_color. 'white', 'warm white', 'cool white', and 'daylight' are sent as a color temperature instead. Omit unless the user asked for a color.")] string? color = null,
        [Description("Optional absolute brightness percent 0-100 (50 means half brightness). Omit unless the user gave a specific level.")] int? brightnessPct = null,
        [Description("Optional white color temperature in kelvin: 2700 warm, 4000 neutral, 5500 daylight. Use instead of color when the user asks for a white tone.")] int? colorTempKelvin = null,
        [Description("Optional RELATIVE brightness change in percent: negative dims (e.g. -20), positive brightens (e.g. 20). Use for 'dim', 'brighter', 'a bit darker' when no absolute level is given. Do not combine with brightnessPct.")] int? stepPct = null)
    {
        if (string.IsNullOrWhiteSpace(entityId))
            return "Entity ID is required.";

        if (brightnessPct.HasValue && stepPct.HasValue)
            return "Use brightnessPct for an absolute level or stepPct for a relative change, not both.";

        var normalizedState = state?.Trim().ToLowerInvariant() ?? "";

        if (normalizedState == "off")
        {
            _trace.Record($"🏠 control_light(entity=\"{entityId}\", state=\"off\")");
            var offResult = await _ha.CallServiceAsync("light", "turn_off", new { entity_id = entityId });
            TraceResult(offResult);
            return await ConfirmLightChangeAsync(entityId, offResult, "off", null, null);
        }

        if (normalizedState != "on")
            return "State must be 'on' or 'off'.";

        var serviceData = new Dictionary<string, object?> { ["entity_id"] = entityId };
        if (brightnessPct is int pct)
            serviceData["brightness_pct"] = Math.Clamp(pct, 0, 100);
        if (stepPct is int step)
            serviceData["brightness_step_pct"] = Math.Clamp(step, -100, 100);
        var colorToken = TryApplyColor(serviceData, color, colorTempKelvin);

        _trace.Record($"🏠 control_light(entity=\"{entityId}\", {DescribeLightRequest(serviceData)})");
        _trace.Record($"🏠 control_light_payload({JsonSerializer.Serialize(serviceData)})");

        var onResult = await _ha.CallServiceAsync("light", "turn_on", serviceData);
        TraceResult(onResult);
        return await ConfirmLightChangeAsync(
            entityId, onResult, "on",
            brightnessPct: stepPct.HasValue ? null : brightnessPct,
            serviceData, colorToken);
    }

    /// <summary>
    /// Maps a requested color onto the service payload via <see cref="HomeAssistantLightColor"/>:
    /// vivid colors as rgb_color, white tones as color_temp_kelvin, known HA names as color_name.
    /// </summary>
    private static string? TryApplyColor(
        Dictionary<string, object?> serviceData,
        string? color,
        int? colorTempKelvin)
    {
        var resolved = HomeAssistantLightColor.Resolve(color, colorTempKelvin);
        if (resolved is null)
            return null;

        HomeAssistantLightColor.Apply(resolved, serviceData);
        return resolved.Token;
    }

    /// <summary>
    /// True when the JSON already names the same color the request asked for, so a
    /// half-applied bulb (brightness updated, color not yet) triggers one confirmation pass.
    /// </summary>
    private static bool RgbMatches(IReadOnlyList<int>? requested, string stateText) =>
        requested is { Count: 3 } &&
        Regex.IsMatch(stateText,
            $@"rgb_color=\[{requested[0]},\s*{requested[1]},\s*{requested[2]}\]",
            RegexOptions.IgnoreCase);

    private static string DescribeLightRequest(IReadOnlyDictionary<string, object?> data)
    {
        var parts = new List<string>();
        if (data.TryGetValue("brightness_pct", out var pct) && pct is not null)
            parts.Add($"brightness_pct={pct}");
        if (data.TryGetValue("brightness_step_pct", out var step) && step is not null)
            parts.Add($"brightness_step_pct={step}");
        if (data.TryGetValue("color_temp_kelvin", out var k) && k is not null)
            parts.Add($"color_temp_kelvin={k}");
        if (data.TryGetValue("rgb_color", out var rgb) && rgb is int[] values)
            parts.Add($"rgb_color=[{string.Join(",", values)}]");
        if (data.TryGetValue("color_name", out var name) && name is not null)
            parts.Add($"color_name={name}");
        return parts.Count == 0 ? "state=\"on\"" : "state=\"on\", " + string.Join(", ", parts);
    }

    /// <summary>
    /// HA integrations can accept a service call and still report the old state. Confirm by
    /// waiting on the websocket for state_changed events until the full request matches
    /// (state, brightness within tolerance, and the requested RGB); fall back to a REST read,
    /// then one retry with transition 0. Bulbs that report brightness and colour separately,
    /// and slow ones such as LIFX, get the whole window instead of one fixed poll.
    /// </summary>
    private async Task<string> ConfirmLightChangeAsync(
        string entityId,
        string result,
        string expectedState,
        int? brightnessPct,
        IReadOnlyDictionary<string, object?>? request,
        string? colorToken = null)
    {
        if (HomeAssistantResult.IsFailure(result))
            return result;

        // Say which transport confirmed the change: the websocket push or a REST read.
        var confirmTransport = (_ha as HomeAssistantService)?.LastConfirmTransport;
        _trace.Record(string.Equals(confirmTransport, "ws-event", StringComparison.OrdinalIgnoreCase)
            ? "🔌 [ws] confirmation via state_changed push"
            : "🔌 [rest] confirmation via GET /api/states");

        if (result.Contains("is unavailable", StringComparison.OrdinalIgnoreCase))
            return result + "\n" + UnavailableNote;

        var requestedRgb = request is not null &&
                           request.TryGetValue("rgb_color", out var rgbObj) && rgbObj is int[] rgbArr
            ? rgbArr
            : null;

        bool FullMatch(string? state) =>
            LightStateMatches(state, expectedState, brightnessPct)
            && (requestedRgb is null || RgbMatches(requestedRgb, state));

        // A relative step (brightness_step_pct) cannot be verified against the state that was
        // current before the command: wait for a pushed change / a fresh read instead.
        var isRelative = request is not null && request.ContainsKey("brightness_step_pct");

        // If the service call's own wait already received a pushed state_changed, that event
        // *is* the change a relative step asked for.
        if (isRelative && string.Equals(confirmTransport, "ws-event", StringComparison.OrdinalIgnoreCase)
            && FullMatch(result))
            return result;

        if (!isRelative && FullMatch(result))
            return result;

        // The last pushed state may already match (an event that arrived between the service
        // call's own wait and this check). Prefer it over waiting for a further event.
        var cachedNow = (_ha as HomeAssistantService)?.GetCachedEntityState(entityId);
        if (!string.IsNullOrWhiteSpace(cachedNow) && FullMatch(cachedNow)
            && (!isRelative || !string.Equals(
                NormalizeStateText(cachedNow),
                NormalizeStateText(ConfirmedStateText(result)),
                StringComparison.Ordinal)))
        {
            _trace.Record($"🔌 [ws] confirmed from socket cache: {Truncate(cachedNow.Replace('\n', ' '), 400)}");
            return WithConfirmedState(result, cachedNow);
        }

        // Wait on pushed state changes until the whole request matches. A bulb may emit
        // several events (brightness first, colour later), so keep checking until the
        // deadline rather than taking only the first one.
        var deadline = DateTime.UtcNow + WaitWindow;
        string? state = null;
        while (DateTime.UtcNow < deadline)
        {
            var changed = await _ha.WaitForStateAsync(entityId, deadline - DateTime.UtcNow);
            if (changed is null)
                break; // socket down, or no further event inside the window
            state = changed;
            if (FullMatch(state))
            {
                _trace.Record($"🔌 [ws] confirmed by state_changed event: {Truncate(state.Replace('\n', ' '), 400)}");
                return WithConfirmedState(result, state);
            }
        }

        // No matching push: read the state once (socket down, or the event was missed).
        state = await _ha.GetEntityStateAsync(entityId);
        if (isRelative && string.Equals(
                NormalizeStateText(state),
                NormalizeStateText(ConfirmedStateText(result)),
                StringComparison.Ordinal))
        {
            // Relative step: the first read may predate the change on a slow bulb.
            await Task.Delay(400);
            state = await _ha.GetEntityStateAsync(entityId);
        }

        if (FullMatch(state))
        {
            _trace.Record($"🔌 [rest] confirmed by state read: {Truncate(state.Replace('\n', ' '), 400)}");
            return WithConfirmedState(result, state);
        }

        if (request is not null)
        {
            var retryData = new Dictionary<string, object?>(request) { ["transition"] = 0 };
            _trace.Record($"🏠 control_light_retry({JsonSerializer.Serialize(retryData)})");
            var retryResult = await _ha.CallServiceAsync(
                "light", expectedState == "on" ? "turn_on" : "turn_off", retryData);
            TraceResult(retryResult);

            if (HomeAssistantResult.IsFailure(retryResult))
                return retryResult;

            var retryDeadline = DateTime.UtcNow + RetryWaitWindow;
            while (DateTime.UtcNow < retryDeadline)
            {
                var changed = await _ha.WaitForStateAsync(entityId, retryDeadline - DateTime.UtcNow);
                if (changed is null)
                    break;
                state = changed;
                if (FullMatch(state))
                {
                    _trace.Record($"🔌 [ws] confirmed by state_changed event after retry: {Truncate(state.Replace('\n', ' '), 400)}");
                    return WithConfirmedState(retryResult, state);
                }
            }

            var retryState = await _ha.GetEntityStateAsync(entityId);
            if (FullMatch(retryState))
            {
                _trace.Record($"🔌 [rest] confirmed by state read after retry: {Truncate(retryState.Replace('\n', ' '), 400)}");
                return WithConfirmedState(retryResult, retryState);
            }

            result = retryResult;
            state = retryState;
        }

        var expected = new List<string> { $"is {expectedState}" };
        if (brightnessPct is int pct && pct > 0)
            expected.Add($"~{pct}% brightness");
        if (!string.IsNullOrWhiteSpace(colorToken))
            expected.Add(colorToken);
        return $"{result}\nRequested {string.Join(", ", expected)}; HA reports:\n{state}\nThe change was not confirmed.";
    }

    /// <summary>How long to keep waiting for pushed state to match the request (slow bulbs).</summary>
    private static readonly TimeSpan WaitWindow = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan RetryWaitWindow = TimeSpan.FromSeconds(3);

    private const string UnavailableNote =
        "This entity is unavailable in Home Assistant, so the command may not have reached the device. " +
        "Call ListEntities with includeUnavailable to see other candidates.";

    /// <summary>The state text appended to a service result ("Confirmed state:\n…"), or the result itself.</summary>
    private static string ConfirmedStateText(string result)
    {
        const string marker = "Confirmed state:\n";
        var index = result.IndexOf(marker, StringComparison.Ordinal);
        return index >= 0 ? result[(index + marker.Length)..] : result;
    }

    /// <summary>
    /// Attaches a confirmed state to a service result, replacing an earlier "Confirmed state:"
    /// block so the model never sees two (a stale one from the service call and a newer one).
    /// </summary>
    private static string WithConfirmedState(string result, string state)
    {
        const string marker = "Confirmed state:\n";
        var index = result.IndexOf(marker, StringComparison.Ordinal);
        var head = index >= 0 ? result[..index].TrimEnd() : result.TrimEnd();
        return $"{head}\nConfirmed state:\n{state}";
    }

    private static string NormalizeStateText(string? state) =>
        (state ?? "").Replace("\r", "").Trim();

    private static bool LightStateMatches(string? text, string expectedState, int? brightnessPct)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;
        if (text.Contains("is unavailable", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!text.Contains($"is {expectedState}", StringComparison.OrdinalIgnoreCase))
            return false;

        if (brightnessPct is int pct && pct > 0)
        {
            var match = Regex.Match(text, @"\bbrightness=(\d{1,3})\b");
            if (!match.Success)
                return true; // state matched; this bulb does not report brightness

            if (!int.TryParse(match.Groups[1].Value, out var actual))
                return true;

            var expected255 = (int)Math.Round(Math.Clamp(pct, 1, 100) * 255.0 / 100.0);
            return Math.Abs(actual - expected255) <= 5;
        }

        return true;
    }

    [Description(
        "Control a media_player. volume_percent is 0-100. ListEntities(domain='media_player') if entity_id is unknown.")]
    private async Task<string> ControlMediaPlayer(
        [Description("Media player entity_id, e.g. 'media_player.living_room'. If two exist for the same device, prefer the one that is not unavailable.")] string entityId,
        [Description("Action: play, pause, stop, on, off, volume, or select_source")] string action,
        [Description("Volume percent 0-100 when action is 'volume' (e.g. 50 means half volume)")] int? volumePercent = null,
        [Description("Source name when action is 'select_source'")] string? source = null)
    {
        if (string.IsNullOrWhiteSpace(entityId))
            return "Entity ID is required. Call ListEntities(domain='media_player') first.";

        var act = (action ?? "").Trim().ToLowerInvariant();
        _trace.Record($"🏠 control_media_player(entity=\"{entityId}\", action=\"{act}\", volume={volumePercent?.ToString() ?? ""})");

        string domain = "media_player";
        string service;
        var serviceData = new Dictionary<string, object?> { ["entity_id"] = entityId.Trim() };

        switch (act)
        {
            case "play":
            case "media_play":
                service = "media_play";
                break;
            case "pause":
            case "media_pause":
                service = "media_pause";
                break;
            case "stop":
            case "media_stop":
                service = "media_stop";
                break;
            case "on":
            case "turn_on":
                service = "turn_on";
                break;
            case "off":
            case "turn_off":
                service = "turn_off";
                break;
            case "volume":
            case "volume_set":
            case "set_volume":
                if (!volumePercent.HasValue)
                    return "volume_percent (0-100) is required when action is volume.";
                service = "volume_set";
                serviceData["volume_level"] = Math.Clamp(volumePercent.Value, 0, 100) / 100.0;
                break;
            case "select_source":
            case "source":
                if (string.IsNullOrWhiteSpace(source))
                    return "source is required when action is select_source.";
                service = "select_source";
                serviceData["source"] = source.Trim();
                break;
            default:
                return "Action must be one of: play, pause, stop, on, off, volume, select_source.";
        }

        var result = await _ha.CallServiceAsync(domain, service, serviceData);
        TraceResult(result);
        return result;
    }

    [Description(
        "Climate/HVAC. Do not set dangerous temperatures. ListEntities(domain='climate') if entity_id is unknown.")]
    private async Task<string> ControlClimate(
        [Description("Climate entity_id, e.g. 'climate.living_room'")] string entityId,
        [Description("Action: set_temperature, set_hvac_mode, off, or on")] string action,
        [Description("Target temperature when action is set_temperature")] double? temperature = null,
        [Description("HVAC mode when action is set_hvac_mode: heat, cool, heat_cool, auto, off, fan_only, dry")] string? hvacMode = null)
    {
        if (string.IsNullOrWhiteSpace(entityId))
            return "Entity ID is required. Call ListEntities(domain='climate') first.";

        var act = (action ?? "").Trim().ToLowerInvariant();
        _trace.Record($"🏠 control_climate(entity=\"{entityId}\", action=\"{act}\", temp={temperature?.ToString() ?? ""})");

        string service;
        var data = new Dictionary<string, object?> { ["entity_id"] = entityId.Trim() };
        switch (act)
        {
            case "set_temperature":
            case "temperature":
                if (!temperature.HasValue)
                    return "temperature is required when action is set_temperature.";
                service = "set_temperature";
                data["temperature"] = temperature.Value;
                break;
            case "set_hvac_mode":
            case "hvac_mode":
            case "mode":
                if (string.IsNullOrWhiteSpace(hvacMode))
                    return "hvac_mode is required when action is set_hvac_mode.";
                service = "set_hvac_mode";
                data["hvac_mode"] = hvacMode.Trim().ToLowerInvariant();
                break;
            case "off":
            case "turn_off":
                service = "turn_off";
                break;
            case "on":
            case "turn_on":
                service = "turn_on";
                break;
            default:
                return "Action must be one of: set_temperature, set_hvac_mode, off, on.";
        }

        var gate = HighRiskGate("climate", service, data, entityId.Trim());
        if (gate is not null)
            return gate;

        var result = await _ha.CallServiceAsync("climate", service, data);
        TraceResult(result);
        return result;
    }

    [Description(
        "Cover/blinds/garage. Garage doors only when the user named the door. ListEntities(domain='cover') if unknown.")]
    private async Task<string> ControlCover(
        [Description("Cover entity_id, e.g. 'cover.garage_door'")] string entityId,
        [Description("Action: open, close, stop, or set_position")] string action,
        [Description("Position 0-100 when action is set_position (0=closed, 100=open)")] int? position = null)
    {
        if (string.IsNullOrWhiteSpace(entityId))
            return "Entity ID is required. Call ListEntities(domain='cover') first.";

        var act = (action ?? "").Trim().ToLowerInvariant();
        _trace.Record($"🏠 control_cover(entity=\"{entityId}\", action=\"{act}\")");

        string service;
        var data = new Dictionary<string, object?> { ["entity_id"] = entityId.Trim() };
        switch (act)
        {
            case "open":
            case "open_cover":
                service = "open_cover";
                break;
            case "close":
            case "close_cover":
                service = "close_cover";
                break;
            case "stop":
            case "stop_cover":
                service = "stop_cover";
                break;
            case "set_position":
            case "position":
                if (!position.HasValue)
                    return "position (0-100) is required when action is set_position.";
                service = "set_cover_position";
                data["position"] = Math.Clamp(position.Value, 0, 100);
                break;
            default:
                return "Action must be one of: open, close, stop, set_position.";
        }

        var gate = HighRiskGate("cover", service, data, entityId.Trim(), coverIsGarage: IsGarageCover(entityId));
        if (gate is not null)
            return gate;

        var result = await _ha.CallServiceAsync("cover", service, data);
        TraceResult(result);
        return result;
    }

    [Description("Activate a scene. ListEntities(domain='scene') if entity_id is unknown.")]
    private async Task<string> ActivateScene(
        [Description("Scene entity_id, e.g. 'scene.movie_time'")] string entityId)
    {
        if (string.IsNullOrWhiteSpace(entityId))
            return "Entity ID is required. Call ListEntities(domain='scene') first.";

        _trace.Record($"🏠 activate_scene(entity=\"{entityId}\")");
        var result = await _ha.CallServiceAsync("scene", "turn_on", new { entity_id = entityId.Trim() });
        TraceResult(result);
        return result;
    }

    [Description("Run a named script only. ListEntities(domain='script') if entity_id is unknown.")]
    private async Task<string> RunScript(
        [Description("Script entity_id, e.g. 'script.good_night'")] string entityId)
    {
        if (string.IsNullOrWhiteSpace(entityId))
            return "Entity ID is required. Call ListEntities(domain='script') first.";

        _trace.Record($"🏠 run_script(entity=\"{entityId}\")");
        var result = await _ha.CallServiceAsync("script", "turn_on", new { entity_id = entityId.Trim() });
        TraceResult(result);
        return result;
    }

    [Description("Current state of one entity_id, with key attributes such as brightness, color, volume, or temperature, select options, or number min/max/step.")]
    private async Task<string> GetEntityState(
        [Description("Entity ID, e.g. 'light.kitchen', 'media_player.living_room', 'sensor.temperature'")] string entityId)
    {
        // Prefer the websocket's pushed state: it is the latest HA has broadcast and saves a
        // REST round trip. Fall back to GET /api/states when the socket is not connected.
        if (_ha is HomeAssistantService svc)
        {
            var cached = svc.GetCachedEntityState(entityId);
            if (!string.IsNullOrWhiteSpace(cached))
            {
                _trace.Record($"🔌 [ws] get_entity_state(entity=\"{entityId}\") served from socket cache");
                TraceResult(cached);
                return cached;
            }
        }

        _trace.Record($"🏠 get_entity_state(entity=\"{entityId}\") — REST GET /api/states");

        var state = await _ha.GetEntityStateAsync(entityId);
        TraceResult(state);
        return state;
    }

    /// <summary>
    /// Maintenance/privileged domains that must never be driven by a chat model.
    /// </summary>
    private static readonly HashSet<string> BlockedServiceDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "homeassistant", "hassio", "supervisor", "shell_command", "python_script",
        "system_log", "recorder", "backup", "persistent_notification"
    };

    [Description(
        "Call any HA service. Pass service_data as a JSON object. Use ListServices(domain) when " +
        "a domain has no convenience tool (fan, vacuum, lock, select, todo, remote, button). " +
        "Pass area_id (from the catalog) instead of entity_id to target a whole room. " +
        "Set return_response for services that return data (todo.get_items, weather.get_forecasts, " +
        "calendar.get_events). Ask first for locks, garage, alarms, unnamed scripts, or extreme climate. " +
        "ListEntities if entity_id is unknown.")]
    private async Task<string> CallService(
        [Description("Service domain, e.g. 'media_player', 'switch', 'climate', 'cover', 'scene', 'script', 'light'")] string domain,
        [Description("Service name, e.g. 'turn_on', 'turn_off', 'media_play', 'play_media', 'set_temperature', 'open_cover'")] string service,
        [Description("JSON object of service data, e.g. {\"entity_id\": \"media_player.living_room\"} or {\"entity_id\": \"media_player.avr\", \"volume_level\": 0.3}")] Dictionary<string, object?>? serviceData = null,
        [Description("Set true for services that return data, e.g. todo.get_items.")] bool returnResponse = false)
    {
        var payload = serviceData ?? new Dictionary<string, object?>();

        var serviceDomain = (domain ?? "").Trim();
        var serviceName = (service ?? "").Trim();
        _trace.Record($"🏠 call_service({serviceDomain}.{serviceName}{(returnResponse ? "?return_response" : "")}, data={Truncate(JsonSerializer.Serialize(payload), 120)})");

        if (BlockedServiceDomains.Contains(serviceDomain))
        {
            var refused = $"Refused: {serviceDomain}.{serviceName} is a maintenance action and is blocked for safety. " +
                          "Use the Home Assistant app for restarts, shell commands, or backups.";
            _trace.Record($"   🚫 {refused}");
            return refused;
        }

        // Restart/reset buttons reboot the physical device. Allow them only when the current
        // user message asked for it (or is a short yes after the model offered). The model
        // cannot authorize its own speculative restart.
        if (serviceDomain.Equals("button", StringComparison.OrdinalIgnoreCase)
            && serviceName.Equals("press", StringComparison.OrdinalIgnoreCase)
            && payload.TryGetValue("entity_id", out var rawEntity)
            && rawEntity?.ToString() is { } buttonEntity
            && IsRestartStyleButton(buttonEntity)
            && !UserAuthorizedDeviceRestart())
        {
            var gate = $"{buttonEntity} restarts or resets that device. Ask the user to confirm first; " +
                       "only press it when their message asks for a restart or answers yes.";
            _trace.Record($"   ⚠️ {gate}");
            return gate;
        }

        var payloadEntity = payload.TryGetValue("entity_id", out var pe) ? pe?.ToString() : null;
        var highRiskGate = HighRiskGate(
            serviceDomain, serviceName, payload, payloadEntity,
            coverIsGarage: serviceDomain.Equals("cover", StringComparison.OrdinalIgnoreCase) && IsGarageCover(payloadEntity));
        if (highRiskGate is not null)
            return highRiskGate;

        var result = await _ha.CallServiceAsync(serviceDomain, serviceName, payload, returnResponse);
        TraceResult(result);
        return result;
    }

    /// <summary>
    /// Shared gate for locks, alarms, garage covers, and extreme climate setpoints. Returns
    /// null when the action is allowed; otherwise a message asking the model to get the
    /// user's explicit request first. Ordinary requests from the user pass straight through.
    /// </summary>
    private string? HighRiskGate(
        string domain,
        string service,
        IReadOnlyDictionary<string, object?>? data,
        string? target,
        bool coverIsGarage = false)
    {
        var kind = HomeAssistantSafety.RiskFor(domain, service, coverIsGarage);
        double? requestedTemperature = null;

        if (kind == HaRiskKind.None
            && domain.Equals("climate", StringComparison.OrdinalIgnoreCase)
            && service.Equals("set_temperature", StringComparison.OrdinalIgnoreCase)
            && data is not null
            && TryGetNumber(data, "temperature", out var temp)
            && HomeAssistantSafety.IsExtremeClimate(temp, (_ha as HomeAssistantService)?.LastUnitSystem))
        {
            kind = HaRiskKind.ExtremeClimate;
            requestedTemperature = temp;
        }

        if (kind == HaRiskKind.None)
            return null;

        if (HomeAssistantSafety.UserAuthorized(kind, _convo.LastUserMessage, requestedTemperature))
            return null;

        var message = HomeAssistantSafety.GateMessage(kind, string.IsNullOrWhiteSpace(target) ? "that device" : target);
        _trace.Record($"⚠️ safety gate: {domain}.{service} needs the user's own request ({kind})");
        return message;
    }

    /// <summary>
    /// A garage door by name or by the cached <c>device_class</c> attribute. Blinds and shades
    /// are never gated.
    /// </summary>
    private bool IsGarageCover(string? entityId)
    {
        if (string.IsNullOrWhiteSpace(entityId))
            return false;
        if (entityId.Contains("garage", StringComparison.OrdinalIgnoreCase))
            return true;

        return string.Equals(
            (_ha as HomeAssistantService)?.GetCachedDeviceClass(entityId),
            "garage",
            StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryGetNumber(IReadOnlyDictionary<string, object?> data, string key, out double value)
    {
        value = 0;
        if (!data.TryGetValue(key, out var raw) || raw is null)
            return false;

        switch (raw)
        {
            case double d: value = d; return true;
            case float f: value = f; return true;
            case int i: value = i; return true;
            case long l: value = l; return true;
            case decimal m: value = (double)m; return true;
            case string s:
                return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
            case JsonElement el:
                if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out value))
                    return true;
                if (el.ValueKind == JsonValueKind.String &&
                    double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                    return true;
                return false;
            default:
                return false;
        }
    }

    private static bool IsRestartStyleButton(string entityId) =>
        entityId.Contains("restart", StringComparison.OrdinalIgnoreCase)
        || entityId.Contains("reboot", StringComparison.OrdinalIgnoreCase)
        || entityId.Contains("reset", StringComparison.OrdinalIgnoreCase)
        || entityId.Contains("factory", StringComparison.OrdinalIgnoreCase)
        || entityId.Contains("erase", StringComparison.OrdinalIgnoreCase);

    private static readonly Regex RestartRequest = new(
        @"\b(restart|reboot|reset|power\s?cycle)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AffirmativeReply = new(
        @"\b(yes|yeah|yep|sure|ok|okay|confirm(ed)?|go ahead|do it|please do|proceed)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// True when the current user turn asked for a restart, or answered the model's offer
    /// with a short yes. Uses the user's own text, so the model cannot self-authorize.
    /// </summary>
    private bool UserAuthorizedDeviceRestart()
    {
        var message = _convo.LastUserMessage;
        if (string.IsNullOrWhiteSpace(message))
            return false;

        if (RestartRequest.IsMatch(message))
            return true;

        var trimmed = message.Trim();
        return trimmed.Length <= 30 && AffirmativeReply.IsMatch(trimmed);
    }

    [Description(
        "HA Assist for area phrases like 'turn off the kitchen lights'. If it fails, ListEntities then the matching control tool or CallService. " +
        "Refuse harm to a person; confirm locks, garage, alarms, unnamed scripts.")]
    private async Task<string> ProcessConversation(
        [Description("Natural language command without the wake word, e.g. 'turn off the kitchen lights'")] string text,
        [Description("Optional conversation_id from a previous Assist response for multi-turn")] string? conversationId = null)
    {
        _trace.Record($"🏠 process_conversation(text=\"{Truncate(text, 80)}\")");
        var result = await _ha.ProcessConversationAsync(text, conversationId);
        TraceResult(result);
        return result;
    }

    private void TraceResult(string result)
    {
        var ok = IsSuccess(result);
        var preview = Truncate(result.Replace('\n', ' '), 400);
        _trace.Record($"   {(ok ? "✅" : "❌")} {preview}");
    }

    private static bool IsFailure(string? result) =>
        HomeAssistantResult.IsFailure(result);

    private static bool IsSuccess(string? result) => !IsFailure(result);

    private static string Truncate(string? text, int max)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= max)
            return text ?? "";
        return text[..max] + "…";
    }
}
