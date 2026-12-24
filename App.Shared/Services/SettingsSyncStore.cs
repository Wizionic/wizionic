using System.Text.Json;
using App.Core.Connectors;
using App.Core.Lemonade;
using App.Core.Skills;
using App.Core.Storage;
using App.Core.Sync;
using App.Core.Tools;
using App.Core.UI;
using Microsoft.JSInterop;

namespace App.Shared.Services;

/// <summary>
/// Exports/imports settings categories for WebRTC sync.
/// Appearance uses ThemeService + NavLayout; other categories use <see cref="IKeyStore"/>.
/// </summary>
public sealed class SettingsSyncStore : ISettingsSyncStore
{
    private const string TsPrefix = "app-settings-ts-";
    private const string AppearanceBlobKey = "app-settings-appearance";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IKeyStore _keys;
    private readonly ISyncPreferencesStore _prefs;
    private readonly ThemeService? _theme;
    private readonly INavLayoutState? _navLayout;
    private readonly IJSRuntime? _js;
    private readonly ISkillStore? _skills;

    public event Action? OnSettingsChanged;

    public SettingsSyncStore(
        IKeyStore keys,
        ISyncPreferencesStore prefs,
        ThemeService? theme = null,
        INavLayoutState? navLayout = null,
        IJSRuntime? js = null,
        ISkillStore? skills = null)
    {
        _keys = keys;
        _prefs = prefs;
        _theme = theme;
        _navLayout = navLayout;
        _js = js;
        _skills = skills;
    }

    public async Task TouchCategoryAsync(string category, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(category))
            return;

        var ticks = DateTime.UtcNow.Ticks;
        await _prefs.SetStringAsync(TsPrefix + category, ticks.ToString(), ct);

        if (string.Equals(category, SettingsSyncCategory.Appearance, StringComparison.Ordinal))
            await PersistAppearanceBlobAsync(ct);
    }

    public async Task<IReadOnlyList<SyncManifestEntry>> LoadManifestEntriesAsync(
        IEnumerable<string>? categories = null,
        CancellationToken ct = default)
    {
        var list = new List<SyncManifestEntry>();
        var cats = categories?.ToArray() ?? SettingsSyncCategory.All;
        foreach (var cat in cats)
        {
            var payload = await ExportAsync(cat, ct);
            if (payload == null)
                continue;

            list.Add(new SyncManifestEntry(
                payload.Category,
                SettingsSyncCategory.DisplayName(payload.Category),
                payload.UpdatedTicks,
                SyncFingerprint.Compute(payload.DataJson)));
        }

        return list;
    }

    public async Task<SettingsSyncPayload?> ExportAsync(string category, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(category))
            return null;

        await _keys.EnsureLoadedAsync(ct);
        var dataJson = category switch
        {
            SettingsSyncCategory.LocalAi => await ExportLocalAiAsync(ct),
            SettingsSyncCategory.Lemonade => await ExportLemonadeAsync(ct),
            SettingsSyncCategory.CloudProviders => ExportCloudProviders(),
            SettingsSyncCategory.ModelProfiles => ExportModelProfiles(),
            SettingsSyncCategory.HomeAssistant => ExportHomeAssistant(),
            SettingsSyncCategory.Tools => ExportTools(),
            SettingsSyncCategory.SystemPrompt => ExportSystemPrompt(),
            SettingsSyncCategory.Profile => ExportProfile(),
            SettingsSyncCategory.Memories => ExportMemories(),
            SettingsSyncCategory.Appearance => await ExportAppearanceAsync(ct),
            SettingsSyncCategory.Skills => await ExportSkillsAsync(ct),
            _ => null
        };

        if (dataJson == null)
            return null;

        var ticks = await GetTimestampAsync(category, ct);
        if (ticks <= 0)
            ticks = 1; // present but never touched — still offer for first sync

        return new SettingsSyncPayload(category, ticks, dataJson);
    }

    public async Task<bool> ShouldAcceptIncomingAsync(SettingsSyncPayload payload, CancellationToken ct = default)
    {
        if (payload == null || string.IsNullOrWhiteSpace(payload.Category))
            return false;

        var localTicks = await GetTimestampAsync(payload.Category, ct);
        var remoteTicks = payload.UpdatedTicks;

        // Explicit later save always wins. 0/1 means "never saved on that device".
        if (remoteTicks > localTicks)
            return true;

        if (remoteTicks < localTicks)
            return false;

        // Same clock, both never-touched: do not let a peer's factory defaults
        // overwrite a device that already has real Lemonade/Ollama config.
        var local = await ExportAsync(payload.Category, ct);
        if (local == null)
            return true;

        if (string.Equals(local.DataJson, payload.DataJson, StringComparison.Ordinal))
            return false;

        // Equal clock and different data: never let a peer replace real local settings.
        // Only adopt a non-empty remote when the local category is still a default.
        var localSubstantial = HasSubstantialSettings(local.DataJson, payload.Category);
        var remoteSubstantial = HasSubstantialSettings(payload.DataJson, payload.Category);
        return remoteSubstantial && !localSubstantial;
    }

    /// <summary>
    /// True when the blob looks like a user-configured category rather than an empty default.
    /// </summary>
    private bool HasSubstantialSettings(string? dataJson, string category)
    {
        if (string.IsNullOrWhiteSpace(dataJson) || dataJson is "{}" or "[]" or "null")
            return false;

        try
        {
            if (string.Equals(category, SettingsSyncCategory.Lemonade, StringComparison.Ordinal))
            {
                var dto = JsonSerializer.Deserialize<LemonadeSyncDto>(dataJson, JsonOpts);
                if (dto == null) return false;
                var url = LemonadeModelCatalogResolver.NormalizeBaseUrl(dto.BaseUrl);
                if (!string.Equals(url, "http://localhost:13305", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (!string.IsNullOrWhiteSpace(dto.ApiKey)) return true;
                return dto.Models is { Count: > 0 };
            }

            if (string.Equals(category, SettingsSyncCategory.LocalAi, StringComparison.Ordinal))
            {
                var dto = JsonSerializer.Deserialize<LocalAiSyncDto>(dataJson, JsonOpts);
                if (dto == null) return false;
                var url = (dto.BaseUrl ?? "").Trim().TrimEnd('/');
                if (!string.IsNullOrWhiteSpace(url)
                    && !string.Equals(url, "http://localhost:11434", StringComparison.OrdinalIgnoreCase))
                    return true;
                return dto.Models is { Count: > 0 };
            }
        }
        catch
        {
            // Fall through to length heuristic.
        }

        return dataJson.Length > 120;
    }

    public async Task ApplyAsync(SettingsSyncPayload payload, CancellationToken ct = default)
    {
        if (payload == null || string.IsNullOrWhiteSpace(payload.Category))
            return;

        await _keys.EnsureLoadedAsync(ct);

        switch (payload.Category)
        {
            case SettingsSyncCategory.LocalAi:
                await ApplyLocalAiAsync(payload.DataJson, ct);
                break;
            case SettingsSyncCategory.Lemonade:
                await ApplyLemonadeAsync(payload.DataJson, ct);
                break;
            case SettingsSyncCategory.CloudProviders:
                await ApplyCloudProvidersAsync(payload.DataJson, ct);
                break;
            case SettingsSyncCategory.ModelProfiles:
                await ApplyModelProfilesAsync(payload.DataJson, ct);
                break;
            case SettingsSyncCategory.HomeAssistant:
                await ApplyHomeAssistantAsync(payload.DataJson, ct);
                break;
            case SettingsSyncCategory.Tools:
                await ApplyToolsAsync(payload.DataJson, ct);
                break;
            case SettingsSyncCategory.SystemPrompt:
                await ApplySystemPromptAsync(payload.DataJson, ct);
                break;
            case SettingsSyncCategory.Profile:
                await ApplyProfileAsync(payload.DataJson, ct);
                break;
            case SettingsSyncCategory.Memories:
                await ApplyMemoriesAsync(payload.DataJson, ct);
                break;
            case SettingsSyncCategory.Appearance:
                await ApplyAppearanceAsync(payload.DataJson, ct);
                break;
            case SettingsSyncCategory.Skills:
                await ApplySkillsAsync(payload.DataJson, ct);
                break;
            default:
                return;
        }

        await _prefs.SetStringAsync(TsPrefix + payload.Category, payload.UpdatedTicks.ToString(), ct);
        OnSettingsChanged?.Invoke();
    }

    private async Task<long> GetTimestampAsync(string category, CancellationToken ct)
    {
        var raw = await _prefs.GetStringAsync(TsPrefix + category, ct);
        return long.TryParse(raw, out var ticks) ? ticks : 0;
    }

    // --- Export helpers ---

    private Task<string> ExportLocalAiAsync(CancellationToken ct)
    {
        var dto = new LocalAiSyncDto(
            _keys.OllamaBaseUrl,
            _keys.OllamaModelSettingsList.ToList());
        return Task.FromResult(JsonSerializer.Serialize(dto, JsonOpts));
    }

    private Task<string> ExportLemonadeAsync(CancellationToken ct)
    {
        var dto = new LemonadeSyncDto(
            _keys.LemonadeBaseUrl,
            _keys.LemonadeApiKey,
            _keys.LemonadeModelSettingsList.ToList(),
            _keys.LemonadeDefaultImageModel,
            _keys.LemonadeDefaultEditModel,
            _keys.LemonadeDefaultTtsModel,
            _keys.LemonadeDefaultSttModel,
            _keys.LemonadeDefaultVoice);
        return Task.FromResult(JsonSerializer.Serialize(dto, JsonOpts));
    }

    private string ExportModelProfiles()
    {
        var dto = new ModelProfilesSyncDto(
            _keys.ActiveModelProfileId,
            _keys.ModelProfiles.Select(p => p.Clone()).ToList());
        return JsonSerializer.Serialize(dto, JsonOpts);
    }

    private string ExportCloudProviders()
    {
        var dto = new CloudProvidersSyncDto(_keys.CloudProviders.Select(p => p.Clone()).ToList());
        return JsonSerializer.Serialize(dto, JsonOpts);
    }

    private string ExportHomeAssistant()
    {
        var dto = new HomeAssistantSyncDto(
            _keys.HomeAssistantBaseUrl,
            _keys.HomeAssistantToken,
            _keys.HomeAssistantAssistantName);
        return JsonSerializer.Serialize(dto, JsonOpts);
    }

    private string ExportTools()
    {
        var oauth = _keys.GetOAuthConnectors()
            .Select(c => new OAuthConnectorSyncDto(
                c.ConnectorId,
                c.Enabled,
                c.ConnectedAtUtc,
                c.AccountLabel ?? c.Tokens?.AccountLabel,
                c.Tokens is null
                    ? null
                    : new OAuthTokenSyncDto(
                        c.Tokens.AccessToken,
                        c.Tokens.RefreshToken,
                        c.Tokens.ExpiresAtUtc,
                        c.Tokens.TokenType,
                        c.Tokens.Scope,
                        c.Tokens.AccountLabel)))
            .ToList();

        var dto = new ToolsSyncDto(
            _keys.EnabledMcpServerNames.ToList(),
            _keys.GetAllMcpTokens().ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase),
            _keys.GetCustomConnectors().ToList(),
            oauth,
            _keys.DisabledBuiltinToolIds.ToList(),
            _keys.BuiltinToolsConfigured,
            _keys.WebSearchProvider.ToString(),
            _keys.CustomSearchUrl,
            _keys.CustomSearchApiKey);
        return JsonSerializer.Serialize(dto, JsonOpts);
    }

    private string ExportSystemPrompt()
    {
        var dto = new SystemPromptSyncDto(
            _keys.HasCustomInstructions,
            _keys.HasCustomInstructions ? _keys.GetCustomInstructions() : null);
        return JsonSerializer.Serialize(dto, JsonOpts);
    }

    private string ExportProfile()
    {
        var p = _keys.GetUserProfile();
        return JsonSerializer.Serialize(p, JsonOpts);
    }

    private string ExportMemories()
    {
        return JsonSerializer.Serialize(_keys.GetMemories().ToList(), JsonOpts);
    }

    private async Task<string?> ExportSkillsAsync(CancellationToken ct)
    {
        if (_skills is null) return null;
        await _skills.LoadAsync(ct);
        var list = _skills.List()
            .Select(s => new SkillSyncDto(
                s.Id, s.Name, s.Markdown, s.Enabled, s.UpdatedAtUtc, s.EditPolicy, s.LiveRevision))
            .ToList();
        return JsonSerializer.Serialize(list, JsonOpts);
    }

    private async Task ApplySkillsAsync(string dataJson, CancellationToken ct)
    {
        if (_skills is null) return;
        var list = JsonSerializer.Deserialize<List<SkillSyncDto>>(dataJson, JsonOpts);
        if (list is null) return;
        var records = list
            .Where(s => !string.IsNullOrWhiteSpace(s.Markdown))
            .Select(s => new SkillRecord
            {
                Id = string.IsNullOrWhiteSpace(s.Id) ? (s.Name ?? "") : s.Id!,
                Name = s.Name ?? "",
                Markdown = s.Markdown!,
                Enabled = s.Enabled,
                UpdatedAtUtc = s.UpdatedAtUtc ?? DateTimeOffset.UtcNow,
                EditPolicy = SkillEditPolicy.NormalizeLegacy(s.EditPolicy),
                LiveRevision = s.LiveRevision
            })
            .ToList();
        await _skills.ReplaceAllAsync(records, ct);
    }

    private async Task<string> ExportAppearanceAsync(CancellationToken ct)
    {
        var blob = await _prefs.GetStringAsync(AppearanceBlobKey, ct);
        if (!string.IsNullOrWhiteSpace(blob))
        {
            // Older blobs predate MarkdownTheme. Merge current values so an
            // upgraded device still exports a complete appearance payload.
            try
            {
                var cached = JsonSerializer.Deserialize<AppearanceSyncDto>(blob, JsonOpts);
                if (cached != null)
                {
                    var merged = cached with
                    {
                        MarkdownLightTheme = string.IsNullOrWhiteSpace(cached.MarkdownLightTheme)
                            ? (_theme?.MarkdownLightTheme ?? ThemeService.DefaultMarkdownLightThemeId)
                            : cached.MarkdownLightTheme,
                        MarkdownDarkTheme = string.IsNullOrWhiteSpace(cached.MarkdownDarkTheme)
                            ? (_theme?.MarkdownDarkTheme ?? ThemeService.DefaultMarkdownDarkThemeId)
                            : cached.MarkdownDarkTheme
                    };
                    return JsonSerializer.Serialize(merged, JsonOpts);
                }
            }
            catch
            {
                // Fall through to the raw blob.
            }
            return blob;
        }

        var theme = _theme?.Theme ?? ThemeService.DefaultThemeId;
        var nav = _navLayout?.Mode.ToString().ToLowerInvariant() ?? "top";
        var dto = new AppearanceSyncDto(
            theme,
            nav,
            _theme?.MarkdownLightTheme ?? ThemeService.DefaultMarkdownLightThemeId,
            _theme?.MarkdownDarkTheme ?? ThemeService.DefaultMarkdownDarkThemeId);
        return JsonSerializer.Serialize(dto, JsonOpts);
    }

    private async Task PersistAppearanceBlobAsync(CancellationToken ct)
    {
        var theme = _theme?.Theme ?? ThemeService.DefaultThemeId;
        var nav = _navLayout?.Mode.ToString().ToLowerInvariant() ?? "top";
        var dto = new AppearanceSyncDto(
            theme,
            nav,
            _theme?.MarkdownLightTheme ?? ThemeService.DefaultMarkdownLightThemeId,
            _theme?.MarkdownDarkTheme ?? ThemeService.DefaultMarkdownDarkThemeId);
        var json = JsonSerializer.Serialize(dto, JsonOpts);
        await _prefs.SetStringAsync(AppearanceBlobKey, json, ct);
    }

    // --- Apply helpers ---

    private async Task ApplyLocalAiAsync(string dataJson, CancellationToken ct)
    {
        var dto = JsonSerializer.Deserialize<LocalAiSyncDto>(dataJson, JsonOpts);
        if (dto == null) return;

        var localUrl = NormalizeOllamaUrl(_keys.OllamaBaseUrl);
        var incomingUrl = NormalizeOllamaUrl(dto.BaseUrl);
        var adoptUrl = !string.IsNullOrWhiteSpace(dto.BaseUrl)
                       && ShouldAdoptSyncedUrl(dto.BaseUrl, _keys.OllamaBaseUrl, IsLocalOllamaUrl);
        if (adoptUrl)
            await _keys.SetOllamaBaseUrlAsync(dto.BaseUrl!, ct);

        var effectiveUrl = adoptUrl ? incomingUrl : localUrl;
        // localhost is this device's server. Model lists from another device's local
        // server are not interchangeable, even when both URLs read as "localhost".
        var sameServer = !string.IsNullOrEmpty(incomingUrl)
                         && string.Equals(effectiveUrl, incomingUrl, StringComparison.OrdinalIgnoreCase)
                         && !IsLocalOllamaUrl(effectiveUrl);
        var serverChanged = adoptUrl && !string.Equals(localUrl, incomingUrl, StringComparison.OrdinalIgnoreCase);

        if (!(sameServer || adoptUrl))
        {
            SyncDebugLog.Info($"[Ollama] settings sync ignored server-scoped models (local={localUrl}, peer={incomingUrl}).");
            return;
        }

        if (dto.Models is not { Count: > 0 })
        {
            if (serverChanged)
            {
                // The adopted server is different; the previous server's catalog is stale.
                await _keys.SetOllamaModelsAsync(new List<string>(), ct);
                SyncDebugLog.Info("[Ollama] settings sync adopted a new server with no model list; old catalog cleared.");
            }
            else
            {
                SyncDebugLog.Info("[Ollama] settings sync kept the local model list (peer sent none).");
            }
            return;
        }

        // Same server: merge by name so a partial peer catalog cannot drop local models.
        // A different adopted server: its list replaces the old server's stale entries.
        var merged = serverChanged
            ? new Dictionary<string, OllamaModelSettings>(StringComparer.OrdinalIgnoreCase)
            : _keys.OllamaModelSettingsList
                .Where(m => !string.IsNullOrWhiteSpace(m.Name))
                .ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var model in dto.Models.Where(m => !string.IsNullOrWhiteSpace(m.Name)))
            merged[model.Name.Trim()] = model;

        await _keys.SetOllamaModelsAsync(
            merged.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(), ct);
        foreach (var model in merged.Values)
            await _keys.SaveOllamaModelSettingsAsync(model, ct);
    }

    private async Task ApplyLemonadeAsync(string dataJson, CancellationToken ct)
    {
        var dto = JsonSerializer.Deserialize<LemonadeSyncDto>(dataJson, JsonOpts);
        if (dto == null) return;

        var localUrl = NormalizeLemonadeUrl(_keys.LemonadeBaseUrl);
        var incomingUrl = NormalizeLemonadeUrl(dto.BaseUrl);
        // A cleared local Base URL stays cleared: a peer must not repopulate it.
        // Malformed peer URLs normalize to blank and are ignored.
        var adoptUrl = _keys.IsLemonadeConfigured
                       && !string.IsNullOrWhiteSpace(incomingUrl)
                       && ShouldAdoptSyncedUrl(incomingUrl, _keys.LemonadeBaseUrl, IsLocalLemonadeUrl);
        if (adoptUrl)
            await _keys.SetLemonadeBaseUrlAsync(incomingUrl, ct);

        var effectiveUrl = adoptUrl ? incomingUrl : localUrl;
        var sameServer = !string.IsNullOrEmpty(incomingUrl)
                         && string.Equals(effectiveUrl, incomingUrl, StringComparison.OrdinalIgnoreCase)
                         && !IsLocalLemonadeUrl(effectiveUrl);
        var serverChanged = adoptUrl && !string.Equals(localUrl, incomingUrl, StringComparison.OrdinalIgnoreCase);

        // URL, API key, model catalogs, and media defaults all belong to one server.
        // Never let a peer whose Lemonade URL differs wipe this device's configuration.
        if (!(sameServer || adoptUrl))
        {
            SyncDebugLog.Info($"[Lemonade] settings sync ignored server-scoped data (local={localUrl}, peer={incomingUrl}).");
            return;
        }

        // Secrets are additive: a peer with no key never clears the local key.
        if (!string.IsNullOrWhiteSpace(dto.ApiKey))
        {
            if (LemonadeModelCatalogResolver.TryValidateApiKeyTransport(effectiveUrl, dto.ApiKey, out _))
                await _keys.SetLemonadeApiKeyAsync(dto.ApiKey, ct);
            else
                SyncDebugLog.Info("[Lemonade] settings sync ignored the peer API key for a non-HTTPS remote Base URL.");
        }
        else
            SyncDebugLog.Info("[Lemonade] settings sync kept the local API key (peer sent none).");

        // Merge defaults: blank incoming slots keep the local value.
        await _keys.SetLemonadeModalityDefaultsAsync(
            MergeNullable(dto.DefaultImageModel, _keys.LemonadeDefaultImageModel),
            MergeNullable(dto.DefaultEditModel, _keys.LemonadeDefaultEditModel),
            MergeNullable(dto.DefaultTtsModel, _keys.LemonadeDefaultTtsModel),
            MergeNullable(dto.DefaultSttModel, _keys.LemonadeDefaultSttModel),
            MergeNullable(dto.DefaultVoice, _keys.LemonadeDefaultVoice),
            ct);

        if (dto.Models is not { Count: > 0 })
        {
            if (serverChanged)
            {
                // The adopted server is different; the previous server's catalog is stale.
                await _keys.ReplaceLemonadeModelsAsync(Array.Empty<LemonadeModelSettings>(), ct);
                SyncDebugLog.Info("[Lemonade] settings sync adopted a new server with no model list; old catalog cleared.");
            }
            else
            {
                SyncDebugLog.Info("[Lemonade] settings sync kept the local model list (peer sent none).");
            }
            return;
        }

        // Same server: merge by name instead of replacing, so a partial/stale peer catalog
        // cannot remove models that exist on this device. A different adopted server:
        // replace the old server's stale entries with the peer's list.
        var models = serverChanged
            ? new Dictionary<string, LemonadeModelSettings>(StringComparer.OrdinalIgnoreCase)
            : _keys.LemonadeModelSettingsList
                .Where(m => !string.IsNullOrWhiteSpace(m.Name))
                .ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var model in dto.Models.Where(m => !string.IsNullOrWhiteSpace(m.Name)))
            models[model.Name.Trim()] = model;

        await _keys.ReplaceLemonadeModelsAsync(models.Values.ToList(), ct);
    }

    /// <summary>
    /// Localhost means "this device", so a peer's default URL must not replace a LAN/custom
    /// URL. A peer may still fill in the default when this device has no custom URL yet.
    /// </summary>
    private static bool ShouldAdoptSyncedUrl(
        string incoming, string local, Func<string?, bool> isLocalUrl)
    {
        if (string.IsNullOrWhiteSpace(incoming))
            return false;
        return !isLocalUrl(incoming) || isLocalUrl(local);
    }

    private static bool IsLocalOllamaUrl(string? url)
    {
        var value = (url ?? "").Trim().TrimEnd('/');
        return value.Length == 0
            || string.Equals(value, "http://localhost:11434", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "http://127.0.0.1:11434", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsLocalLemonadeUrl(string? url)
    {
        var value = LemonadeModelCatalogResolver.NormalizeOptionalBaseUrl(url);
        return string.Equals(value, "http://localhost:13305", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "http://127.0.0.1:13305", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeOllamaUrl(string? url) =>
        (url ?? "").Trim().TrimEnd('/');

    private static string NormalizeLemonadeUrl(string? url) =>
        LemonadeModelCatalogResolver.NormalizeOptionalBaseUrl(url);

    /// <summary>Non-empty incoming wins; otherwise keep local. Used for additive settings sync.</summary>
    private static string Merge(string? incoming, string? local) =>
        string.IsNullOrWhiteSpace(incoming) ? (local ?? "") : incoming.Trim();

    private static string? MergeNullable(string? incoming, string? local) =>
        string.IsNullOrWhiteSpace(incoming) ? local : incoming.Trim();

    private async Task ApplyModelProfilesAsync(string dataJson, CancellationToken ct)
    {
        var dto = JsonSerializer.Deserialize<ModelProfilesSyncDto>(dataJson, JsonOpts);
        if (dto?.Profiles is not { Count: > 0 })
        {
            SyncDebugLog.Info("[Model profiles] settings sync kept local profiles (peer sent none).");
            return;
        }

        var known = _keys.ModelProfiles
            .Where(p => !string.IsNullOrWhiteSpace(p.Id))
            .Select(p => p.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var incoming in dto.Profiles.Where(p => !string.IsNullOrWhiteSpace(p.Id)))
        {
            var existing = _keys.GetModelProfile(incoming.Id);
            if (existing is null)
            {
                await _keys.UpsertModelProfileAsync(incoming, ct);
                known.Add(incoming.Id);
                continue;
            }

            // Merge slots: non-empty incoming fields win; blank values keep local slots.
            var merged = existing.Clone();
            merged.Name = Merge(incoming.Name, merged.Name);
            merged.ChatModelId = MergeNullable(incoming.ChatModelId, merged.ChatModelId);
            merged.RoutingModelId = MergeNullable(incoming.RoutingModelId, merged.RoutingModelId);
            merged.ImageModelId = MergeNullable(incoming.ImageModelId, merged.ImageModelId);
            merged.EditModelId = MergeNullable(incoming.EditModelId, merged.EditModelId);
            merged.Model3DId = MergeNullable(incoming.Model3DId, merged.Model3DId);
            merged.MusicModelId = MergeNullable(incoming.MusicModelId, merged.MusicModelId);
            merged.SfxModelId = MergeNullable(incoming.SfxModelId, merged.SfxModelId);
            merged.VideoModelId = MergeNullable(incoming.VideoModelId, merged.VideoModelId);
            merged.TtsModelId = MergeNullable(incoming.TtsModelId, merged.TtsModelId);
            merged.SttModelId = MergeNullable(incoming.SttModelId, merged.SttModelId);
            merged.Voice = MergeNullable(incoming.Voice, merged.Voice);
            merged.VisionProxyModelId = MergeNullable(incoming.VisionProxyModelId, merged.VisionProxyModelId);

            await _keys.UpsertModelProfileAsync(merged, ct);
            known.Add(merged.Id);
        }

        if (!string.IsNullOrWhiteSpace(dto.ActiveId) && known.Contains(dto.ActiveId))
            await _keys.SetActiveModelProfileIdAsync(dto.ActiveId, ct);
    }

    private async Task ApplyCloudProvidersAsync(string dataJson, CancellationToken ct)
    {
        var dto = JsonSerializer.Deserialize<CloudProvidersSyncDto>(dataJson, JsonOpts);
        if (dto?.Providers is not { Count: > 0 })
        {
            SyncDebugLog.Info("[Cloud] settings sync kept local providers (peer sent none).");
            return;
        }

        // Merge by provider id; never erase a local API key with a blank peer value,
        // and keep providers that only exist on this device.
        var merged = _keys.CloudProviders
            .Where(p => !string.IsNullOrWhiteSpace(p.Id))
            .ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var incoming in dto.Providers.Where(p => !string.IsNullOrWhiteSpace(p.Id)))
        {
            var copy = incoming.Clone();
            if (merged.TryGetValue(copy.Id, out var existing) && string.IsNullOrWhiteSpace(copy.ApiKey))
                copy.ApiKey = existing.ApiKey;
            merged[copy.Id] = copy;
        }

        await _keys.ReplaceCloudProvidersAsync(merged.Values.ToList(), ct);
    }

    private async Task ApplyHomeAssistantAsync(string dataJson, CancellationToken ct)
    {
        var dto = JsonSerializer.Deserialize<HomeAssistantSyncDto>(dataJson, JsonOpts);
        if (dto == null) return;
        await _keys.SetHomeAssistantConfigAsync(
            Merge(dto.BaseUrl, _keys.HomeAssistantBaseUrl),
            Merge(dto.Token, _keys.HomeAssistantToken),
            Merge(dto.AssistantName, _keys.HomeAssistantAssistantName),
            ct);
    }

    private async Task ApplyToolsAsync(string dataJson, CancellationToken ct)
    {
        var dto = JsonSerializer.Deserialize<ToolsSyncDto>(dataJson, JsonOpts);
        if (dto == null) return;

        if (dto.EnabledServers != null)
            await _keys.SetEnabledMcpServersAsync(dto.EnabledServers, ct);

        if (dto.DisabledBuiltinTools != null)
            await _keys.SetDisabledBuiltinToolIdsAsync(dto.DisabledBuiltinTools, ct);

        if (dto.BuiltinToolsConfigured.HasValue)
            await _keys.SetBuiltinToolsConfiguredAsync(dto.BuiltinToolsConfigured.Value, ct);

        if (!string.IsNullOrWhiteSpace(dto.WebSearchProvider)
            && Enum.TryParse<WebSearchProviderKind>(dto.WebSearchProvider, true, out var searchProvider))
        {
            await _keys.SetWebSearchProviderAsync(searchProvider, ct);
        }

        // Custom search is additive like MCP tokens: a peer that has values shares them;
        // absent fields never clear the local values. Clearing is a local action.
        if (dto.CustomSearchUrl is not null || dto.CustomSearchApiKey is not null)
        {
            await _keys.SetCustomSearchAsync(
                dto.CustomSearchUrl ?? _keys.CustomSearchUrl,
                dto.CustomSearchApiKey ?? _keys.CustomSearchApiKey,
                ct);
        }

        if (dto.Tokens != null)
        {
            foreach (var (name, token) in dto.Tokens)
            {
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(token))
                    continue; // additive: a peer never clears a local MCP token
                await _keys.SetMcpTokenAsync(name, token.Trim(), ct);
            }
        }

        // Custom connectors: add any missing (do not remove local-only without full replace semantics).
        if (dto.CustomConnectors != null)
        {
            var existing = _keys.GetCustomConnectors()
                .Select(c => c.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var c in dto.CustomConnectors)
            {
                if (string.IsNullOrWhiteSpace(c.Name) || string.IsNullOrWhiteSpace(c.ServerUrl))
                    continue;
                if (existing.Contains(c.Name))
                    continue;
                await _keys.AddCustomConnectorAsync(c.Name, c.ServerUrl, ct);
            }
        }

        // OAuth connectors: full replace when remote provides a list (LWW category apply).
        if (dto.OAuthConnectors != null)
        {
            var installs = dto.OAuthConnectors
                .Where(c => c is not null && !string.IsNullOrWhiteSpace(c.ConnectorId))
                .Select(c =>
                {
                    OAuthTokenSet? tokens = null;
                    if (c.Tokens is not null && !string.IsNullOrWhiteSpace(c.Tokens.AccessToken))
                    {
                        tokens = new OAuthTokenSet(
                            c.Tokens.AccessToken,
                            c.Tokens.RefreshToken,
                            c.Tokens.ExpiresAtUtc,
                            c.Tokens.TokenType,
                            c.Tokens.Scope,
                            c.Tokens.AccountLabel ?? c.AccountLabel);
                    }

                    return new OAuthConnectorInstall(
                        c.ConnectorId!.Trim(),
                        c.Enabled,
                        tokens,
                        c.ConnectedAtUtc,
                        c.AccountLabel ?? tokens?.AccountLabel);
                })
                .ToList();

            await _keys.ReplaceOAuthConnectorsAsync(installs, ct);
        }
    }

    private async Task ApplySystemPromptAsync(string dataJson, CancellationToken ct)
    {
        var dto = JsonSerializer.Deserialize<SystemPromptSyncDto>(dataJson, JsonOpts);
        if (dto == null) return;

        if (dto.IsCustomized)
        {
            var migrated = KeyStoreDefaults.MigrateStoredSystemPrompt(dto.Prompt);
            if (string.IsNullOrEmpty(migrated))
                await _keys.ResetCustomInstructionsAsync(ct);
            else
                await _keys.SetCustomInstructionsAsync(migrated, ct);
        }
        else
            await _keys.ResetCustomInstructionsAsync(ct);
    }

    private async Task ApplyProfileAsync(string dataJson, CancellationToken ct)
    {
        var profile = JsonSerializer.Deserialize<UserProfileSettings>(dataJson, JsonOpts);
        if (profile == null) return;
        await _keys.SetUserProfileAsync(profile, ct);
    }

    private async Task ApplyMemoriesAsync(string dataJson, CancellationToken ct)
    {
        var remote = JsonSerializer.Deserialize<List<UserMemory>>(dataJson, JsonOpts);
        if (remote == null) return;

        // Full replace of memory list to match remote LWW snapshot.
        await _keys.ClearMemoriesAsync(ct);
        foreach (var m in remote.OrderBy(x => x.CreatedAtUtc))
        {
            if (string.IsNullOrWhiteSpace(m.Text)) continue;
            await _keys.AddMemoryAsync(m.Text, ct);
        }
    }

    private async Task ApplyAppearanceAsync(string dataJson, CancellationToken ct)
    {
        await _prefs.SetStringAsync(AppearanceBlobKey, dataJson, ct);
        var dto = JsonSerializer.Deserialize<AppearanceSyncDto>(dataJson, JsonOpts);
        if (dto == null || _js == null)
            return;

        try
        {
            if (_theme != null && !string.IsNullOrWhiteSpace(dto.Theme))
                await _theme.SetThemeAsync(dto.Theme, _js, ct);

            if (_theme != null && (!string.IsNullOrWhiteSpace(dto.MarkdownLightTheme)
                                   || !string.IsNullOrWhiteSpace(dto.MarkdownDarkTheme)))
            {
                await _theme.SetMarkdownThemesAsync(dto.MarkdownLightTheme, dto.MarkdownDarkTheme, _js, ct);
            }

            if (_navLayout != null && !string.IsNullOrWhiteSpace(dto.NavLayout))
            {
                var mode = Enum.TryParse<NavLayoutMode>(dto.NavLayout, ignoreCase: true, out var parsed)
                    ? parsed
                    : NavLayoutMode.Top;
                await _navLayout.SetModeAsync(mode, _js, ct);
            }
        }
        catch (Exception ex)
        {
            // Blazor Hybrid can throw when appearance JS runs off the WebView dispatcher
            // (e.g. a DataChannel callback). The blob is already persisted.
            SyncDebugLog.Info($"Appearance JS apply skipped: {ex.Message}");
        }
    }

    // --- DTOs ---

    private sealed record LocalAiSyncDto(
        string? BaseUrl,
        List<OllamaModelSettings>? Models);

    private sealed record LemonadeSyncDto(
        string? BaseUrl,
        string? ApiKey,
        List<LemonadeModelSettings>? Models,
        string? DefaultImageModel,
        string? DefaultEditModel,
        string? DefaultTtsModel,
        string? DefaultSttModel,
        string? DefaultVoice);

    private sealed record ModelProfilesSyncDto(string? ActiveId, List<ModelProfile>? Profiles);

    private sealed record CloudProvidersSyncDto(List<CloudProviderConfig>? Providers);

    private sealed record HomeAssistantSyncDto(string? BaseUrl, string? Token, string? AssistantName);

    private sealed record ToolsSyncDto(
        List<string>? EnabledServers,
        Dictionary<string, string>? Tokens,
        List<CustomMcpConnector>? CustomConnectors,
        List<OAuthConnectorSyncDto>? OAuthConnectors = null,
        List<string>? DisabledBuiltinTools = null,
        bool? BuiltinToolsConfigured = null,
        string? WebSearchProvider = null,
        string? CustomSearchUrl = null,
        string? CustomSearchApiKey = null);

    private sealed record OAuthConnectorSyncDto(
        string? ConnectorId,
        bool Enabled,
        DateTimeOffset? ConnectedAtUtc,
        string? AccountLabel,
        OAuthTokenSyncDto? Tokens);

    private sealed record OAuthTokenSyncDto(
        string? AccessToken,
        string? RefreshToken,
        DateTimeOffset? ExpiresAtUtc,
        string? TokenType,
        string? Scope,
        string? AccountLabel);

    private sealed record SystemPromptSyncDto(bool IsCustomized, string? Prompt);

    private sealed record AppearanceSyncDto(
        string Theme,
        string NavLayout,
        string? MarkdownLightTheme = null,
        string? MarkdownDarkTheme = null);

    private sealed record SkillSyncDto(
        string? Id,
        string? Name,
        string? Markdown,
        bool Enabled,
        DateTimeOffset? UpdatedAtUtc,
        string? EditPolicy = null,
        int LiveRevision = 0);
}
