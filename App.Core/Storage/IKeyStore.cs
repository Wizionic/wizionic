using App.Core.Connectors;
using App.Core.Memory;
using App.Core.Tools;

namespace App.Core.Storage;

public interface IKeyStore
{
    /// <summary>Raised after local model catalogs or profiles change (Lemonade/Ollama refresh).</summary>
    event Action? Changed;

    Task LoadAsync(CancellationToken ct = default);

    /// <summary>
    /// True after a successful load and false while a load/reset is in progress.
    /// Callers that derive UI (such as the chat model picker) must wait for a complete
    /// snapshot; a mid-load catalog has no profiles yet and must not trigger a fallback.
    /// </summary>
    bool IsLoaded => true;

    /// <summary>
    /// Loads only when the implementation has no cached state. Background tickers use this
    /// instead of <see cref="LoadAsync"/> so an idle app does not re-read settings on a timer.
    /// </summary>
    Task EnsureLoadedAsync(CancellationToken ct = default) => LoadAsync(ct);

    /// <summary>
    /// Copies Lemonade/Ollama connection settings saved before sign-in (setup wizard uses the
    /// signed-out prefix) into the signed-in namespace. Never overwrites an existing user config.
    /// </summary>
    Task AdoptGuestLocalAiConfigAsync(CancellationToken ct = default) => Task.CompletedTask;

    string LastSelectedModel { get; }
    /// <summary>True when the user has additive custom instructions (the locked core is never stored).</summary>
    bool HasCustomInstructions { get; }
    /// <summary>User add-on only. Empty when none. The locked core is <see cref="KeyStoreDefaults.GetDefaultSystemPrompt"/>.</summary>
    string GetCustomInstructions();
    Task SetCustomInstructionsAsync(string text, CancellationToken ct = default);
    Task ResetCustomInstructionsAsync(CancellationToken ct = default);

    UserProfileSettings GetUserProfile();
    Task SetUserProfileAsync(UserProfileSettings profile, CancellationToken ct = default);
    IReadOnlyList<UserMemory> GetMemories();
    Task<UserMemory> AddMemoryAsync(string text, CancellationToken ct = default);
    Task UpdateMemoryAsync(string id, string text, CancellationToken ct = default);
    Task RemoveMemoryAsync(string id, CancellationToken ct = default);
    Task ClearMemoriesAsync(CancellationToken ct = default);
    MemorySettings GetMemorySettings();
    Task SetMemorySettingsAsync(MemorySettings settings, CancellationToken ct = default);
    string BuildUserContextForPrompt();

    Task SetLastSelectedModelAsync(string modelId, CancellationToken ct = default);

    /// <summary>
    /// Max new tokens for a chat reply (thinking + visible text). Default 16384.
    /// Not a model context-window setting.
    /// </summary>
    int MaxOutputTokens { get; }
    Task SetMaxOutputTokensAsync(int value, CancellationToken ct = default);

    /// <summary>How chat turns choose tool modules (Rules / Ai / Hybrid).</summary>
    ToolRoutingMode ToolRoutingMode { get; }
    /// <summary>Catalog model id for AI routing (e.g. lemonade/Qwen…); empty = Rules only.</summary>
    string? ToolRoutingModelId { get; }
    Task SetToolRoutingAsync(ToolRoutingMode mode, string? modelId, CancellationToken ct = default);

    /// <summary>Built-in tool ids the user turned off. Empty = every built-in is enabled.</summary>
    IReadOnlySet<string> DisabledBuiltinToolIds { get; }
    /// <summary>Built-in tool ids pinned to every chat turn (device-local, not synced).</summary>
    IReadOnlySet<string> PinnedBuiltinToolIds { get; }
    /// <summary>True after the user (or setup wizard) has explicitly chosen built-in tool state.</summary>
    bool BuiltinToolsConfigured { get; }
    bool IsBuiltinToolEnabled(string id);
    /// <summary>Off (disabled), Always (pinned), or Auto (on demand).</summary>
    ToolExposure GetBuiltinToolExposure(string id);
    Task SetBuiltinToolEnabledAsync(string id, bool enabled, CancellationToken ct = default);
    Task SetBuiltinToolExposureAsync(string id, ToolExposure exposure, CancellationToken ct = default);
    Task SetDisabledBuiltinToolIdsAsync(IEnumerable<string> ids, CancellationToken ct = default);
    Task SetBuiltinToolsConfiguredAsync(bool configured, CancellationToken ct = default);

    /// <summary>
    /// Setup-wizard default for built-in tools. Writes the current user's settings when
    /// signed in; otherwise writes the unprefixed device key, which the next sign-in
    /// inherits from the legacy-key fallback.
    /// </summary>
    Task SetBuiltinToolsDeviceDefaultAsync(bool useHomeAssistant, CancellationToken ct = default);

    /// <summary>
    /// Preferred web search provider. <see cref="WebSearchProviderKind.Automatic"/>
    /// uses Custom when configured, then Wizionic Search, then DuckDuckGo.
    /// </summary>
    WebSearchProviderKind WebSearchProvider { get; }
    /// <summary>Optional Custom search URL template. Stored on-device.</summary>
    string? CustomSearchUrl { get; }
    /// <summary>Optional Custom search API key. Stored encrypted on-device; sent to the host only to proxy a request.</summary>
    string? CustomSearchApiKey { get; }
    Task SetWebSearchProviderAsync(WebSearchProviderKind provider, CancellationToken ct = default);
    Task SetCustomSearchAsync(string? url, string? apiKey, CancellationToken ct = default);

    /// <summary>Chat-eligible model used to answer Ask in Help. Empty = browse only.</summary>
    string? HelpAnswerModelId { get; }
    /// <summary>Optional embeddings model used to build the local help vector index.</summary>
    string? HelpEmbedModelId { get; }
    Task SetHelpModelsAsync(string? answerModelId, string? embedModelId, CancellationToken ct = default);

    IReadOnlyList<ModelProfile> ModelProfiles { get; }
    string? ActiveModelProfileId { get; }
    ModelProfile? GetModelProfile(string id);
    Task UpsertModelProfileAsync(ModelProfile profile, CancellationToken ct = default);
    Task RemoveModelProfileAsync(string id, CancellationToken ct = default);
    Task SetActiveModelProfileIdAsync(string? id, CancellationToken ct = default);
    Task ReplaceModelProfilesAsync(IEnumerable<ModelProfile> profiles, string? activeId, CancellationToken ct = default);

    IReadOnlyList<CloudProviderConfig> CloudProviders { get; }
    CloudProviderConfig? GetCloudProvider(string id);
    Task UpsertCloudProviderAsync(CloudProviderConfig provider, CancellationToken ct = default);
    Task RemoveCloudProviderAsync(string id, CancellationToken ct = default);
    Task ReplaceCloudProvidersAsync(IEnumerable<CloudProviderConfig> providers, CancellationToken ct = default);
    Task SaveCloudModelSettingsAsync(string providerId, CloudModelSettings settings, CancellationToken ct = default);
    Task SetCloudModelAddedAsync(string providerId, string modelName, bool added, CancellationToken ct = default);
    Task SetCloudModalityDefaultsAsync(
        string providerId,
        string? imageModel = null,
        string? editModel = null,
        string? ttsModel = null,
        string? sttModel = null,
        string? voice = null,
        CancellationToken ct = default);
    Task RefreshCloudProviderModelsAsync(string providerId, HttpClient http, CancellationToken ct = default, bool syncMetadata = false);

    string OllamaBaseUrl { get; }
    string OllamaChatEndpoint { get; }
    List<string> OllamaModels { get; }
    IReadOnlyList<OllamaModelSettings> OllamaModelSettingsList { get; }
    OllamaModelSettings? GetOllamaModelSettings(string modelName);
    /// <summary>
    /// Active vision-proxy model id, fully qualified as <c>ollama/{name}</c> or <c>lemonade/{name}</c>,
    /// or null when none is configured.
    /// </summary>
    string? GetVisionProxyModelName();
    OllamaModelSettings GetOrCreateOllamaModelSettings(string modelName);
    Task SetOllamaBaseUrlAsync(string baseUrl, CancellationToken ct = default);
    Task SetOllamaModelsAsync(List<string> models, CancellationToken ct = default);
    Task AddOllamaModelAsync(string model, HttpClient? http = null, CancellationToken ct = default);
    Task RemoveOllamaModelAsync(string model, CancellationToken ct = default);
    Task SaveOllamaModelSettingsAsync(OllamaModelSettings settings, CancellationToken ct = default);
    Task RefreshOllamaModelsFromServerAsync(HttpClient http, string? baseUrl = null, CancellationToken ct = default);

    // --- Lemonade (parallel local AI server; independent of Ollama) ---
    /// <summary>
    /// Lemonade server origin. Returns <c>""</c> when the user cleared the Base URL
    /// (not configured); otherwise the normalized URL (default <c>http://localhost:13305</c>).
    /// </summary>
    string LemonadeBaseUrl { get; }
    /// <summary>False when the Base URL was cleared, so Lemonade features stay off.</summary>
    bool IsLemonadeConfigured { get; }
    string? LemonadeApiKey { get; }
    string LemonadeChatEndpoint { get; }
    List<string> LemonadeModels { get; }
    IReadOnlyList<LemonadeModelSettings> LemonadeModelSettingsList { get; }
    LemonadeModelSettings? GetLemonadeModelSettings(string modelName);
    LemonadeModelSettings GetOrCreateLemonadeModelSettings(string modelName);
    string? LemonadeDefaultImageModel { get; }
    string? LemonadeDefaultEditModel { get; }
    string? LemonadeDefaultTtsModel { get; }
    string? LemonadeDefaultSttModel { get; }
    string? LemonadeDefaultVoice { get; }
    /// <summary>Save the Lemonade Base URL. A blank/whitespace value clears it (not configured).</summary>
    Task SetLemonadeBaseUrlAsync(string baseUrl, CancellationToken ct = default);
    Task SetLemonadeApiKeyAsync(string? apiKey, CancellationToken ct = default);
    Task SetLemonadeModalityDefaultsAsync(
        string? imageModel = null,
        string? editModel = null,
        string? ttsModel = null,
        string? sttModel = null,
        string? voice = null,
        CancellationToken ct = default);
    Task AddLemonadeModelAsync(string model, CancellationToken ct = default);
    Task RemoveLemonadeModelAsync(string model, CancellationToken ct = default);
    Task SaveLemonadeModelSettingsAsync(LemonadeModelSettings settings, CancellationToken ct = default);
    /// <summary>Replace the whole Lemonade model list (used by settings sync apply).</summary>
    Task ReplaceLemonadeModelsAsync(IReadOnlyList<LemonadeModelSettings> models, CancellationToken ct = default);
    Task RefreshLemonadeModelsFromServerAsync(HttpClient http, string? baseUrl = null, string? apiKey = null, CancellationToken ct = default);

    IReadOnlySet<string> EnabledMcpServerNames { get; }
    bool IsMcpServerEnabled(string name);
    string GetMcpToken(string serverName);
    IReadOnlyDictionary<string, string> GetAllMcpTokens();
    IReadOnlyList<CustomMcpConnector> GetCustomConnectors();
    Task SetMcpServerEnabledAsync(string name, bool enabled, CancellationToken ct = default);
    Task SetEnabledMcpServersAsync(IEnumerable<string> names, CancellationToken ct = default);
    Task SetMcpTokenAsync(string serverName, string token, CancellationToken ct = default);
    Task AddCustomConnectorAsync(string name, string serverUrl, CancellationToken ct = default);
    Task RemoveCustomConnectorAsync(string name, CancellationToken ct = default);

    // --- OAuth OpenAPI connectors ---
    IReadOnlyList<OAuthConnectorInstall> GetOAuthConnectors();
    OAuthConnectorInstall? GetOAuthConnector(string connectorId);
    OAuthTokenSet? GetOAuthTokens(string connectorId);
    Task UpsertOAuthConnectorAsync(OAuthConnectorInstall install, CancellationToken ct = default);
    Task SetOAuthConnectorEnabledAsync(string connectorId, bool enabled, CancellationToken ct = default);
    Task RemoveOAuthConnectorAsync(string connectorId, CancellationToken ct = default);
    /// <summary>Replace the full OAuth connector list (used by settings sync apply).</summary>
    Task ReplaceOAuthConnectorsAsync(IEnumerable<OAuthConnectorInstall> installs, CancellationToken ct = default);

    string HomeAssistantBaseUrl { get; }
    string HomeAssistantToken { get; }
    /// <summary>Same as <see cref="AssistantName"/>; kept for existing HA routing call sites.</summary>
    string HomeAssistantAssistantName { get; }
    string HomeAssistantDeviceSummary { get; }
    DateTime? HomeAssistantDeviceSummaryUpdatedAt { get; }
    Task SetHomeAssistantConfigAsync(string baseUrl, string token, string assistantName, CancellationToken ct = default);
    Task UpdateHomeAssistantDeviceSummaryAsync(string summary, CancellationToken ct = default);

    /// <summary>Voice-mode wake word and HA chat address. Independent of Home Assistant install.</summary>
    string AssistantName { get; }
    Task SetAssistantNameAsync(string name, CancellationToken ct = default);
}
