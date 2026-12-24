using App.Contracts;
using App.Core.Chat;
using App.Core.Cloud;
using App.Core.Lemonade;
using App.Core.Storage;
using Microsoft.Extensions.AI;
using OpenAI;
using System.ClientModel;
using System.Net.Http.Json;

namespace App.Shared.Services;

/// <summary>
/// Client-side model catalog: local keys, Ollama config, and server-proxied providers.
/// </summary>
public sealed class ChatModelCatalogService : IChatModelCatalog
{
    private readonly IKeyStore _keyStore;
    private readonly HttpClient _proxyHttp;
    private List<ProxiedProviderContracts.ProxiedProviderDto> _proxiedProviders = new();

    public ChatModelCatalogService(IKeyStore keyStore, HttpClient proxyHttp)
    {
        _keyStore = keyStore;
        _proxyHttp = proxyHttp;
    }

    public IReadOnlyList<ProxiedProviderContracts.ProxiedProviderDto> ProxiedProviders => _proxiedProviders;

    public IChatClient GetChatClientForModel(string modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId))
            throw new ArgumentException("Model ID is required.", nameof(modelId));

        if (modelId.StartsWith("ollama/"))
        {
            var ollamaModel = modelId.Split('/', 2)[1];
            var baseUrl = _keyStore.OllamaBaseUrl.TrimEnd('/') + "/v1/";
            var credential = new ApiKeyCredential("ollama");
            var options = new OpenAIClientOptions { Endpoint = new Uri(baseUrl) };
            var rootClient = new OpenAIClient(credential, options);
            var chatClient = rootClient.GetChatClient(ollamaModel);
            return chatClient.AsIChatClient();
        }

        if (modelId.StartsWith("lemonade/", StringComparison.OrdinalIgnoreCase))
        {
            if (!_keyStore.IsLemonadeConfigured)
                throw new InvalidOperationException(
                    "Lemonade is not configured. Open the Lemonade page and enter a Base URL.");
            var lemonadeModel = modelId.Split('/', 2)[1];
            var baseUrl = _keyStore.LemonadeBaseUrl.TrimEnd('/') + "/v1/";
            var configuredKey = _keyStore.LemonadeApiKey;
            if (!string.IsNullOrWhiteSpace(configuredKey))
                LemonadeModelCatalogResolver.EnsureApiKeyTransportAllowed(baseUrl, configuredKey);
            var lemonadeKey = string.IsNullOrWhiteSpace(configuredKey)
                ? "lemonade"
                : configuredKey!;
            var lemonadeCredential = new ApiKeyCredential(lemonadeKey);
            var lemonadeOptions = new OpenAIClientOptions { Endpoint = new Uri(baseUrl) };
            var lemonadeRoot = new OpenAIClient(lemonadeCredential, lemonadeOptions);
            var lemonadeChat = lemonadeRoot.GetChatClient(lemonadeModel);
            return lemonadeChat.AsIChatClient();
        }

        var proxied = TryGetProxiedModel(modelId);
        if (proxied.HasValue)
        {
            var (provider, model) = proxied.Value;
            return new ServerProxyChatClient(_proxyHttp, provider.Id, model.Id);
        }

        if (CloudModelId.TryParse(modelId, out var cloudProviderId, out var cloudModelName))
        {
            var cloud = _keyStore.GetCloudProvider(cloudProviderId)
                ?? throw new InvalidOperationException($"Unknown cloud provider '{cloudProviderId}'. Add one in Cloud providers.");
            if (string.IsNullOrWhiteSpace(cloud.ApiKey))
                throw new InvalidOperationException($"No API key configured for '{cloud.DisplayName}'. Add one in Cloud providers.");

            var origin = CloudModelCatalogResolver.NormalizeBaseUrl(cloud.BaseUrl);
            if (string.IsNullOrWhiteSpace(origin))
                throw new InvalidOperationException($"Cloud provider '{cloud.DisplayName}' has no base URL.");

            var credential2 = new ApiKeyCredential(cloud.ApiKey);
            var clientOptions = new OpenAIClientOptions { Endpoint = new Uri(origin.TrimEnd('/') + "/") };
            var rootClient2 = new OpenAIClient(credential2, clientOptions);
            return rootClient2.GetChatClient(cloudModelName).AsIChatClient();
        }

        throw new InvalidOperationException($"Unknown model '{modelId}'.");
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));

            var response = await _proxyHttp.GetFromJsonAsync<ProxiedProviderContracts.ProxyProvidersResponse>(
                "/api/proxy/providers", timeoutCts.Token);
            _proxiedProviders = response?.Providers ?? new List<ProxiedProviderContracts.ProxiedProviderDto>();
            var modelCount = _proxiedProviders.Sum(p => p.Models.Count);
            Console.WriteLine($"[ChatModelCatalog] Loaded {_proxiedProviders.Count} proxied provider(s), {modelCount} model(s).");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ChatModelCatalog] Failed to load proxied providers: {ex.Message}");
            _proxiedProviders = new List<ProxiedProviderContracts.ProxiedProviderDto>();
        }
    }

    public List<ChatModelInfo> GetAvailableModels()
    {
        var result = new List<ChatModelInfo>();

        foreach (var settings in _keyStore.OllamaModelSettingsList)
        {
            var label = string.IsNullOrWhiteSpace(settings.Label) ? settings.Name : settings.Label;
            result.Add(new ChatModelInfo(
                $"ollama/{settings.Name}",
                $"{label} (Ollama)",
                "🦙",
                "ollama",
                "Ollama",
                SupportsTools: settings.SupportsTools,
                SupportsVision: settings.SupportsVision,
                ContextSize: settings.ContextSize,
                IsOllamaBackend: true,
                MaxOutputTokens: settings.MaxOutputTokens,
                SupportsReasoning: settings.SupportsReasoning,
                KnowledgeCutoff: settings.KnowledgeCutoff));
        }

        // Unconfigured Lemonade has no server to call; keep its cached models out of the picker.
        IReadOnlyList<LemonadeModelSettings> lemonadeModels = _keyStore.IsLemonadeConfigured
            ? _keyStore.LemonadeModelSettingsList
            : Array.Empty<LemonadeModelSettings>();
        foreach (var settings in lemonadeModels)
        {
            var label = string.IsNullOrWhiteSpace(settings.Label) ? settings.Name : settings.Label;

            // Pure modality models (TTS/STT/embeddings/rerank) stay off the chat picker.
            // Image models ARE listed so users can pick them and type a prompt to generate.
            if (!settings.IsChatEligible && !settings.IsImage)
                continue;

            if ((settings.IsImage || settings.IsEdit) && !settings.IsChatEligible)
            {
                var kind = settings.IsEdit && settings.IsImage
                    ? "Image+Edit"
                    : settings.IsEdit
                        ? "Edit"
                        : "Image";
                result.Add(new ChatModelInfo(
                    $"lemonade/{settings.Name}",
                    $"{label} ({kind})",
                    "🎨",
                    "lemonade",
                    "Lemonade",
                    SupportsTools: false,
                    SupportsVision: false,
                    SupportsChat: false,
                    SupportsImage: true,
                    IsLemonadeBackend: true,
                    IsImageGeneration: true,
                    SupportsImageEdit: settings.IsEdit));
                continue;
            }

            var suffix = settings.IsOmniCollection ? " (Lemonade Omni)" : " (Lemonade)";
            result.Add(new ChatModelInfo(
                $"lemonade/{settings.Name}",
                label + suffix,
                settings.IsOmniCollection ? "🍋✨" : "🍋",
                "lemonade",
                "Lemonade",
                SupportsTools: settings.SupportsTools,
                SupportsVision: settings.SupportsVision,
                SupportsChat: settings.IsChatEligible,
                SupportsImage: settings.IsImage,
                SupportsTts: settings.IsTts,
                SupportsStt: settings.IsTranscription,
                ContextSize: settings.ContextSize,
                IsOmniCollection: settings.IsOmniCollection,
                IsLemonadeBackend: true,
                MaxOutputTokens: settings.MaxOutputTokens,
                SupportsReasoning: settings.SupportsReasoning,
                KnowledgeCutoff: settings.KnowledgeCutoff));
        }

        foreach (var provider in _keyStore.CloudProviders)
        {
            if (string.IsNullOrWhiteSpace(provider.ApiKey))
                continue;

            foreach (var m in provider.Models)
            {
                if (!m.IsAdded)
                    continue;

                if (!m.IsChatEligible && !m.IsImage)
                    continue;

                if ((m.IsImage || m.IsEdit) && !m.IsChatEligible)
                {
                    var kind = m.IsEdit && m.IsImage
                        ? "Image+Edit"
                        : m.IsEdit
                            ? "Edit"
                            : "Image";
                    var label = string.IsNullOrWhiteSpace(m.Label) ? m.Name : m.Label;
                    result.Add(new ChatModelInfo(
                        CloudModelId.Format(provider.Id, m.Name),
                        $"{label} ({kind})",
                        "🎨",
                        provider.Id,
                        provider.DisplayName,
                        SupportsTools: false,
                        SupportsVision: false,
                        SupportsChat: false,
                        SupportsImage: true,
                        IsImageGeneration: true,
                        SupportsImageEdit: m.IsEdit));
                    continue;
                }

                var chatLabel = string.IsNullOrWhiteSpace(m.Label) ? m.Name : m.Label;
                result.Add(new ChatModelInfo(
                    CloudModelId.Format(provider.Id, m.Name),
                    chatLabel,
                    "☁",
                    provider.Id,
                    provider.DisplayName,
                    SupportsTools: m.SupportsTools,
                    SupportsVision: m.SupportsVision,
                    SupportsChat: m.IsChatEligible,
                    SupportsImage: m.IsImage,
                    SupportsTts: m.IsTts,
                    SupportsStt: m.IsTranscription,
                    ContextSize: m.ContextSize,
                    MaxOutputTokens: m.MaxOutputTokens,
                    SupportsReasoning: m.SupportsReasoning,
                    KnowledgeCutoff: m.KnowledgeCutoff,
                    CostInputPer1M: m.CostInputPer1M,
                    CostOutputPer1M: m.CostOutputPer1M));
            }
        }

        foreach (var provider in _proxiedProviders)
        {
            var isOllamaBackend = string.Equals(provider.Type, "Ollama", StringComparison.OrdinalIgnoreCase);
            foreach (var m in provider.Models)
            {
                result.Add(new ChatModelInfo(
                    m.Id, m.Label, m.Icon, provider.Id, provider.DisplayName,
                    SupportsTools: m.SupportsTools,
                    SupportsVision: m.SupportsVision,
                    IsOllamaBackend: isOllamaBackend,
                    VisionProxyModelId: provider.VisionProxyModelId,
                    IsRouterOnly: m.IsRouterOnly));
            }
        }

        return result;
    }

    public string? GetConfiguredDefaultModelId(IReadOnlyList<ChatModelInfo> availableModels)
    {
        foreach (var provider in _proxiedProviders)
        {
            if (string.IsNullOrWhiteSpace(provider.DefaultModel))
                continue;

            var defaultId = provider.DefaultModel.Trim();
            if (availableModels.Any(m => !m.IsRouterOnly && string.Equals(m.Id, defaultId, StringComparison.OrdinalIgnoreCase)))
                return defaultId;
        }

        return null;
    }

    public string? GetProxiedVisionProxyModelId(string modelId)
    {
        var match = TryGetProxiedModel(modelId);
        return match?.Provider.VisionProxyModelId;
    }

    public bool IsProxiedModel(string modelId) => TryGetProxiedModel(modelId).HasValue;

    private (ProxiedProviderContracts.ProxiedProviderDto Provider, ProxiedProviderContracts.ProxiedModelDto Model)? TryGetProxiedModel(string modelId)
    {
        foreach (var provider in _proxiedProviders)
        {
            var model = provider.Models.FirstOrDefault(m => string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase));
            if (model != null)
                return (provider, model);
        }

        return null;
    }
}