using App.Core.Auth;
using App.Core.Cloud;
using App.Core.Connectors;
using App.Core.Lemonade;
using App.Core.Memory;
using App.Core.ModelsDev;
using App.Core.Ollama;
using App.Core.SmartHome;
using App.Core.Storage;
using App.Core.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using System.Net.Http.Json;
using System.Text.Json;

namespace App.Client.Services;

/// <summary>
/// Browser localStorage implementation of <see cref="IKeyStore"/>.
/// Settings are stored under a per-user prefix so multi-account
/// use on the same browser does not share Ollama keys, MCP config, etc.
/// </summary>
public class WasmKeyStore : IKeyStore
{
    private const string CloudProvidersKey = "wasm-cloud-providers";
    private const string ModelProfilesKey = "wasm-model-profiles";
    private const string OllamaConfigKey = "wasm-ollama-config";
    private const string LemonadeConfigKey = "wasm-lemonade-config";
    private const string McpEnabledKey = "wasm-mcp-enabled-servers";
    private const string McpTokensKey = "wasm-mcp-tokens";
    private const string McpCustomConnectorsKey = "wasm-mcp-custom-connectors";
    private const string OAuthConnectorsKey = "wasm-oauth-connectors";
    private const string LastSelectedModelKey = "wasm-last-selected-model";
    private const string MaxOutputTokensKey = "wasm-max-output-tokens";
    private const string ToolRoutingKey = "wasm-tool-routing";
    private const string BuiltinToolsKey = "wasm-builtin-tools";
    private const string BuiltinToolsConfiguredKey = "wasm-builtin-tools-configured";
    private const string BuiltinToolPinsKey = "wasm-builtin-tool-pins";
    private const string WebSearchConfigKey = "wasm-web-search-config";
    private const string HelpModelsKey = "wasm-help-models";
    private const string SystemPromptKey = "wasm-system-prompt";
    private const string UserProfileKey = "wasm-user-profile";
    private const string UserMemoriesKey = "wasm-user-memories";
    private const string MemorySettingsKey = "wasm-memory-settings";
    private const string AssistantNameKey = "wasm-assistant-name";
    private const string HomeAssistantConfigKey = "wasm-home-assistant-config";
    private const string EncPrefix = "enc:";

    private readonly IJSRuntime _js;
    private readonly IAuthService _auth;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private bool _loaded;
    private string? _loadedPrefix;

    private List<CloudProviderConfig> _cloudProviders = new();
    private List<ModelProfile> _modelProfiles = new();
    private string? _activeModelProfileId;
    private string _lastSelectedModel = "";
    private int _maxOutputTokens = KeyStoreDefaults.DefaultMaxOutputTokens;
    private ToolRoutingMode _toolRoutingMode = ToolRoutingMode.Rules;
    private string? _toolRoutingModelId;
    private string? _helpAnswerModelId;
    private string? _helpEmbedModelId;
    private string? _systemPrompt;
    private bool _systemPromptCustomized;
    private UserProfileSettings _userProfile = new();
    private List<UserMemory> _userMemories = new();
    private MemorySettings _memorySettings = new();
    private OllamaConfig _ollamaConfig = new();
    private LemonadeConfig _lemonadeConfig = new();
    private HashSet<string> _disabledBuiltinTools = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _pinnedBuiltinTools = new(StringComparer.OrdinalIgnoreCase);
    private bool _builtinToolsConfigured;
    private WebSearchProviderKind _webSearchProvider = WebSearchDefaults.Provider;
    private string? _customSearchUrl;
    private string? _customSearchApiKey;
    private HashSet<string> _enabledMcpServers = new();
    private Dictionary<string, string> _mcpTokens = new();
    private List<CustomMcpConnector> _customMcpConnectors = new();
    private List<OAuthConnectorInstall> _oauthConnectors = new();
    private HomeAssistantConfig _homeAssistantConfig = new();

    public event Action? Changed;

    public WasmKeyStore(IJSRuntime js, IAuthService auth, IServiceScopeFactory scopeFactory)
    {
        _js = js;
        _auth = auth;
        _scopeFactory = scopeFactory;
        _auth.OnChanged += () => _ = ReloadAfterAuthChangeAsync();
    }

    /// <summary>
    /// Re-read the namespaced settings when the signed-in identity changes. Skipping the
    /// reload for the same user keeps callers from seeing a reset-to-defaults window.
    /// </summary>
    private async Task ReloadAfterAuthChangeAsync()
    {
        try
        {
            var prefix = StorageNamespace.GetPrefix(_auth);
            if (string.Equals(prefix, _loadedPrefix, StringComparison.Ordinal))
                return;

            await LoadAsync();
        }
        catch
        {
            // A later page load retries; never tear down the auth transition.
        }
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        await _loadGate.WaitAsync(ct);
        try
        {
            await LoadCoreAsync(ct);
        }
        finally
        {
            _loadGate.Release();
        }

        RaiseChanged();
    }

    /// <summary>Ticker/sync-safe load: no-op once the signed-in namespace is in memory.</summary>
    public async Task EnsureLoadedAsync(CancellationToken ct = default)
    {
        var prefix = StorageNamespace.GetPrefix(_auth);
        if (_loaded && string.Equals(prefix, _loadedPrefix, StringComparison.Ordinal))
            return;

        await LoadAsync(ct);
    }

    private async Task LoadCoreAsync(CancellationToken ct)
    {
        _loaded = false;
        ResetInMemoryState();

        var cloudJson = await GetItemAsync(CloudProvidersKey, ct);
        if (!string.IsNullOrEmpty(cloudJson))
        {
            var loaded = JsonSerializer.Deserialize<List<CloudProviderConfig>>(cloudJson);
            if (loaded != null)
                _cloudProviders = loaded;
        }

        var ollamaJson = await GetItemAsync(OllamaConfigKey, ct);
        if (!string.IsNullOrEmpty(ollamaJson))
        {
            var loaded = JsonSerializer.Deserialize<OllamaConfig>(ollamaJson);
            if (loaded != null)
                _ollamaConfig = MigrateOllamaConfig(loaded);
        }

        var lemonadeJson = await GetItemAsync(LemonadeConfigKey, ct);
        if (!string.IsNullOrEmpty(lemonadeJson))
        {
            var loaded = JsonSerializer.Deserialize<LemonadeConfig>(lemonadeJson);
            if (loaded != null)
                _lemonadeConfig = MigrateLemonadeConfig(loaded);
        }

        var builtinJson = await GetItemAsync(BuiltinToolsKey, ct);
        if (!string.IsNullOrEmpty(builtinJson))
        {
            var ids = JsonSerializer.Deserialize<List<string>>(builtinJson);
            if (ids != null)
                _disabledBuiltinTools = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
        }

        var configuredJson = await GetItemAsync(BuiltinToolsConfiguredKey, ct);
        _builtinToolsConfigured = configuredJson is "1" or "true" or "True";

        await LoadBuiltinToolPinsAsync(ct);

        var webSearchJson = await GetItemAsync(WebSearchConfigKey, ct);
        if (!string.IsNullOrEmpty(webSearchJson))
        {
            var loaded = JsonSerializer.Deserialize<WebSearchConfig>(webSearchJson);
            if (loaded != null)
            {
                _webSearchProvider = Enum.TryParse<WebSearchProviderKind>(loaded.Provider, true, out var provider)
                    ? provider
                    : WebSearchDefaults.Provider;
                _customSearchUrl = string.IsNullOrWhiteSpace(loaded.CustomSearchUrl)
                    ? null
                    : loaded.CustomSearchUrl.Trim();
                _customSearchApiKey = await DecryptSecretAsync(loaded.CustomSearchApiKey ?? "", ct);
            }
        }

        var mcpJson = await GetItemAsync(McpEnabledKey, ct);
        if (!string.IsNullOrEmpty(mcpJson))
        {
            var names = JsonSerializer.Deserialize<List<string>>(mcpJson);
            if (names != null)
                _enabledMcpServers = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        }

        var tokensJson = await GetItemAsync(McpTokensKey, ct);
        if (!string.IsNullOrEmpty(tokensJson))
        {
            var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(tokensJson);
            if (loaded != null)
                _mcpTokens = loaded;
        }

        var customsJson = await GetItemAsync(McpCustomConnectorsKey, ct);
        if (!string.IsNullOrEmpty(customsJson))
        {
            var loaded = JsonSerializer.Deserialize<List<CustomMcpConnector>>(customsJson);
            if (loaded != null)
                _customMcpConnectors = loaded;
        }

        var oauthJson = await GetItemAsync(OAuthConnectorsKey, ct);
        if (!string.IsNullOrEmpty(oauthJson))
            _oauthConnectors = await DeserializeOAuthConnectorsAsync(oauthJson, ct);

        _lastSelectedModel = await GetItemAsync(LastSelectedModelKey, ct) ?? "";

        var maxOutRaw = await GetItemAsync(MaxOutputTokensKey, ct);
        _maxOutputTokens = int.TryParse(maxOutRaw, out var parsedMaxOut)
            ? KeyStoreDefaults.ClampMaxOutputTokens(parsedMaxOut)
            : KeyStoreDefaults.DefaultMaxOutputTokens;

        var helpModelsJson = await GetItemAsync(HelpModelsKey, ct);
        if (!string.IsNullOrEmpty(helpModelsJson))
        {
            try
            {
                var hm = JsonSerializer.Deserialize<HelpModelsConfig>(helpModelsJson);
                if (hm != null)
                {
                    _helpAnswerModelId = string.IsNullOrWhiteSpace(hm.AnswerModelId) ? null : hm.AnswerModelId.Trim();
                    _helpEmbedModelId = string.IsNullOrWhiteSpace(hm.EmbedModelId) ? null : hm.EmbedModelId.Trim();
                }
            }
            catch { /* keep defaults */ }
        }

        var toolRoutingJson = await GetItemAsync(ToolRoutingKey, ct);
        if (!string.IsNullOrEmpty(toolRoutingJson))
        {
            try
            {
                var tr = JsonSerializer.Deserialize<ToolRoutingConfig>(toolRoutingJson);
                if (tr != null)
                {
                    _toolRoutingMode = Enum.IsDefined(typeof(ToolRoutingMode), tr.Mode)
                        ? (ToolRoutingMode)tr.Mode
                        : ToolRoutingMode.Rules;
                    _toolRoutingModelId = string.IsNullOrWhiteSpace(tr.ModelId) ? null : tr.ModelId.Trim();
                }
            }
            catch { /* keep defaults */ }
        }

        var systemPromptJson = await GetItemAsync(SystemPromptKey, ct);
        var migrated = KeyStoreDefaults.MigrateStoredSystemPrompt(systemPromptJson);
        _systemPrompt = migrated;
        _systemPromptCustomized = !string.IsNullOrEmpty(migrated);
        if (systemPromptJson != null && migrated is null)
            await RemoveItemAsync(SystemPromptKey, ct);
        else if (migrated != null && migrated != systemPromptJson)
            await SetItemAsync(SystemPromptKey, migrated, ct);

        var profileJson = await GetItemAsync(UserProfileKey, ct);
        if (!string.IsNullOrEmpty(profileJson))
        {
            var loaded = JsonSerializer.Deserialize<UserProfileSettings>(profileJson);
            if (loaded != null)
                _userProfile = loaded;
        }

        var memoriesJson = await GetItemAsync(UserMemoriesKey, ct);
        if (!string.IsNullOrEmpty(memoriesJson))
        {
            var loaded = JsonSerializer.Deserialize<List<UserMemory>>(memoriesJson);
            if (loaded != null)
                _userMemories = loaded;
        }

        var memorySettingsJson = await GetItemAsync(MemorySettingsKey, ct);
        if (!string.IsNullOrEmpty(memorySettingsJson))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<MemorySettings>(memorySettingsJson);
                if (loaded != null) _memorySettings = loaded;
            }
            catch { /* keep defaults */ }
        }

        var profilesJson = await GetItemAsync(ModelProfilesKey, ct);
        if (!string.IsNullOrEmpty(profilesJson))
        {
            try
            {
                var bag = JsonSerializer.Deserialize<ModelProfilesBag>(profilesJson);
                if (bag?.Profiles != null)
                {
                    _modelProfiles = bag.Profiles;
                    _activeModelProfileId = bag.ActiveId;
                }
            }
            catch { /* keep empty */ }
        }

        var hadProfiles = !string.IsNullOrEmpty(profilesJson);
        SeedModelProfilesIfEmpty();
        if (_modelProfiles.Count > 0 && string.IsNullOrWhiteSpace(_activeModelProfileId))
            _activeModelProfileId = _modelProfiles[0].Id;
        if (!hadProfiles && _modelProfiles.Count > 0)
            await SaveModelProfilesAsync(ct);

        var haJson = await GetItemAsync(HomeAssistantConfigKey, ct);
        if (!string.IsNullOrEmpty(haJson))
        {
            var loaded = JsonSerializer.Deserialize<HomeAssistantConfig>(haJson);
            if (loaded != null)
                _homeAssistantConfig = loaded;
        }

        var storedName = await GetItemAsync(AssistantNameKey, ct);
        if (!string.IsNullOrWhiteSpace(storedName))
            _userProfile.AssistantName = storedName.Trim();

        await MigrateAssistantNameFromHomeAssistantAsync(ct);
        _loadedPrefix = StorageNamespace.GetPrefix(_auth);
        _loaded = true;
    }

    public bool IsLoaded => _loaded;

    private void ResetInMemoryState()
    {
        _cloudProviders = new();
        _modelProfiles = new();
        _activeModelProfileId = null;
        _lastSelectedModel = "";
        _maxOutputTokens = KeyStoreDefaults.DefaultMaxOutputTokens;
        _helpAnswerModelId = null;
        _helpEmbedModelId = null;
        _systemPrompt = null;
        _systemPromptCustomized = false;
        _userProfile = new();
        _userMemories = new();
        _memorySettings = new();
        _ollamaConfig = new();
        _lemonadeConfig = new();
        _disabledBuiltinTools = new(StringComparer.OrdinalIgnoreCase);
        _pinnedBuiltinTools = new(StringComparer.OrdinalIgnoreCase);
        _builtinToolsConfigured = false;
        _webSearchProvider = WebSearchDefaults.Provider;
        _customSearchUrl = null;
        _customSearchApiKey = null;
        _enabledMcpServers = new();
        _mcpTokens = new();
        _customMcpConnectors = new();
        _oauthConnectors = new();
        _homeAssistantConfig = new();
    }

    private string Prefixed(string baseKey) => StorageNamespace.PrefixedKey(_auth, baseKey);

    /// <summary>
    /// Read namespaced key; if missing, seed once from legacy unprefixed key so existing
    /// single-user installs keep settings after multi-user isolation is enabled.
    /// </summary>
    private async Task<string?> GetItemAsync(string baseKey, CancellationToken ct = default)
    {
        var nk = Prefixed(baseKey);
        var value = await _js.InvokeAsync<string?>("localStorage.getItem", ct, nk);
        if (value != null)
            return value;

        var legacy = await _js.InvokeAsync<string?>("localStorage.getItem", ct, baseKey);
        if (legacy != null)
        {
            await _js.InvokeVoidAsync("localStorage.setItem", ct, nk, legacy);
            return legacy;
        }

        return null;
    }

    private Task SetItemAsync(string baseKey, string value, CancellationToken ct = default) =>
        _js.InvokeVoidAsync("localStorage.setItem", ct, Prefixed(baseKey), value).AsTask();

    private Task RemoveItemAsync(string baseKey, CancellationToken ct = default) =>
        _js.InvokeVoidAsync("localStorage.removeItem", ct, Prefixed(baseKey)).AsTask();

    /// <summary>
    /// The setup wizard can save local-AI settings before sign-in. Copy those two blobs into
    /// the user namespace once so a custom server URL survives the first sign-in.
    /// </summary>
    public async Task AdoptGuestLocalAiConfigAsync(CancellationToken ct = default)
    {
        await AdoptGuestItemAsync(LemonadeConfigKey, ct);
        await AdoptGuestItemAsync(OllamaConfigKey, ct);
    }

    private async Task AdoptGuestItemAsync(string baseKey, CancellationToken ct)
    {
        var userKey = Prefixed(baseKey);
        var existing = await _js.InvokeAsync<string?>("localStorage.getItem", ct, userKey);
        if (!string.IsNullOrWhiteSpace(existing))
            return;

        var guest = await _js.InvokeAsync<string?>(
            "localStorage.getItem", ct, StorageNamespace.GuestPrefix + baseKey);
        if (string.IsNullOrWhiteSpace(guest))
            return;

        await _js.InvokeVoidAsync("localStorage.setItem", ct, userKey, guest);
    }

    public string LastSelectedModel => _lastSelectedModel;
    public bool HasCustomInstructions => _systemPromptCustomized;

    public string GetCustomInstructions() =>
        _systemPromptCustomized ? (_systemPrompt ?? "") : "";

    public async Task SetCustomInstructionsAsync(string text, CancellationToken ct = default)
    {
        var clamped = KeyStoreDefaults.ClampCustomInstructions(text);
        if (string.IsNullOrEmpty(clamped))
        {
            await ResetCustomInstructionsAsync(ct);
            return;
        }

        _systemPrompt = clamped;
        _systemPromptCustomized = true;
        await SetItemAsync(SystemPromptKey, _systemPrompt, ct);
    }

    public async Task ResetCustomInstructionsAsync(CancellationToken ct = default)
    {
        _systemPrompt = null;
        _systemPromptCustomized = false;
        await RemoveItemAsync(SystemPromptKey, ct);
    }

    public UserProfileSettings GetUserProfile() => _userProfile.Clone();

    public async Task SetUserProfileAsync(UserProfileSettings profile, CancellationToken ct = default)
    {
        var name = (profile.AssistantName ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name))
            name = (_userProfile.AssistantName ?? "").Trim();

        _userProfile = new UserProfileSettings
        {
            CustomizationEnabled = profile.CustomizationEnabled,
            PreferredName = (profile.PreferredName ?? "").Trim(),
            Occupation = (profile.Occupation ?? "").Trim(),
            AssistantName = name,
            VoiceFollowUpWithoutWake = profile.VoiceFollowUpWithoutWake,
            NotesSttModelId = string.IsNullOrWhiteSpace(profile.NotesSttModelId) ? null : profile.NotesSttModelId.Trim()
        };
        var json = JsonSerializer.Serialize(_userProfile);
        await SetItemAsync(UserProfileKey, json, ct);
        await PersistAssistantNameKeyAsync(name, ct);
    }

    public IReadOnlyList<UserMemory> GetMemories() =>
        _userMemories.OrderByDescending(m => m.CreatedAtUtc).ToList();

    public MemorySettings GetMemorySettings() => _memorySettings.Clone();

    public async Task SetMemorySettingsAsync(MemorySettings settings, CancellationToken ct = default)
    {
        _memorySettings = (settings ?? new MemorySettings()).Clone();
        await SetItemAsync(MemorySettingsKey, JsonSerializer.Serialize(_memorySettings), ct);
    }

    public async Task<UserMemory> AddMemoryAsync(string text, CancellationToken ct = default)
    {
        var trimmed = (text ?? "").Trim();
        if (string.IsNullOrEmpty(trimmed))
            throw new ArgumentException("Memory text is required.");

        var memory = new UserMemory(Guid.NewGuid().ToString("N"), trimmed, DateTime.UtcNow);
        _userMemories.Add(memory);
        await SaveMemoriesAsync(ct);
        return memory;
    }

    public async Task UpdateMemoryAsync(string id, string text, CancellationToken ct = default)
    {
        var trimmed = (text ?? "").Trim();
        if (string.IsNullOrEmpty(trimmed))
            throw new ArgumentException("Memory text is required.");

        var index = _userMemories.FindIndex(m => m.Id == id);
        if (index < 0)
            throw new InvalidOperationException("Memory not found.");

        _userMemories[index] = _userMemories[index].WithText(trimmed);
        await SaveMemoriesAsync(ct);
    }

    public async Task RemoveMemoryAsync(string id, CancellationToken ct = default)
    {
        _userMemories.RemoveAll(m => m.Id == id);
        await SaveMemoriesAsync(ct);
    }

    public async Task ClearMemoriesAsync(CancellationToken ct = default)
    {
        _userMemories.Clear();
        await SaveMemoriesAsync(ct);
    }

    private async Task SaveMemoriesAsync(CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(_userMemories);
        await SetItemAsync(UserMemoriesKey, json, ct);
    }

    public string BuildUserContextForPrompt()
    {
        var parts = new List<string>();

        if (_userProfile.CustomizationEnabled)
        {
            var aboutLines = new List<string>();
            if (!string.IsNullOrWhiteSpace(_userProfile.PreferredName))
                aboutLines.Add($"- Call the user: {_userProfile.PreferredName.Trim()}");
            if (!string.IsNullOrWhiteSpace(_userProfile.Occupation))
                aboutLines.Add($"- They do: {_userProfile.Occupation.Trim()}");

            if (aboutLines.Count > 0)
            {
                parts.Add("**About the user:**");
                parts.AddRange(aboutLines);
            }
        }

        return string.Join("\n", parts).Trim();
    }

    public async Task SetLastSelectedModelAsync(string modelId, CancellationToken ct = default)
    {
        _lastSelectedModel = (modelId ?? "").Trim();
        if (string.IsNullOrEmpty(_lastSelectedModel))
            await RemoveItemAsync(LastSelectedModelKey, ct);
        else
            await SetItemAsync(LastSelectedModelKey, _lastSelectedModel, ct);
    }

    public int MaxOutputTokens => _maxOutputTokens;

    public async Task SetMaxOutputTokensAsync(int value, CancellationToken ct = default)
    {
        _maxOutputTokens = KeyStoreDefaults.ClampMaxOutputTokens(value);
        await SetItemAsync(MaxOutputTokensKey, _maxOutputTokens.ToString(), ct);
    }

    public ToolRoutingMode ToolRoutingMode => _toolRoutingMode;
    public string? ToolRoutingModelId => _toolRoutingModelId;

    public async Task SetToolRoutingAsync(ToolRoutingMode mode, string? modelId, CancellationToken ct = default)
    {
        _toolRoutingMode = mode;
        _toolRoutingModelId = string.IsNullOrWhiteSpace(modelId) ? null : modelId.Trim();
        var json = JsonSerializer.Serialize(new ToolRoutingConfig
        {
            Mode = (int)_toolRoutingMode,
            ModelId = _toolRoutingModelId
        });
        await SetItemAsync(ToolRoutingKey, json, ct);
    }

    private sealed class ToolRoutingConfig
    {
        public int Mode { get; set; }
        public string? ModelId { get; set; }
    }

    public IReadOnlySet<string> DisabledBuiltinToolIds => _disabledBuiltinTools;
    public IReadOnlySet<string> PinnedBuiltinToolIds => _pinnedBuiltinTools;
    public bool BuiltinToolsConfigured => _builtinToolsConfigured;

    public bool IsBuiltinToolEnabled(string id) =>
        !string.IsNullOrWhiteSpace(id) && !_disabledBuiltinTools.Contains(id);

    public ToolExposure GetBuiltinToolExposure(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || _disabledBuiltinTools.Contains(id))
            return ToolExposure.Off;
        return _pinnedBuiltinTools.Contains(id) ? ToolExposure.Always : ToolExposure.Auto;
    }

    public async Task SetBuiltinToolExposureAsync(string id, ToolExposure exposure, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id)) return;

        _disabledBuiltinTools.Remove(id);
        _pinnedBuiltinTools.Remove(id);

        if (exposure == ToolExposure.Off)
            _disabledBuiltinTools.Add(id);
        else if (exposure == ToolExposure.Always)
            _pinnedBuiltinTools.Add(id);

        _builtinToolsConfigured = true;
        await SaveBuiltinToolsAsync(ct);
    }

    public async Task SetBuiltinToolEnabledAsync(string id, bool enabled, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id)) return;

        if (enabled)
        {
            _disabledBuiltinTools.Remove(id);
        }
        else
        {
            _disabledBuiltinTools.Add(id);
            _pinnedBuiltinTools.Remove(id);
        }

        _builtinToolsConfigured = true;
        await SaveBuiltinToolsAsync(ct);
    }

    public async Task SetDisabledBuiltinToolIdsAsync(IEnumerable<string> ids, CancellationToken ct = default)
    {
        _disabledBuiltinTools = new HashSet<string>(
            ids.Where(id => !string.IsNullOrWhiteSpace(id)), StringComparer.OrdinalIgnoreCase);
        _pinnedBuiltinTools.ExceptWith(_disabledBuiltinTools);
        _builtinToolsConfigured = true;
        await SaveBuiltinToolsAsync(ct);
    }

    public async Task SetBuiltinToolsConfiguredAsync(bool configured, CancellationToken ct = default)
    {
        _builtinToolsConfigured = configured;
        await SetItemAsync(BuiltinToolsConfiguredKey, configured ? "1" : "0", ct);
    }

    public async Task SetBuiltinToolsDeviceDefaultAsync(bool useHomeAssistant, CancellationToken ct = default)
    {
        var disabled = new List<string>(_disabledBuiltinTools);
        disabled.RemoveAll(id => id.Equals(BuiltinToolCatalog.HomeAssistant, StringComparison.OrdinalIgnoreCase));
        if (!useHomeAssistant)
            disabled.Add(BuiltinToolCatalog.HomeAssistant);

        var json = JsonSerializer.Serialize(disabled
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToList());

        _disabledBuiltinTools = new HashSet<string>(disabled, StringComparer.OrdinalIgnoreCase);
        _builtinToolsConfigured = true;

        if (_auth.IsAuthenticated)
        {
            await SetItemAsync(BuiltinToolsKey, json, ct);
            await SetItemAsync(BuiltinToolsConfiguredKey, "1", ct);
            return;
        }

        // Signed out (first-run wizard): write both the guest key (for in-session
        // reloads) and the unprefixed device default (inherited by the first sign-in).
        await SetItemAsync(BuiltinToolsKey, json, ct);
        await SetItemAsync(BuiltinToolsConfiguredKey, "1", ct);
        await _js.InvokeVoidAsync("localStorage.setItem", ct, BuiltinToolsKey, json);
        await _js.InvokeVoidAsync("localStorage.setItem", ct, BuiltinToolsConfiguredKey, "1");
    }

    private async Task SaveBuiltinToolsAsync(CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(_disabledBuiltinTools
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToList());
        await SetItemAsync(BuiltinToolsKey, json, ct);
        await SetItemAsync(BuiltinToolsConfiguredKey, _builtinToolsConfigured ? "1" : "0", ct);
        await SetItemAsync(BuiltinToolPinsKey, JsonSerializer.Serialize(_pinnedBuiltinTools
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToList()), ct);
    }

    /// <summary>
    /// Pins are device-local (not part of tools sync). First load seeds the Tier 0
    /// defaults and persists them, so an empty list later means "user cleared it".
    /// </summary>
    private async Task LoadBuiltinToolPinsAsync(CancellationToken ct)
    {
        var pinsJson = await GetItemAsync(BuiltinToolPinsKey, ct);
        if (pinsJson is null)
        {
            _pinnedBuiltinTools = new HashSet<string>(
                ToolExposureDefaults.AlwaysPinned, StringComparer.OrdinalIgnoreCase);
            await SetItemAsync(BuiltinToolPinsKey, JsonSerializer.Serialize(_pinnedBuiltinTools
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToList()), ct);
            return;
        }

        try
        {
            var ids = JsonSerializer.Deserialize<List<string>>(pinsJson);
            _pinnedBuiltinTools = new HashSet<string>(
                (ids ?? []).Where(id => !string.IsNullOrWhiteSpace(id)),
                StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            _pinnedBuiltinTools = new(StringComparer.OrdinalIgnoreCase);
        }
    }

    public WebSearchProviderKind WebSearchProvider => _webSearchProvider;

    public string? CustomSearchUrl =>
        string.IsNullOrWhiteSpace(_customSearchUrl) ? null : _customSearchUrl.Trim();

    public string? CustomSearchApiKey =>
        string.IsNullOrWhiteSpace(_customSearchApiKey) ? null : _customSearchApiKey.Trim();

    public async Task SetWebSearchProviderAsync(WebSearchProviderKind provider, CancellationToken ct = default)
    {
        _webSearchProvider = provider;
        await SaveWebSearchConfigAsync(ct);
    }

    public async Task SetCustomSearchAsync(string? url, string? apiKey, CancellationToken ct = default)
    {
        _customSearchUrl = string.IsNullOrWhiteSpace(url) ? null : url.Trim();
        _customSearchApiKey = CleanSecret(apiKey);
        await SaveWebSearchConfigAsync(ct);
    }

    private static string? CleanSecret(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        // Password managers sometimes include surrounding quotes; keys never do.
        var cleaned = value.Trim().Trim('"', '\'');
        return string.IsNullOrWhiteSpace(cleaned) ? null : cleaned;
    }

    private async Task SaveWebSearchConfigAsync(CancellationToken ct)
    {
        var dto = new WebSearchConfig
        {
            Provider = _webSearchProvider.ToString(),
            CustomSearchUrl = _customSearchUrl,
            CustomSearchApiKey = await EncryptSecretAsync(_customSearchApiKey ?? "", ct)
        };
        await SetItemAsync(WebSearchConfigKey, JsonSerializer.Serialize(dto), ct);
    }

    public string? HelpAnswerModelId => _helpAnswerModelId;
    public string? HelpEmbedModelId => _helpEmbedModelId;

    public async Task SetHelpModelsAsync(string? answerModelId, string? embedModelId, CancellationToken ct = default)
    {
        _helpAnswerModelId = string.IsNullOrWhiteSpace(answerModelId) ? null : answerModelId.Trim();
        _helpEmbedModelId = string.IsNullOrWhiteSpace(embedModelId) ? null : embedModelId.Trim();
        var json = JsonSerializer.Serialize(new HelpModelsConfig
        {
            AnswerModelId = _helpAnswerModelId,
            EmbedModelId = _helpEmbedModelId
        });
        await SetItemAsync(HelpModelsKey, json, ct);
    }

    private sealed class HelpModelsConfig
    {
        public string? AnswerModelId { get; set; }
        public string? EmbedModelId { get; set; }
    }

    public IReadOnlyList<ModelProfile> ModelProfiles =>
        _modelProfiles.Select(p => p.Clone()).ToList();

    public string? ActiveModelProfileId => _activeModelProfileId;

    public ModelProfile? GetModelProfile(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;
        return _modelProfiles.FirstOrDefault(p =>
            string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))?.Clone();
    }

    public async Task UpsertModelProfileAsync(ModelProfile profile, CancellationToken ct = default)
    {
        if (profile == null || string.IsNullOrWhiteSpace(profile.Id))
            return;
        var clone = profile.Clone();
        var idx = _modelProfiles.FindIndex(p =>
            string.Equals(p.Id, clone.Id, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
            _modelProfiles[idx] = clone;
        else
            _modelProfiles.Add(clone);
        if (string.IsNullOrWhiteSpace(_activeModelProfileId))
            _activeModelProfileId = clone.Id;
        await SaveModelProfilesAsync(ct);
    }

    public async Task RemoveModelProfileAsync(string id, CancellationToken ct = default)
    {
        _modelProfiles.RemoveAll(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
        if (string.Equals(_activeModelProfileId, id, StringComparison.OrdinalIgnoreCase))
            _activeModelProfileId = _modelProfiles.FirstOrDefault()?.Id;
        await SaveModelProfilesAsync(ct);
    }

    public async Task SetActiveModelProfileIdAsync(string? id, CancellationToken ct = default)
    {
        _activeModelProfileId = string.IsNullOrWhiteSpace(id) ? null : id.Trim();
        await SaveModelProfilesAsync(ct);
    }

    public async Task ReplaceModelProfilesAsync(
        IEnumerable<ModelProfile> profiles, string? activeId, CancellationToken ct = default)
    {
        _modelProfiles = (profiles ?? Array.Empty<ModelProfile>())
            .Where(p => p != null && !string.IsNullOrWhiteSpace(p.Id))
            .Select(p => p.Clone())
            .ToList();
        _activeModelProfileId = string.IsNullOrWhiteSpace(activeId)
            ? _modelProfiles.FirstOrDefault()?.Id
            : activeId.Trim();
        await SaveModelProfilesAsync(ct);
    }

    private async Task SaveModelProfilesAsync(CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(new ModelProfilesBag
        {
            ActiveId = _activeModelProfileId,
            Profiles = _modelProfiles
        });
        await SetItemAsync(ModelProfilesKey, json, ct);
    }

    private void SeedModelProfilesIfEmpty()
    {
        if (_modelProfiles.Count > 0)
            return;

        var lemChat = GetLemonadeModelSettingsMap().Values
            .FirstOrDefault(m => m.IsChatEligible);
        if (lemChat != null
            || !string.IsNullOrWhiteSpace(_lemonadeConfig.DefaultImageModel)
            || !string.IsNullOrWhiteSpace(_lemonadeConfig.DefaultTtsModel))
        {
            _modelProfiles.Add(new ModelProfile
            {
                Id = "lemonade",
                Name = "Lemonade",
                ChatModelId = lemChat != null ? "lemonade/" + lemChat.Name : null,
                ImageModelId = QualifyLemonade(_lemonadeConfig.DefaultImageModel),
                EditModelId = QualifyLemonade(_lemonadeConfig.DefaultEditModel),
                TtsModelId = QualifyLemonade(_lemonadeConfig.DefaultTtsModel),
                SttModelId = QualifyLemonade(_lemonadeConfig.DefaultSttModel),
                Voice = _lemonadeConfig.DefaultVoice
            });
        }

        foreach (var cp in _cloudProviders)
        {
            var chat = cp.Models.FirstOrDefault(m => m.IsChatEligible && m.IsAdded);
            var image = cp.DefaultImageModel ?? cp.Models.FirstOrDefault(m => (m.IsImage || m.IsEdit) && m.IsAdded)?.Name
                        ?? cp.Models.FirstOrDefault(m => m.IsAdded && m.Name.Contains("imagine", StringComparison.OrdinalIgnoreCase))?.Name;
            _modelProfiles.Add(new ModelProfile
            {
                Id = "cloud-" + cp.Id,
                Name = string.IsNullOrWhiteSpace(cp.DisplayName) ? cp.Id : cp.DisplayName,
                ChatModelId = chat != null ? CloudModelId.Format(cp.Id, chat.Name) : null,
                ImageModelId = image != null ? CloudModelId.Format(cp.Id, image) : null,
                EditModelId = cp.DefaultEditModel != null
                    ? CloudModelId.Format(cp.Id, cp.DefaultEditModel)
                    : null,
                TtsModelId = cp.HasXaiTts || cp.HasOpenAiAudio ? "cloud/" + cp.Id : null,
                SttModelId = cp.HasXaiStt || cp.HasOpenAiAudio ? "cloud/" + cp.Id : null,
                Voice = cp.DefaultVoice
            });
        }
    }

    private static string? QualifyLemonade(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : "lemonade/" + name.Trim();

    private sealed class ModelProfilesBag
    {
        public string? ActiveId { get; set; }
        public List<ModelProfile> Profiles { get; set; } = new();
    }

    public IReadOnlyList<CloudProviderConfig> CloudProviders =>
        _cloudProviders.Select(p => p.Clone()).ToList();

    public CloudProviderConfig? GetCloudProvider(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;
        var match = _cloudProviders.FirstOrDefault(p =>
            string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
        return match?.Clone();
    }

    public async Task UpsertCloudProviderAsync(CloudProviderConfig provider, CancellationToken ct = default)
    {
        if (provider == null || string.IsNullOrWhiteSpace(provider.Id))
            return;

        provider.BaseUrl = CloudModelCatalogResolver.NormalizeBaseUrl(provider.BaseUrl);
        var idx = _cloudProviders.FindIndex(p =>
            string.Equals(p.Id, provider.Id, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
            _cloudProviders[idx] = provider.Clone();
        else
            _cloudProviders.Add(provider.Clone());

        await SaveCloudProvidersAsync(ct);
    }

    public async Task RemoveCloudProviderAsync(string id, CancellationToken ct = default)
    {
        _cloudProviders.RemoveAll(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
        await SaveCloudProvidersAsync(ct);
    }

    public async Task ReplaceCloudProvidersAsync(IEnumerable<CloudProviderConfig> providers, CancellationToken ct = default)
    {
        _cloudProviders = (providers ?? Array.Empty<CloudProviderConfig>())
            .Where(p => p != null && !string.IsNullOrWhiteSpace(p.Id))
            .Select(p =>
            {
                var clone = p.Clone();
                clone.BaseUrl = CloudModelCatalogResolver.NormalizeBaseUrl(clone.BaseUrl);
                return clone;
            })
            .ToList();
        await SaveCloudProvidersAsync(ct);
    }

    public async Task SaveCloudModelSettingsAsync(string providerId, CloudModelSettings settings, CancellationToken ct = default)
    {
        var provider = FindCloudProvider(providerId);
        if (provider == null || string.IsNullOrWhiteSpace(settings.Name))
            return;

        settings.Name = settings.Name.Trim();
        settings.Label = string.IsNullOrWhiteSpace(settings.Label) ? settings.Name : settings.Label.Trim();

        var idx = provider.Models.FindIndex(m =>
            string.Equals(m.Name, settings.Name, StringComparison.OrdinalIgnoreCase));
        var previous = idx >= 0 ? provider.Models[idx] : null;

        if (previous == null)
        {
            settings.UserOverrideChat = true;
            settings.UserOverrideTools = true;
            settings.UserOverrideVision = true;
            settings.UserOverrideContext = true;
            settings.UserOverrideImage = true;
            settings.UserOverrideEdit = true;
            settings.UserOverrideVideo = true;
            settings.UserOverrideTts = true;
            settings.UserOverrideStt = true;
        }
        else
        {
            // Only pin fields the user actually changed so metadata refresh keeps working.
            settings.UserOverrideChat = previous.UserOverrideChat || settings.SupportsChat != previous.SupportsChat;
            settings.UserOverrideTools = previous.UserOverrideTools || settings.SupportsTools != previous.SupportsTools;
            settings.UserOverrideVision = previous.UserOverrideVision || settings.SupportsVision != previous.SupportsVision;
            settings.UserOverrideContext = previous.UserOverrideContext || settings.ContextSize != previous.ContextSize;
            settings.UserOverrideImage = previous.UserOverrideImage || settings.IsImage != previous.IsImage;
            settings.UserOverrideEdit = previous.UserOverrideEdit || settings.IsEdit != previous.IsEdit;
            settings.UserOverrideVideo = previous.UserOverrideVideo || settings.IsVideo != previous.IsVideo;
            settings.UserOverrideTts = previous.UserOverrideTts || settings.IsTts != previous.IsTts;
            settings.UserOverrideStt = previous.UserOverrideStt || settings.IsTranscription != previous.IsTranscription;
        }

        if (idx >= 0)
            provider.Models[idx] = settings.Clone();
        else
            provider.Models.Add(settings.Clone());

        await SaveCloudProvidersAsync(ct);
    }

    public async Task SetCloudModelAddedAsync(string providerId, string modelName, bool added, CancellationToken ct = default)
    {
        var provider = FindCloudProvider(providerId);
        var model = provider?.Models.FirstOrDefault(m =>
            string.Equals(m.Name, modelName, StringComparison.OrdinalIgnoreCase));
        if (model == null || model.IsAdded == added)
            return;

        model.IsAdded = added;
        await SaveCloudProvidersAsync(ct);
    }

    public async Task SetCloudModalityDefaultsAsync(
        string providerId,
        string? imageModel = null,
        string? editModel = null,
        string? ttsModel = null,
        string? sttModel = null,
        string? voice = null,
        CancellationToken ct = default)
    {
        var provider = FindCloudProvider(providerId);
        if (provider == null)
            return;

        provider.DefaultImageModel = string.IsNullOrWhiteSpace(imageModel) ? null : imageModel.Trim();
        provider.DefaultEditModel = string.IsNullOrWhiteSpace(editModel) ? null : editModel.Trim();
        provider.DefaultTtsModel = string.IsNullOrWhiteSpace(ttsModel) ? null : ttsModel.Trim();
        provider.DefaultSttModel = string.IsNullOrWhiteSpace(sttModel) ? null : sttModel.Trim();
        provider.DefaultVoice = string.IsNullOrWhiteSpace(voice) ? null : voice.Trim();
        await SaveCloudProvidersAsync(ct);
    }

    public async Task RefreshCloudProviderModelsAsync(string providerId, HttpClient http, CancellationToken ct = default, bool syncMetadata = false)
    {
        var provider = FindCloudProvider(providerId);
        if (provider == null)
            throw new InvalidOperationException($"Unknown cloud provider '{providerId}'.");

        var (catalogProvider, catalogModels, catalogAliases) = await ModelsDevCatalogClient.GetCloudEnrichmentAsync(
            http, provider.ModelsDevProviderId, provider.DisplayName, provider.BaseUrl, ct);

        if (catalogProvider != null)
        {
            provider.ModelsDevProviderId = catalogProvider.Id;
            provider.LogoUrl = "https://models.dev/logos/" + catalogProvider.Id + ".svg";
            provider.DocUrl = catalogProvider.Doc;
            provider.CatalogUpdatedAt = DateTime.UtcNow;
        }

        var discovered = await CloudModelCatalogResolver.DiscoverAsync(
            http, provider.BaseUrl, provider.ApiKey, provider.Models,
            catalogProvider, catalogModels, catalogAliases, syncMetadata, ct);

        provider.Models = discovered.Models.Select(m => m.Clone()).ToList();
        provider.Voices = discovered.Voices.ToList();
        provider.HasOpenAiAudio = discovered.HasOpenAiAudio;
        provider.HasXaiTts = discovered.HasXaiTts;
        provider.HasXaiStt = discovered.HasXaiStt;
        provider.HasXaiImageApi = discovered.HasXaiImageApi;
        provider.DefaultImageModel = CloudModelCatalogResolver.PickDefault(
            provider.DefaultImageModel, provider.Models, m => m.IsImage);
        provider.DefaultEditModel = CloudModelCatalogResolver.PickDefault(
            provider.DefaultEditModel, provider.Models, m => m.IsEdit);
        provider.DefaultTtsModel = CloudModelCatalogResolver.PickDefault(
            provider.DefaultTtsModel, provider.Models, m => m.IsTts);
        provider.DefaultSttModel = CloudModelCatalogResolver.PickDefault(
            provider.DefaultSttModel, provider.Models, m => m.IsTranscription);
        if (string.IsNullOrWhiteSpace(provider.DefaultVoice) && provider.Voices.Count > 0)
            provider.DefaultVoice = provider.Voices[0].VoiceId;

        await SaveCloudProvidersAsync(ct);
    }

    private CloudProviderConfig? FindCloudProvider(string id) =>
        string.IsNullOrWhiteSpace(id)
            ? null
            : _cloudProviders.FirstOrDefault(p =>
                string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    private async Task SaveCloudProvidersAsync(CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(_cloudProviders);
        await SetItemAsync(CloudProvidersKey, json, ct);
    }

    public string OllamaBaseUrl => _ollamaConfig.BaseUrl ?? "http://localhost:11434";
    public string OllamaChatEndpoint => OllamaBaseUrl.TrimEnd('/') + "/v1/chat/completions";

    public List<string> OllamaModels =>
        GetModelSettingsMap().Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();

    public IReadOnlyList<OllamaModelSettings> OllamaModelSettingsList =>
        GetModelSettingsMap().Values
            .OrderBy(m => m.Label, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public OllamaModelSettings? GetOllamaModelSettings(string modelName)
    {
        if (string.IsNullOrWhiteSpace(modelName))
            return null;

        return GetModelSettingsMap().TryGetValue(modelName.Trim(), out var settings)
            ? settings.Clone()
            : null;
    }

    public string? GetVisionProxyModelName() =>
        ModelProfileId.ResolveVisionProxyModelId(this);

    public OllamaModelSettings GetOrCreateOllamaModelSettings(string modelName)
    {
        modelName = modelName.Trim();
        var map = GetModelSettingsMap();
        if (map.TryGetValue(modelName, out var existing))
            return existing.Clone();

        return OllamaCapabilitiesResolver.CreateDefaultSettings(modelName);
    }

    public async Task SetOllamaBaseUrlAsync(string baseUrl, CancellationToken ct = default)
    {
        _ollamaConfig = _ollamaConfig with { BaseUrl = baseUrl.Trim() };
        await SaveOllamaConfigAsync(ct);
    }

    public async Task SetOllamaModelsAsync(List<string> models, CancellationToken ct = default)
    {
        var map = GetModelSettingsMap();
        var distinct = models.Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var next = new Dictionary<string, OllamaModelSettings>(StringComparer.OrdinalIgnoreCase);

        foreach (var name in distinct)
        {
            if (map.TryGetValue(name, out var existing))
                next[name] = existing;
            else
                next[name] = OllamaCapabilitiesResolver.CreateDefaultSettings(name);
        }

        _ollamaConfig = _ollamaConfig with { Models = distinct, ModelSettings = next };
        await SaveOllamaConfigAsync(ct);
    }

    public async Task AddOllamaModelAsync(string model, HttpClient? http = null, CancellationToken ct = default)
    {
        model = (model ?? "").Trim();
        if (string.IsNullOrWhiteSpace(model))
            return;

        var map = GetModelSettingsMap();
        if (map.ContainsKey(model))
            return;

        OllamaModelSettings settings;
        if (http != null)
        {
            var live = await OllamaCapabilitiesResolver.FetchLiveMetadataAsync(http, OllamaBaseUrl, model, ct);
            settings = OllamaCapabilitiesResolver.ResolveSettings(model, live);
        }
        else
        {
            settings = OllamaCapabilitiesResolver.CreateDefaultSettings(model);
        }

        map[model] = settings;
        _ollamaConfig = _ollamaConfig with
        {
            Models = map.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
            ModelSettings = map
        };
        await SaveOllamaConfigAsync(ct);
    }

    public async Task RemoveOllamaModelAsync(string model, CancellationToken ct = default)
    {
        var map = GetModelSettingsMap();
        map.Remove(model);
        _ollamaConfig = _ollamaConfig with
        {
            Models = map.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
            ModelSettings = map
        };
        await SaveOllamaConfigAsync(ct);
    }

    public async Task SaveOllamaModelSettingsAsync(OllamaModelSettings settings, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(settings.Name))
            return;

        var map = GetModelSettingsMap();
        settings.Name = settings.Name.Trim();
        settings.Label = string.IsNullOrWhiteSpace(settings.Label) ? settings.Name : settings.Label.Trim();
        settings.UserOverrideTools = true;
        settings.UserOverrideVision = true;
        settings.UserOverrideContext = true;

        map[settings.Name] = settings;
        _ollamaConfig = _ollamaConfig with
        {
            Models = map.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
            ModelSettings = map
        };
        await SaveOllamaConfigAsync(ct);
    }

    private async Task SaveOllamaConfigAsync(CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(_ollamaConfig);
        await SetItemAsync(OllamaConfigKey, json, ct);
    }

    public async Task RefreshOllamaModelsFromServerAsync(HttpClient http, string? baseUrl = null, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(baseUrl))
            _ollamaConfig = _ollamaConfig with { BaseUrl = baseUrl.Trim() };

        try
        {
            var origin = OllamaBaseUrl.TrimEnd('/');
            // /api/tags for real Ollama; /v1/models when this URL is Lemonade (or OpenAI-compatible).
            var modelNames = await OllamaCapabilitiesResolver.ListModelNamesAsync(http, origin, ct);
            if (modelNames.Count == 0)
                throw new InvalidOperationException(
                    "No models returned. Is the server running? For Lemonade, use port 13305 and ensure /v1/models is reachable.");

            // Prefer /api/tags with sizes; fall back to name-only list.
            var installed = await OllamaCapabilitiesResolver.ListInstalledModelsAsync(http, origin, ct);
            var existingMap = GetModelSettingsMap();
            var next = new Dictionary<string, OllamaModelSettings>(StringComparer.OrdinalIgnoreCase);

            if (installed.Count > 0)
            {
                foreach (var tag in installed)
                {
                    existingMap.TryGetValue(tag.Name, out var existing);
                    var live = await OllamaCapabilitiesResolver.FetchLiveMetadataAsync(http, origin, tag.Name, ct);
                    next[tag.Name] = OllamaCapabilitiesResolver.ResolveSettings(tag.Name, live, existing, tag.SizeBytes);
                }
            }
            else
            {
                foreach (var tag in modelNames.Where(m => !string.IsNullOrWhiteSpace(m)).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    existingMap.TryGetValue(tag, out var existing);
                    var live = await OllamaCapabilitiesResolver.FetchLiveMetadataAsync(http, origin, tag, ct);
                    next[tag] = OllamaCapabilitiesResolver.ResolveSettings(tag, live, existing);
                }
            }

            // Replace list entirely — do not keep models from a previous Base URL.
            _ollamaConfig = _ollamaConfig with
            {
                Models = next.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
                ModelSettings = next
            };
            await SaveOllamaConfigAsync(ct);
            await ApplyOllamaRoutingAfterRefreshAsync(next.Values.ToList(), ct);
            RaiseChanged();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Failed to refresh Ollama models from {OllamaBaseUrl}: {ex.Message}", ex);
        }
    }

    private async Task ApplyOllamaRoutingAfterRefreshAsync(
        IReadOnlyList<OllamaModelSettings> models, CancellationToken ct)
    {
        var routing = OllamaWorkspaceSync.PickRouting(models);
        if (!string.IsNullOrWhiteSpace(routing) && string.IsNullOrWhiteSpace(_toolRoutingModelId))
        {
            var mode = LemonadeWorkspaceSync.ModeAfterAutoRouting(_toolRoutingMode, filledRoutingModel: true);
            await SetToolRoutingAsync(mode, routing, ct);
        }
    }

    private Dictionary<string, OllamaModelSettings> GetModelSettingsMap()
    {
        if (_ollamaConfig.ModelSettings is { Count: > 0 })
            return new Dictionary<string, OllamaModelSettings>(_ollamaConfig.ModelSettings, StringComparer.OrdinalIgnoreCase);

        var map = new Dictionary<string, OllamaModelSettings>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in _ollamaConfig.Models ?? new List<string>())
        {
            if (string.IsNullOrWhiteSpace(name))
                continue;

            map[name.Trim()] = OllamaCapabilitiesResolver.CreateDefaultSettings(name.Trim());
        }

        return map;
    }

    private static OllamaConfig MigrateOllamaConfig(OllamaConfig loaded)
    {
        if (loaded.ModelSettings is { Count: > 0 })
            return loaded;

        if (loaded.Models is not { Count: > 0 })
            return loaded with { ModelSettings = new Dictionary<string, OllamaModelSettings>(StringComparer.OrdinalIgnoreCase) };

        var map = new Dictionary<string, OllamaModelSettings>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in loaded.Models.Where(m => !string.IsNullOrWhiteSpace(m)))
        {
            var trimmed = name.Trim();
            map[trimmed] = OllamaCapabilitiesResolver.CreateDefaultSettings(trimmed);
        }

        return loaded with { ModelSettings = map };
    }

    private class OllamaTagsResponse
    {
        public List<OllamaModel> models { get; set; } = new();
    }

    private class OllamaModel
    {
        public string name { get; set; } = "";
    }

    // --- Lemonade ---

    public string LemonadeBaseUrl =>
        LemonadeModelCatalogResolver.NormalizeOptionalBaseUrl(_lemonadeConfig.BaseUrl);

    public bool IsLemonadeConfigured =>
        !string.IsNullOrWhiteSpace(LemonadeBaseUrl);

    public string? LemonadeApiKey =>
        string.IsNullOrWhiteSpace(_lemonadeConfig.ApiKey) ? null : _lemonadeConfig.ApiKey.Trim();

    public string LemonadeChatEndpoint =>
        string.IsNullOrWhiteSpace(LemonadeBaseUrl)
            ? ""
            : LemonadeBaseUrl.TrimEnd('/') + "/v1/chat/completions";

    public List<string> LemonadeModels =>
        GetLemonadeModelSettingsMap().Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();

    public IReadOnlyList<LemonadeModelSettings> LemonadeModelSettingsList =>
        GetLemonadeModelSettingsMap().Values
            .OrderBy(m => m.Label, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public LemonadeModelSettings? GetLemonadeModelSettings(string modelName)
    {
        if (string.IsNullOrWhiteSpace(modelName))
            return null;

        return GetLemonadeModelSettingsMap().TryGetValue(modelName.Trim(), out var settings)
            ? settings.Clone()
            : null;
    }

    public LemonadeModelSettings GetOrCreateLemonadeModelSettings(string modelName)
    {
        modelName = modelName.Trim();
        var map = GetLemonadeModelSettingsMap();
        if (map.TryGetValue(modelName, out var existing))
            return existing.Clone();

        return LemonadeModelCatalogResolver.CreateDefaultSettings(modelName);
    }

    public string? LemonadeDefaultImageModel => _lemonadeConfig.DefaultImageModel;
    public string? LemonadeDefaultEditModel => _lemonadeConfig.DefaultEditModel;
    public string? LemonadeDefaultTtsModel => _lemonadeConfig.DefaultTtsModel;
    public string? LemonadeDefaultSttModel => _lemonadeConfig.DefaultSttModel;
    public string? LemonadeDefaultVoice => _lemonadeConfig.DefaultVoice;

    public async Task SetLemonadeBaseUrlAsync(string baseUrl, CancellationToken ct = default)
    {
        // Blank clears the URL (not configured); non-blank is normalized as usual.
        _lemonadeConfig = _lemonadeConfig with
        {
            BaseUrl = LemonadeModelCatalogResolver.NormalizeOptionalBaseUrl(baseUrl)
        };
        await SaveLemonadeConfigAsync(ct);
    }

    public async Task SetLemonadeApiKeyAsync(string? apiKey, CancellationToken ct = default)
    {
        _lemonadeConfig = _lemonadeConfig with
        {
            ApiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim()
        };
        await SaveLemonadeConfigAsync(ct);
    }

    public async Task SetLemonadeModalityDefaultsAsync(
        string? imageModel = null,
        string? editModel = null,
        string? ttsModel = null,
        string? sttModel = null,
        string? voice = null,
        CancellationToken ct = default)
    {
        // Null or whitespace clears that default slot (UI always passes current selections).
        _lemonadeConfig = _lemonadeConfig with
        {
            DefaultImageModel = string.IsNullOrWhiteSpace(imageModel) ? null : imageModel.Trim(),
            DefaultEditModel = string.IsNullOrWhiteSpace(editModel) ? null : editModel.Trim(),
            DefaultTtsModel = string.IsNullOrWhiteSpace(ttsModel) ? null : ttsModel.Trim(),
            DefaultSttModel = string.IsNullOrWhiteSpace(sttModel) ? null : sttModel.Trim(),
            DefaultVoice = string.IsNullOrWhiteSpace(voice) ? null : voice.Trim()
        };
        await SaveLemonadeConfigAsync(ct);
    }

    public async Task AddLemonadeModelAsync(string model, CancellationToken ct = default)
    {
        model = (model ?? "").Trim();
        if (string.IsNullOrWhiteSpace(model))
            return;

        var map = GetLemonadeModelSettingsMap();
        if (map.ContainsKey(model))
            return;

        map[model] = LemonadeModelCatalogResolver.CreateDefaultSettings(model);
        _lemonadeConfig = _lemonadeConfig with
        {
            Models = map.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
            ModelSettings = map
        };
        await SaveLemonadeConfigAsync(ct);
    }

    public async Task RemoveLemonadeModelAsync(string model, CancellationToken ct = default)
    {
        var map = GetLemonadeModelSettingsMap();
        map.Remove(model);
        _lemonadeConfig = _lemonadeConfig with
        {
            Models = map.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
            ModelSettings = map,
            DefaultImageModel = string.Equals(_lemonadeConfig.DefaultImageModel, model, StringComparison.OrdinalIgnoreCase)
                ? null : _lemonadeConfig.DefaultImageModel,
            DefaultEditModel = string.Equals(_lemonadeConfig.DefaultEditModel, model, StringComparison.OrdinalIgnoreCase)
                ? null : _lemonadeConfig.DefaultEditModel,
            DefaultTtsModel = string.Equals(_lemonadeConfig.DefaultTtsModel, model, StringComparison.OrdinalIgnoreCase)
                ? null : _lemonadeConfig.DefaultTtsModel,
            DefaultSttModel = string.Equals(_lemonadeConfig.DefaultSttModel, model, StringComparison.OrdinalIgnoreCase)
                ? null : _lemonadeConfig.DefaultSttModel
        };
        await SaveLemonadeConfigAsync(ct);
    }

    public async Task SaveLemonadeModelSettingsAsync(LemonadeModelSettings settings, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(settings.Name))
            return;

        var map = GetLemonadeModelSettingsMap();
        settings.Name = settings.Name.Trim();
        settings.Label = string.IsNullOrWhiteSpace(settings.Label) ? settings.Name : settings.Label.Trim();
        settings.UserOverrideTools = true;
        settings.UserOverrideVision = true;
        settings.UserOverrideContext = true;

        map[settings.Name] = settings;
        _lemonadeConfig = _lemonadeConfig with
        {
            Models = map.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
            ModelSettings = map
        };
        await SaveLemonadeConfigAsync(ct);
    }

    public async Task ReplaceLemonadeModelsAsync(
        IReadOnlyList<LemonadeModelSettings> models, CancellationToken ct = default)
    {
        var map = new Dictionary<string, LemonadeModelSettings>(StringComparer.OrdinalIgnoreCase);
        foreach (var model in models)
        {
            if (string.IsNullOrWhiteSpace(model.Name))
                continue;

            var copy = model.Clone();
            copy.Name = model.Name.Trim();
            if (string.IsNullOrWhiteSpace(copy.Label))
                copy.Label = copy.Name;
            map[copy.Name] = copy;
        }

        _lemonadeConfig = _lemonadeConfig with
        {
            Models = map.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
            ModelSettings = map
        };
        await SaveLemonadeConfigAsync(ct);
    }

    public async Task RefreshLemonadeModelsFromServerAsync(
        HttpClient http,
        string? baseUrl = null,
        string? apiKey = null,
        CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(baseUrl))
        {
            _lemonadeConfig = _lemonadeConfig with
            {
                BaseUrl = LemonadeModelCatalogResolver.NormalizeBaseUrl(baseUrl)
            };
        }

        if (apiKey != null)
        {
            _lemonadeConfig = _lemonadeConfig with
            {
                ApiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim()
            };
        }

        if (string.IsNullOrWhiteSpace(LemonadeBaseUrl))
            throw new InvalidOperationException(
                "Lemonade is not configured. Enter a Base URL first.");

        try
        {
            var discovered = await LemonadeModelCatalogResolver.FetchModelsAsync(
                http, LemonadeBaseUrl, LemonadeApiKey, showAll: false, ct);

            var existingMap = GetLemonadeModelSettingsMap();
            var next = new Dictionary<string, LemonadeModelSettings>(StringComparer.OrdinalIgnoreCase);

            // Replace the list with what this server reports (do not keep models from a previous Base URL).
            // User overrides for models that still exist are preserved via ResolveSettings.
            foreach (var model in discovered)
            {
                existingMap.TryGetValue(model.Name, out var existing);
                next[model.Name] = LemonadeModelCatalogResolver.ResolveSettings(model, existing);
            }

            var list = next.Values.ToList();
            _lemonadeConfig = _lemonadeConfig with
            {
                Models = next.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
                ModelSettings = next,
                DefaultImageModel = LemonadeModelCatalogResolver.PickDefault(
                    _lemonadeConfig.DefaultImageModel, list, m => m.IsImage),
                DefaultEditModel = LemonadeModelCatalogResolver.PickDefault(
                    _lemonadeConfig.DefaultEditModel, list, m => m.IsEdit),
                DefaultTtsModel = LemonadeModelCatalogResolver.PickDefault(
                    _lemonadeConfig.DefaultTtsModel, list, m => m.IsTts),
                DefaultSttModel = LemonadeModelCatalogResolver.PickDefault(
                    _lemonadeConfig.DefaultSttModel, list, m => m.IsTranscription),
                DefaultVoice = string.IsNullOrWhiteSpace(_lemonadeConfig.DefaultVoice)
                    ? "shimmer"
                    : _lemonadeConfig.DefaultVoice
            };
            await SaveLemonadeConfigAsync(ct);
            await LemonadeModelCatalogResolver.PersistChatCtxSizesAsync(
                http, LemonadeBaseUrl, LemonadeApiKey, list, ct);
            await ApplyLemonadeWorkspaceAfterRefreshAsync(list, ct);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"Failed to refresh Lemonade models from {LemonadeBaseUrl}: {ex.Message}", ex);
        }
    }

    private async Task ApplyLemonadeWorkspaceAfterRefreshAsync(
        IReadOnlyList<LemonadeModelSettings> models, CancellationToken ct)
    {
        var existing = _modelProfiles.FirstOrDefault(p =>
            string.Equals(p.Id, LemonadeWorkspaceSync.ProfileId, StringComparison.OrdinalIgnoreCase));
        var filled = LemonadeWorkspaceSync.FillProfile(existing, models);
        var idx = _modelProfiles.FindIndex(p =>
            string.Equals(p.Id, filled.Id, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
            _modelProfiles[idx] = filled;
        else
            _modelProfiles.Add(filled);
        if (string.IsNullOrWhiteSpace(_activeModelProfileId))
            _activeModelProfileId = filled.Id;
        await SaveModelProfilesAsync(ct);

        var routing = LemonadeWorkspaceSync.PickRouting(models);
        if (!string.IsNullOrWhiteSpace(routing) && string.IsNullOrWhiteSpace(_toolRoutingModelId))
        {
            var mode = LemonadeWorkspaceSync.ModeAfterAutoRouting(_toolRoutingMode, filledRoutingModel: true);
            await SetToolRoutingAsync(mode, routing, ct);
        }

        if (LemonadeWorkspaceSync.ShouldSelectLemonadeProfile(LastSelectedModel))
        {
            await SetActiveModelProfileIdAsync(filled.Id, ct);
            await SetLastSelectedModelAsync(ModelProfileId.ForPicker(filled.Id), ct);
        }

        RaiseChanged();
    }

    private void RaiseChanged()
    {
        try { Changed?.Invoke(); }
        catch { /* listeners */ }
    }

    private async Task SaveLemonadeConfigAsync(CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(_lemonadeConfig);
        await SetItemAsync(LemonadeConfigKey, json, ct);
    }

    private Dictionary<string, LemonadeModelSettings> GetLemonadeModelSettingsMap()
    {
        if (_lemonadeConfig.ModelSettings is { Count: > 0 })
            return new Dictionary<string, LemonadeModelSettings>(_lemonadeConfig.ModelSettings, StringComparer.OrdinalIgnoreCase);

        var map = new Dictionary<string, LemonadeModelSettings>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in _lemonadeConfig.Models ?? new List<string>())
        {
            if (string.IsNullOrWhiteSpace(name))
                continue;
            map[name.Trim()] = LemonadeModelCatalogResolver.CreateDefaultSettings(name.Trim());
        }

        return map;
    }

    private static LemonadeConfig MigrateLemonadeConfig(LemonadeConfig loaded)
    {
        // Preserve a cleared (blank) Base URL; normalize non-blank values as usual.
        var baseUrl = LemonadeModelCatalogResolver.NormalizeOptionalBaseUrl(loaded.BaseUrl);
        if (loaded.ModelSettings is { Count: > 0 })
            return loaded with { BaseUrl = baseUrl };

        if (loaded.Models is not { Count: > 0 })
            return loaded with
            {
                BaseUrl = baseUrl,
                ModelSettings = new Dictionary<string, LemonadeModelSettings>(StringComparer.OrdinalIgnoreCase)
            };

        var map = new Dictionary<string, LemonadeModelSettings>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in loaded.Models.Where(m => !string.IsNullOrWhiteSpace(m)))
        {
            var trimmed = name.Trim();
            map[trimmed] = LemonadeModelCatalogResolver.CreateDefaultSettings(trimmed);
        }

        return loaded with { BaseUrl = baseUrl, ModelSettings = map };
    }

    public IReadOnlySet<string> EnabledMcpServerNames => _enabledMcpServers;

    public bool IsMcpServerEnabled(string name) =>
        !string.IsNullOrWhiteSpace(name) && _enabledMcpServers.Contains(name);

    public async Task SetMcpServerEnabledAsync(string name, bool enabled, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name)) return;

        if (enabled)
            _enabledMcpServers.Add(name);
        else
            _enabledMcpServers.Remove(name);

        await SaveMcpEnabledAsync(ct);
    }

    public async Task SetEnabledMcpServersAsync(IEnumerable<string> names, CancellationToken ct = default)
    {
        _enabledMcpServers = new HashSet<string>(names.Where(n => !string.IsNullOrWhiteSpace(n)), StringComparer.OrdinalIgnoreCase);
        await SaveMcpEnabledAsync(ct);
    }

    private async Task SaveMcpEnabledAsync(CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(_enabledMcpServers.ToList());
        await SetItemAsync(McpEnabledKey, json, ct);
    }

    public string GetMcpToken(string serverName) =>
        string.IsNullOrWhiteSpace(serverName) ? "" : _mcpTokens.GetValueOrDefault(serverName, "");

    public async Task SetMcpTokenAsync(string serverName, string token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(serverName)) return;

        if (string.IsNullOrWhiteSpace(token))
            _mcpTokens.Remove(serverName);
        else
            _mcpTokens[serverName] = token.Trim();

        var json = JsonSerializer.Serialize(_mcpTokens);
        await SetItemAsync(McpTokensKey, json, ct);
    }

    public IReadOnlyDictionary<string, string> GetAllMcpTokens() =>
        new Dictionary<string, string>(_mcpTokens);

    public IReadOnlyList<CustomMcpConnector> GetCustomConnectors() =>
        _customMcpConnectors.ToList();

    public async Task AddCustomConnectorAsync(string name, string serverUrl, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(serverUrl))
            return;

        name = name.Trim();
        serverUrl = serverUrl.Trim();

        _customMcpConnectors.RemoveAll(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        _customMcpConnectors.Add(new CustomMcpConnector(name, serverUrl));
        await SaveCustomConnectorsAsync(ct);
    }

    public async Task RemoveCustomConnectorAsync(string name, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name)) return;

        int removed = _customMcpConnectors.RemoveAll(c => c.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
        if (removed > 0)
        {
            _enabledMcpServers.Remove(name.Trim());
            _mcpTokens.Remove(name.Trim());

            await SaveCustomConnectorsAsync(ct);
            await SaveMcpEnabledAsync(ct);
            await SaveMcpTokensAsync(ct);
        }
    }

    private async Task SaveCustomConnectorsAsync(CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(_customMcpConnectors);
        await SetItemAsync(McpCustomConnectorsKey, json, ct);
    }

    private async Task SaveMcpTokensAsync(CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(_mcpTokens);
        await SetItemAsync(McpTokensKey, json, ct);
    }

    public IReadOnlyList<OAuthConnectorInstall> GetOAuthConnectors() =>
        _oauthConnectors.OrderBy(c => c.ConnectorId, StringComparer.OrdinalIgnoreCase).ToList();

    public OAuthConnectorInstall? GetOAuthConnector(string connectorId)
    {
        if (string.IsNullOrWhiteSpace(connectorId)) return null;
        return _oauthConnectors.FirstOrDefault(c =>
            c.ConnectorId.Equals(connectorId.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public OAuthTokenSet? GetOAuthTokens(string connectorId) =>
        GetOAuthConnector(connectorId)?.Tokens;

    public async Task UpsertOAuthConnectorAsync(OAuthConnectorInstall install, CancellationToken ct = default)
    {
        if (install is null || string.IsNullOrWhiteSpace(install.ConnectorId))
            return;

        var id = install.ConnectorId.Trim();
        var label = install.AccountLabel
            ?? install.Tokens?.AccountLabel;
        var normalized = install with
        {
            ConnectorId = id,
            AccountLabel = string.IsNullOrWhiteSpace(label) ? null : label.Trim()
        };

        _oauthConnectors.RemoveAll(c => c.ConnectorId.Equals(id, StringComparison.OrdinalIgnoreCase));
        _oauthConnectors.Add(normalized);
        await SaveOAuthConnectorsAsync(ct);
    }

    public async Task SetOAuthConnectorEnabledAsync(string connectorId, bool enabled, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(connectorId)) return;
        var id = connectorId.Trim();
        var idx = _oauthConnectors.FindIndex(c => c.ConnectorId.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return;
        _oauthConnectors[idx] = _oauthConnectors[idx] with { Enabled = enabled };
        await SaveOAuthConnectorsAsync(ct);
    }

    public async Task RemoveOAuthConnectorAsync(string connectorId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(connectorId)) return;
        var removed = _oauthConnectors.RemoveAll(c =>
            c.ConnectorId.Equals(connectorId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (removed > 0)
            await SaveOAuthConnectorsAsync(ct);
    }

    public async Task ReplaceOAuthConnectorsAsync(IEnumerable<OAuthConnectorInstall> installs, CancellationToken ct = default)
    {
        _oauthConnectors = (installs ?? Array.Empty<OAuthConnectorInstall>())
            .Where(i => i is not null && !string.IsNullOrWhiteSpace(i.ConnectorId))
            .Select(i =>
            {
                var label = i.AccountLabel ?? i.Tokens?.AccountLabel;
                return i with
                {
                    ConnectorId = i.ConnectorId.Trim(),
                    AccountLabel = string.IsNullOrWhiteSpace(label) ? null : label.Trim()
                };
            })
            .GroupBy(i => i.ConnectorId, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.Last())
            .ToList();
        await SaveOAuthConnectorsAsync(ct);
    }

    private async Task SaveOAuthConnectorsAsync(CancellationToken ct)
    {
        var stored = new List<OAuthConnectorStoredDto>();
        foreach (var install in _oauthConnectors)
        {
            string? tokensField = null;
            if (install.Tokens is not null)
            {
                var plain = JsonSerializer.Serialize(install.Tokens);
                tokensField = await EncryptSecretAsync(plain, ct);
            }

            stored.Add(new OAuthConnectorStoredDto
            {
                ConnectorId = install.ConnectorId,
                Enabled = install.Enabled,
                ConnectedAtUtc = install.ConnectedAtUtc,
                AccountLabel = install.AccountLabel ?? install.Tokens?.AccountLabel,
                Tokens = tokensField
            });
        }

        await SetItemAsync(OAuthConnectorsKey, JsonSerializer.Serialize(stored), ct);
    }

    private async Task<List<OAuthConnectorInstall>> DeserializeOAuthConnectorsAsync(string json, CancellationToken ct)
    {
        try
        {
            var stored = JsonSerializer.Deserialize<List<OAuthConnectorStoredDto>>(json);
            if (stored is null) return new();

            var result = new List<OAuthConnectorInstall>();
            foreach (var s in stored)
            {
                if (string.IsNullOrWhiteSpace(s.ConnectorId)) continue;
                OAuthTokenSet? tokens = null;
                if (!string.IsNullOrWhiteSpace(s.Tokens))
                {
                    var plain = await DecryptSecretAsync(s.Tokens, ct);
                    if (!string.IsNullOrWhiteSpace(plain))
                    {
                        try
                        {
                            tokens = JsonSerializer.Deserialize<OAuthTokenSet>(plain);
                        }
                        catch { /* ignore bad token blob */ }
                    }
                }

                var label = s.AccountLabel ?? tokens?.AccountLabel;
                result.Add(new OAuthConnectorInstall(
                    s.ConnectorId.Trim(),
                    s.Enabled,
                    tokens,
                    s.ConnectedAtUtc,
                    string.IsNullOrWhiteSpace(label) ? null : label.Trim()));
            }

            return result;
        }
        catch
        {
            return new();
        }
    }

    private async Task<string> EncryptSecretAsync(string plaintext, CancellationToken ct)
    {
        var key = _auth.LocalEncryptionKeyB64;
        if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(plaintext))
            return plaintext;

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var crypto = scope.ServiceProvider.GetService<ICryptoService>();
            if (crypto is null) return plaintext;
            var cipher = await crypto.EncryptAsync(key, plaintext, ct);
            if (string.IsNullOrEmpty(cipher) || cipher == plaintext)
                return plaintext;
            return EncPrefix + cipher;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[WasmKeyStore] OAuth encrypt failed, storing plaintext: {ex.Message}");
            return plaintext;
        }
    }

    private async Task<string> DecryptSecretAsync(string stored, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(stored))
            return stored;

        if (!stored.StartsWith(EncPrefix, StringComparison.Ordinal))
            return stored;

        var cipher = stored[EncPrefix.Length..];
        var key = _auth.LocalEncryptionKeyB64;
        if (string.IsNullOrEmpty(key))
            return stored; // cannot decrypt yet

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var crypto = scope.ServiceProvider.GetService<ICryptoService>();
            if (crypto is null) return stored;
            return await crypto.DecryptAsync(key, cipher, ct);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[WasmKeyStore] OAuth decrypt failed: {ex.Message}");
            return stored;
        }
    }

    private sealed class WebSearchConfig
    {
        public string Provider { get; set; } = WebSearchDefaults.Provider.ToString();
        public string? CustomSearchUrl { get; set; }
        /// <summary>Plain key, or enc: + AES-GCM ciphertext from EncryptSecretAsync.</summary>
        public string? CustomSearchApiKey { get; set; }
    }

    private sealed class OAuthConnectorStoredDto
    {
        public string ConnectorId { get; set; } = "";
        public bool Enabled { get; set; }
        public DateTimeOffset? ConnectedAtUtc { get; set; }
        public string? AccountLabel { get; set; }
        /// <summary>Plain JSON of OAuthTokenSet, or enc: + AES-GCM ciphertext.</summary>
        public string? Tokens { get; set; }
    }

    public string HomeAssistantBaseUrl => _homeAssistantConfig.BaseUrl ?? "";
    public string HomeAssistantToken => _homeAssistantConfig.Token ?? "";
    public string HomeAssistantAssistantName => AssistantName;
    public string HomeAssistantDeviceSummary => _homeAssistantConfig.CachedDeviceSummary ?? "";
    public DateTime? HomeAssistantDeviceSummaryUpdatedAt => _homeAssistantConfig.DeviceSummaryUpdatedAt;

    public string AssistantName
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_userProfile.AssistantName))
                return _userProfile.AssistantName.Trim();
            var ha = (_homeAssistantConfig.AssistantName ?? "").Trim();
            if (!string.IsNullOrWhiteSpace(ha)
                && !ha.Equals(KeyStoreDefaults.DefaultAssistantName, StringComparison.OrdinalIgnoreCase))
                return ha;
            return KeyStoreDefaults.DefaultAssistantName;
        }
    }

    public Task SetAssistantNameAsync(string name, CancellationToken ct = default)
    {
        var next = _userProfile.Clone();
        next.AssistantName = (name ?? "").Trim();
        return SetUserProfileAsync(next, ct);
    }

    public async Task SetHomeAssistantConfigAsync(string baseUrl, string token, string assistantName, CancellationToken ct = default)
    {
        var incoming = (assistantName ?? "").Trim();
        _homeAssistantConfig = new HomeAssistantConfig
        {
            BaseUrl = baseUrl?.Trim().TrimEnd('/') ?? "",
            Token = HomeAssistantCredentials.NormalizeToken(token),
            AssistantName = incoming,
            CachedDeviceSummary = _homeAssistantConfig.CachedDeviceSummary,
            DeviceSummaryUpdatedAt = _homeAssistantConfig.DeviceSummaryUpdatedAt
        };
        var json = JsonSerializer.Serialize(_homeAssistantConfig);
        await SetItemAsync(HomeAssistantConfigKey, json, ct);

        // Never stamp the old HA default "Home" over a saved wake word.
        if (string.IsNullOrWhiteSpace(_userProfile.AssistantName)
            && !string.IsNullOrWhiteSpace(incoming)
            && !incoming.Equals(KeyStoreDefaults.DefaultAssistantName, StringComparison.OrdinalIgnoreCase))
        {
            await SetAssistantNameAsync(incoming, ct);
        }
    }

    private async Task PersistAssistantNameKeyAsync(string name, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name))
            await RemoveItemAsync(AssistantNameKey, ct);
        else
            await SetItemAsync(AssistantNameKey, name.Trim(), ct);
    }

    private async Task MigrateAssistantNameFromHomeAssistantAsync(CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(_userProfile.AssistantName))
            return;
        var ha = (_homeAssistantConfig.AssistantName ?? "").Trim();
        if (string.IsNullOrWhiteSpace(ha)
            || ha.Equals(KeyStoreDefaults.DefaultAssistantName, StringComparison.OrdinalIgnoreCase))
            return;
        await SetAssistantNameAsync(ha, ct);
    }

    public async Task UpdateHomeAssistantDeviceSummaryAsync(string summary, CancellationToken ct = default)
    {
        _homeAssistantConfig.CachedDeviceSummary = summary ?? "";
        _homeAssistantConfig.DeviceSummaryUpdatedAt = DateTime.UtcNow;
        var json = JsonSerializer.Serialize(_homeAssistantConfig);
        await SetItemAsync(HomeAssistantConfigKey, json, ct);
    }
}