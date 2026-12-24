using App.Core.Memory;
using App.Core.Storage;
using App.Core.Tools;

namespace App.Shared.Services;

/// <summary>
/// No-op <see cref="IKeyStore"/> for the ASP.NET host / SSR pipeline.
/// Real settings live in WASM (localStorage) or MAUI (SQLite). The host only
/// needs this so shared layout components (e.g. SetupWizard) can resolve DI.
/// </summary>
public sealed class NullKeyStore : IKeyStore
{
    public static readonly NullKeyStore Instance = new();

    private NullKeyStore() { }

    public event Action? Changed { add { } remove { } }

    public Task LoadAsync(CancellationToken ct = default) => Task.CompletedTask;

    public string LastSelectedModel => "";
    public bool HasCustomInstructions => false;

    public string GetCustomInstructions() => "";
    public Task SetCustomInstructionsAsync(string text, CancellationToken ct = default) => Task.CompletedTask;
    public Task ResetCustomInstructionsAsync(CancellationToken ct = default) => Task.CompletedTask;

    public UserProfileSettings GetUserProfile() => new();
    public Task SetUserProfileAsync(UserProfileSettings profile, CancellationToken ct = default) => Task.CompletedTask;
    public IReadOnlyList<UserMemory> GetMemories() => Array.Empty<UserMemory>();
    public Task<UserMemory> AddMemoryAsync(string text, CancellationToken ct = default) =>
        Task.FromResult(new UserMemory(Guid.NewGuid().ToString("N"), (text ?? "").Trim(), DateTime.UtcNow));
    public Task UpdateMemoryAsync(string id, string text, CancellationToken ct = default) => Task.CompletedTask;
    public Task RemoveMemoryAsync(string id, CancellationToken ct = default) => Task.CompletedTask;
    public Task ClearMemoriesAsync(CancellationToken ct = default) => Task.CompletedTask;
    public MemorySettings GetMemorySettings() => new();
    public Task SetMemorySettingsAsync(MemorySettings settings, CancellationToken ct = default) => Task.CompletedTask;
    public string BuildUserContextForPrompt() => "";

    public Task SetLastSelectedModelAsync(string modelId, CancellationToken ct = default) => Task.CompletedTask;

    public int MaxOutputTokens => KeyStoreDefaults.DefaultMaxOutputTokens;
    public Task SetMaxOutputTokensAsync(int value, CancellationToken ct = default) => Task.CompletedTask;

    public ToolRoutingMode ToolRoutingMode => ToolRoutingMode.Rules;
    public string? ToolRoutingModelId => null;
    public Task SetToolRoutingAsync(ToolRoutingMode mode, string? modelId, CancellationToken ct = default) =>
        Task.CompletedTask;

    public IReadOnlySet<string> DisabledBuiltinToolIds => new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlySet<string> PinnedBuiltinToolIds => new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public bool BuiltinToolsConfigured => false;
    public bool IsBuiltinToolEnabled(string id) => true;
    public ToolExposure GetBuiltinToolExposure(string id) =>
        string.IsNullOrWhiteSpace(id) ? ToolExposure.Off : ToolExposure.Auto;
    public Task SetBuiltinToolEnabledAsync(string id, bool enabled, CancellationToken ct = default) =>
        Task.CompletedTask;
    public Task SetBuiltinToolExposureAsync(string id, ToolExposure exposure, CancellationToken ct = default) =>
        Task.CompletedTask;
    public Task SetDisabledBuiltinToolIdsAsync(IEnumerable<string> ids, CancellationToken ct = default) =>
        Task.CompletedTask;
    public Task SetBuiltinToolsConfiguredAsync(bool configured, CancellationToken ct = default) =>
        Task.CompletedTask;
    public Task SetBuiltinToolsDeviceDefaultAsync(bool useHomeAssistant, CancellationToken ct = default) =>
        Task.CompletedTask;

    public WebSearchProviderKind WebSearchProvider => WebSearchDefaults.Provider;
    public string? CustomSearchUrl => null;
    public string? CustomSearchApiKey => null;
    public Task SetWebSearchProviderAsync(WebSearchProviderKind provider, CancellationToken ct = default) =>
        Task.CompletedTask;
    public Task SetCustomSearchAsync(string? url, string? apiKey, CancellationToken ct = default) =>
        Task.CompletedTask;

    public string? HelpAnswerModelId => null;
    public string? HelpEmbedModelId => null;
    public Task SetHelpModelsAsync(string? answerModelId, string? embedModelId, CancellationToken ct = default) =>
        Task.CompletedTask;

    public IReadOnlyList<ModelProfile> ModelProfiles => Array.Empty<ModelProfile>();
    public string? ActiveModelProfileId => null;
    public ModelProfile? GetModelProfile(string id) => null;
    public Task UpsertModelProfileAsync(ModelProfile profile, CancellationToken ct = default) =>
        Task.CompletedTask;
    public Task RemoveModelProfileAsync(string id, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetActiveModelProfileIdAsync(string? id, CancellationToken ct = default) => Task.CompletedTask;
    public Task ReplaceModelProfilesAsync(
        IEnumerable<ModelProfile> profiles, string? activeId, CancellationToken ct = default) =>
        Task.CompletedTask;

    public IReadOnlyList<CloudProviderConfig> CloudProviders => Array.Empty<CloudProviderConfig>();
    public CloudProviderConfig? GetCloudProvider(string id) => null;
    public Task UpsertCloudProviderAsync(CloudProviderConfig provider, CancellationToken ct = default) =>
        Task.CompletedTask;
    public Task RemoveCloudProviderAsync(string id, CancellationToken ct = default) => Task.CompletedTask;
    public Task ReplaceCloudProvidersAsync(IEnumerable<CloudProviderConfig> providers, CancellationToken ct = default) =>
        Task.CompletedTask;
    public Task SaveCloudModelSettingsAsync(string providerId, CloudModelSettings settings, CancellationToken ct = default) =>
        Task.CompletedTask;
    public Task SetCloudModelAddedAsync(string providerId, string modelName, bool added, CancellationToken ct = default) =>
        Task.CompletedTask;
    public Task SetCloudModalityDefaultsAsync(
        string providerId,
        string? imageModel = null,
        string? editModel = null,
        string? ttsModel = null,
        string? sttModel = null,
        string? voice = null,
        CancellationToken ct = default) => Task.CompletedTask;
    public Task RefreshCloudProviderModelsAsync(string providerId, HttpClient http, CancellationToken ct = default, bool syncMetadata = false) =>
        Task.CompletedTask;

    public string OllamaBaseUrl => "http://localhost:11434";
    public string OllamaChatEndpoint => OllamaBaseUrl.TrimEnd('/') + "/v1/chat/completions";
    public List<string> OllamaModels => new();
    public IReadOnlyList<OllamaModelSettings> OllamaModelSettingsList => Array.Empty<OllamaModelSettings>();
    public OllamaModelSettings? GetOllamaModelSettings(string modelName) => null;
    public string? GetVisionProxyModelName() => null;
    public OllamaModelSettings GetOrCreateOllamaModelSettings(string modelName) =>
        new() { Name = modelName ?? "", Label = modelName ?? "" };
    public Task SetOllamaBaseUrlAsync(string baseUrl, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetOllamaModelsAsync(List<string> models, CancellationToken ct = default) => Task.CompletedTask;
    public Task AddOllamaModelAsync(string model, HttpClient? http = null, CancellationToken ct = default) =>
        Task.CompletedTask;
    public Task RemoveOllamaModelAsync(string model, CancellationToken ct = default) => Task.CompletedTask;
    public Task SaveOllamaModelSettingsAsync(OllamaModelSettings settings, CancellationToken ct = default) =>
        Task.CompletedTask;
    public Task RefreshOllamaModelsFromServerAsync(HttpClient http, string? baseUrl = null, CancellationToken ct = default) =>
        Task.CompletedTask;

    public string LemonadeBaseUrl => "http://localhost:13305";
    public bool IsLemonadeConfigured => true;
    public string? LemonadeApiKey => null;
    public string LemonadeChatEndpoint => LemonadeBaseUrl.TrimEnd('/') + "/v1/chat/completions";
    public List<string> LemonadeModels => new();
    public IReadOnlyList<LemonadeModelSettings> LemonadeModelSettingsList => Array.Empty<LemonadeModelSettings>();
    public LemonadeModelSettings? GetLemonadeModelSettings(string modelName) => null;
    public LemonadeModelSettings GetOrCreateLemonadeModelSettings(string modelName) =>
        new() { Name = modelName ?? "", Label = modelName ?? "" };
    public string? LemonadeDefaultImageModel => null;
    public string? LemonadeDefaultEditModel => null;
    public string? LemonadeDefaultTtsModel => null;
    public string? LemonadeDefaultSttModel => null;
    public string? LemonadeDefaultVoice => null;
    public Task SetLemonadeBaseUrlAsync(string baseUrl, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetLemonadeApiKeyAsync(string? apiKey, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetLemonadeModalityDefaultsAsync(
        string? imageModel = null,
        string? editModel = null,
        string? ttsModel = null,
        string? sttModel = null,
        string? voice = null,
        CancellationToken ct = default) => Task.CompletedTask;
    public Task AddLemonadeModelAsync(string model, CancellationToken ct = default) => Task.CompletedTask;
    public Task RemoveLemonadeModelAsync(string model, CancellationToken ct = default) => Task.CompletedTask;
    public Task SaveLemonadeModelSettingsAsync(LemonadeModelSettings settings, CancellationToken ct = default) =>
        Task.CompletedTask;
    public Task ReplaceLemonadeModelsAsync(IReadOnlyList<LemonadeModelSettings> models, CancellationToken ct = default) =>
        Task.CompletedTask;
    public Task RefreshLemonadeModelsFromServerAsync(
        HttpClient http, string? baseUrl = null, string? apiKey = null, CancellationToken ct = default) =>
        Task.CompletedTask;

    public IReadOnlySet<string> EnabledMcpServerNames => new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public bool IsMcpServerEnabled(string name) => false;
    public string GetMcpToken(string serverName) => "";
    public IReadOnlyDictionary<string, string> GetAllMcpTokens() =>
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<CustomMcpConnector> GetCustomConnectors() => Array.Empty<CustomMcpConnector>();
    public Task SetMcpServerEnabledAsync(string name, bool enabled, CancellationToken ct = default) =>
        Task.CompletedTask;
    public Task SetEnabledMcpServersAsync(IEnumerable<string> names, CancellationToken ct = default) =>
        Task.CompletedTask;
    public Task SetMcpTokenAsync(string serverName, string token, CancellationToken ct = default) =>
        Task.CompletedTask;
    public Task AddCustomConnectorAsync(string name, string serverUrl, CancellationToken ct = default) =>
        Task.CompletedTask;
    public Task RemoveCustomConnectorAsync(string name, CancellationToken ct = default) => Task.CompletedTask;

    public IReadOnlyList<App.Core.Connectors.OAuthConnectorInstall> GetOAuthConnectors() =>
        Array.Empty<App.Core.Connectors.OAuthConnectorInstall>();
    public App.Core.Connectors.OAuthConnectorInstall? GetOAuthConnector(string connectorId) => null;
    public App.Core.Connectors.OAuthTokenSet? GetOAuthTokens(string connectorId) => null;
    public Task UpsertOAuthConnectorAsync(App.Core.Connectors.OAuthConnectorInstall install, CancellationToken ct = default) =>
        Task.CompletedTask;
    public Task SetOAuthConnectorEnabledAsync(string connectorId, bool enabled, CancellationToken ct = default) =>
        Task.CompletedTask;
    public Task RemoveOAuthConnectorAsync(string connectorId, CancellationToken ct = default) => Task.CompletedTask;
    public Task ReplaceOAuthConnectorsAsync(
        IEnumerable<App.Core.Connectors.OAuthConnectorInstall> installs, CancellationToken ct = default) =>
        Task.CompletedTask;

    public string HomeAssistantBaseUrl => "";
    public string HomeAssistantToken => "";
    public string HomeAssistantAssistantName => AssistantName;
    public string HomeAssistantDeviceSummary => "";
    public DateTime? HomeAssistantDeviceSummaryUpdatedAt => null;
    public Task SetHomeAssistantConfigAsync(
        string baseUrl, string token, string assistantName, CancellationToken ct = default) =>
        Task.CompletedTask;
    public Task UpdateHomeAssistantDeviceSummaryAsync(string summary, CancellationToken ct = default) =>
        Task.CompletedTask;

    public string AssistantName => KeyStoreDefaults.DefaultAssistantName;
    public Task SetAssistantNameAsync(string name, CancellationToken ct = default) => Task.CompletedTask;
}
