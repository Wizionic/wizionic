using System.Text;
using System.Text.Json;
using App.Core.Auth;
using App.Core.Memory;
using App.Core.Storage;
using App.Shared.Services.Help;
using Microsoft.Extensions.DependencyInjection;

namespace App.Shared.Services.Memory;

/// <summary>
/// User-facing memory operations: encrypted CRUD, manual + legacy migration, hybrid local
/// recall for chat prompts, and transparent Markdown/JSON export + import.
/// </summary>
public sealed class MemoryService : IMemoryService
{
    private readonly IMemoryStore _store;
    private readonly IKeyStore _keys;
    private readonly IAuthService _auth;
    private readonly HelpEmbeddingClient _embed;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private bool _initialized;

    public MemoryService(
        IMemoryStore store,
        IKeyStore keys,
        IAuthService auth,
        HelpEmbeddingClient embed,
        IServiceScopeFactory scopeFactory)
    {
        _store = store;
        _keys = keys;
        _auth = auth;
        _embed = embed;
        _scopeFactory = scopeFactory;
        _store.Changed += () => Changed?.Invoke();
    }

    public event Action? Changed;

    public MemorySettings GetSettings() => _keys.GetMemorySettings();

    public Task SaveSettingsAsync(MemorySettings settings, CancellationToken ct = default) =>
        _keys.SetMemorySettingsAsync(settings, ct);

    private async Task EnsureInitializedAsync(CancellationToken ct)
    {
        if (_initialized || !_auth.IsAuthenticated) return;
        await _initGate.WaitAsync(ct);
        try
        {
            if (_initialized || !_auth.IsAuthenticated) return;
            var legacy = _keys.GetMemories();
            if (legacy.Count > 0)
            {
                var existing = await _store.LoadAsync(ct);
                var seen = existing.Select(e => MemoryRules.DedupeKey(e.Text)).ToHashSet(StringComparer.Ordinal);
                var now = DateTime.UtcNow;
                foreach (var old in legacy.OrderBy(m => m.CreatedAtUtc))
                {
                    var text = MemoryRules.NormalizeText(old.Text);
                    if (text.Length < 3 || !seen.Add(MemoryRules.DedupeKey(text))) continue;
                    var entry = new MemoryEntry
                    {
                        Id = MemoryIds.NewId(),
                        Scope = MemoryScopes.Global,
                        Kind = MemoryKinds.Fact,
                        Text = text,
                        Status = MemoryStatuses.Active,
                        Pinned = true,
                        Sensitive = MemoryRules.LooksSensitive(text),
                        Origin = MemoryOrigins.Manual,
                        CreatedAtUtc = old.CreatedAtUtc == default ? now : old.CreatedAtUtc,
                        UpdatedAtUtc = old.CreatedAtUtc == default ? now : old.CreatedAtUtc
                    };
                    await _store.SaveAsync(entry, ct);
                    _ = EmbedInBackgroundAsync(entry);
                }
                await _keys.ClearMemoriesAsync(ct);
            }
            _initialized = true;
        }
        catch
        {
            // Leave _initialized false; a later call retries (e.g. after sign-in finishes).
        }
        finally
        {
            _initGate.Release();
        }
    }

    public async Task<List<MemoryEntry>> LoadAsync(CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct);
        return await _store.LoadAsync(ct);
    }

    public async Task<MemoryEntry> AddAsync(
        string text,
        string kind = MemoryKinds.Fact,
        string scope = MemoryScopes.Global,
        bool pinned = false,
        bool sensitive = false,
        string origin = MemoryOrigins.Manual,
        CancellationToken ct = default,
        string? sourceConversationId = null,
        string? sourceMessageId = null,
        string? sourceExcerpt = null,
        string? extractorModelId = null,
        string? subjectKey = null,
        double? confidence = null,
        DateTime? validUntilUtc = null)
    {
        var normalized = MemoryRules.NormalizeText(text);
        if (normalized.Length < 2)
            throw new ArgumentException("Memory text is required.");
        if (MemoryRules.LooksLikeSecret(normalized))
            throw new InvalidOperationException("Secrets and account numbers cannot be saved as memories.");

        await EnsureInitializedAsync(ct);
        var now = DateTime.UtcNow;
        var entry = new MemoryEntry
        {
            Id = MemoryIds.NewId(),
            Scope = MemoryScopes.Normalize(scope),
            Kind = MemoryKinds.Normalize(kind),
            Text = normalized,
            Status = MemoryStatuses.Active,
            Pinned = pinned,
            Sensitive = sensitive || MemoryRules.LooksSensitive(normalized),
            Origin = MemoryOrigins.Normalize(origin),
            SubjectKey = string.IsNullOrWhiteSpace(subjectKey) ? null : MemoryRules.NormalizeSubjectKey(subjectKey),
            SourceConversationId = string.IsNullOrWhiteSpace(sourceConversationId) ? null : sourceConversationId,
            SourceMessageId = string.IsNullOrWhiteSpace(sourceMessageId) ? null : sourceMessageId,
            SourceExcerpt = string.IsNullOrWhiteSpace(sourceExcerpt) ? null : MemoryRules.NormalizeText(sourceExcerpt),
            ExtractorModelId = string.IsNullOrWhiteSpace(extractorModelId) ? null : extractorModelId,
            Confidence = confidence is null ? null : Math.Clamp(confidence.Value, 0, 1),
            ValidUntilUtc = validUntilUtc?.ToUniversalTime(),
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        await _store.SaveAsync(entry, ct);
        _ = EmbedInBackgroundAsync(entry);
        return entry;
    }

    public async Task UpdateAsync(
        string id,
        string text,
        string kind,
        string scope,
        bool pinned,
        bool sensitive,
        CancellationToken ct = default)
    {
        var normalized = MemoryRules.NormalizeText(text);
        if (normalized.Length < 2)
            throw new ArgumentException("Memory text is required.");
        if (MemoryRules.LooksLikeSecret(normalized))
            throw new InvalidOperationException("Secrets and account numbers cannot be saved as memories.");

        await EnsureInitializedAsync(ct);
        var existing = (await _store.LoadAsync(ct)).FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.Ordinal))
            ?? throw new InvalidOperationException("Memory not found.");
        var updated = existing with
        {
            Text = normalized,
            Kind = MemoryKinds.Normalize(kind),
            Scope = MemoryScopes.Normalize(scope),
            Pinned = pinned,
            Sensitive = sensitive || MemoryRules.LooksSensitive(normalized),
            UpdatedAtUtc = DateTime.UtcNow
        };
        await _store.SaveAsync(updated, ct);
        _ = EmbedInBackgroundAsync(updated);
    }

    public async Task DeleteAsync(string id, CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct);
        await _store.DeleteAsync(id, ct);
    }

    public async Task DeleteAllAsync(CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct);
        var all = await _store.LoadAsync(ct);
        foreach (var entry in all)
            await _store.DeleteAsync(entry.Id, ct);
    }

    public async Task<List<MemoryScopeOption>> GetScopeOptionsAsync(CancellationToken ct = default)
    {
        var result = new List<MemoryScopeOption> { new(MemoryScopes.Global, "Global (all chats)") };
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var projects = scope.ServiceProvider.GetService<ProjectStore>();
            if (projects is not null)
            {
                foreach (var row in (await projects.IndexAsync())
                             .Where(r => ProjectStore.IsProject(r.Id) && !ProjectStore.Deleted(r))
                             .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        var info = await projects.ReadAsync<ProjectInfo>(row.Id);
                        result.Add(new MemoryScopeOption(row.Id, info?.Name ?? "Project"));
                    }
                    catch
                    {
                        // Skip unreadable project.
                    }
                }
            }
        }
        catch
        {
            // Project scope is optional; global scope still works.
        }
        return result;
    }

    public async Task<MemoryPromptResult> BuildPromptBlockAsync(
        string query,
        string? conversationId,
        CancellationToken ct = default)
    {
        try
        {
            var settings = _keys.GetMemorySettings();
            if (!settings.UseInChat) return MemoryPromptResult.Empty;

            await EnsureInitializedAsync(ct);
            var all = await _store.LoadAsync(ct);
            var now = DateTime.UtcNow;
            var projectScope = ProjectStore.ProjectFromChat(conversationId ?? "");
            var useAccountMemory = await MemoryProjectPolicy.UseAccountMemoryAsync(_scopeFactory, projectScope);

            var visible = all
                .Where(e => MemoryRules.IsUsable(e, now, settings.IncludeSensitive))
                .Where(e => MemoryScopes.InScope(e.Scope, projectScope, useAccountMemory))
                .ToList();
            if (visible.Count == 0) return MemoryPromptResult.Empty;

            var core = visible.Where(e => e.Pinned).ToList();
            var candidates = visible.Where(e => !e.Pinned).ToList();
            var retrieved = new List<MemoryEntry>();

            if (candidates.Count > 0 && !string.IsNullOrWhiteSpace(query))
            {
                var queryTokens = MemoryScoring.Tokenize(query);
                var model = _keys.HelpEmbedModelId;
                var vectors = new Dictionary<string, MemoryVector>(StringComparer.Ordinal);
                float[]? queryVector = null;

                if (!string.IsNullOrWhiteSpace(model))
                {
                    try
                    {
                        var toEmbed = new List<MemoryEntry>();
                        foreach (var candidate in candidates)
                        {
                            var vector = await _store.LoadVectorAsync(candidate.Id, ct);
                            if (MemoryScoring.HasCurrentVector(candidate, vector, model))
                                vectors[candidate.Id] = vector!;
                            else
                                toEmbed.Add(candidate);
                        }

                        // Keep the first recall after an import bounded; later turns embed more lazily.
                        foreach (var batch in toEmbed.Take(48).Chunk(16))
                        {
                            var texts = batch.Select(e => e.Text).ToList();
                            var embedded = await _embed.EmbedAsync(model, texts, ct);
                            var count = Math.Min(batch.Length, embedded.Count);
                            for (var i = 0; i < count; i++)
                            {
                                var vector = new MemoryVector(model, MemoryRules.TextHash(batch[i].Text), embedded[i], DateTime.UtcNow);
                                await _store.SaveVectorAsync(batch[i].Id, vector, ct);
                                vectors[batch[i].Id] = vector;
                            }
                        }

                        queryVector = await _embed.EmbedAsync(model, query, ct);
                    }
                    catch
                    {
                        // Local embedding model unavailable: keyword ranking still works.
                        queryVector = null;
                    }
                }

                var hits = MemoryScoring.Select(
                    candidates, queryTokens, vectors, model, queryVector, projectScope,
                    now, settings.IncludeSensitive, maxItems: 6, maxChars: MemoryPromptFormatter.MaxRetrievedChars,
                    useAccountMemory: useAccountMemory);
                retrieved = hits.Select(h => h.Entry).ToList();
            }

            var built = MemoryPromptFormatter.BuildWithUsage(core, retrieved, settings.IncludeSensitive, now);
            if (string.IsNullOrWhiteSpace(built.Block)) return MemoryPromptResult.Empty;
            var coreCount = built.UsedEntries.Count(e => e.Pinned);
            var retrievedCount = built.UsedEntries.Count - coreCount;
            return new MemoryPromptResult(built.Block, coreCount, retrievedCount, built.UsedEntries);
        }
        catch
        {
            return MemoryPromptResult.Empty;
        }
    }

    public async Task<string> ExportMarkdownAsync(bool includeSensitive = false, CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct);
        var entries = await _store.LoadAsync(ct);
        var now = DateTime.UtcNow;
        return MemoryExportFormatter.BuildMarkdown(entries, now, includeSensitive, BuildProfileSection());
    }

    public async Task<string> ExportJsonAsync(bool includeSensitive = false, CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct);
        var entries = await _store.LoadAsync(ct);
        var now = DateTime.UtcNow;
        var file = new MemoryExportFile
        {
            ExportedAtUtc = now,
            Entries = MemoryExportFormatter.ExportEntries(entries, now, includeSensitive)
        };
        return JsonSerializer.Serialize(file, new JsonSerializerOptions { WriteIndented = true });
    }

    public async Task<int> ImportAsync(string content, CancellationToken ct = default)
    {
        var parsed = MemoryImportParser.Parse(content);
        if (parsed.Count == 0) return 0;

        await EnsureInitializedAsync(ct);
        var existing = await _store.LoadAsync(ct);
        var seen = existing.Select(e => MemoryRules.DedupeKey(e.Text)).ToHashSet(StringComparer.Ordinal);
        var now = DateTime.UtcNow;
        var added = 0;
        foreach (var item in parsed)
        {
            var text = MemoryRules.NormalizeText(item.Text);
            if (text.Length < 3 || MemoryRules.LooksLikeSecret(text)) continue;
            var key = MemoryRules.DedupeKey(text);
            if (!seen.Add(key)) continue;

            var entry = new MemoryEntry
            {
                Id = MemoryIds.NewId(),
                Scope = MemoryScopes.Normalize(item.Scope),
                Kind = MemoryKinds.Normalize(item.Kind),
                Text = text,
                Status = MemoryStatuses.Active,
                Pinned = item.Pinned,
                Sensitive = item.Sensitive || MemoryRules.LooksSensitive(text),
                Origin = MemoryOrigins.Import,
                CreatedAtUtc = item.CreatedAtUtc ?? now,
                UpdatedAtUtc = now
            };
            await _store.SaveAsync(entry, ct);
            added++;
        }
        return added;
    }

    private string? BuildProfileSection()
    {
        var sb = new StringBuilder();
        var profile = _keys.GetUserProfile();
        if (profile.CustomizationEnabled)
        {
            var lines = new List<string>();
            if (!string.IsNullOrWhiteSpace(profile.PreferredName))
                lines.Add($"- Call the user: {profile.PreferredName.Trim()}");
            if (!string.IsNullOrWhiteSpace(profile.Occupation))
                lines.Add($"- They do: {profile.Occupation.Trim()}");
            if (lines.Count > 0)
            {
                sb.AppendLine("## About you");
                foreach (var line in lines) sb.AppendLine(line);
                sb.AppendLine();
            }
        }

        var custom = _keys.GetCustomInstructions();
        if (!string.IsNullOrWhiteSpace(custom))
        {
            sb.AppendLine("## Custom instructions");
            foreach (var line in custom.Replace("\r\n", "\n").Split('\n'))
            {
                var trimmed = line.Trim();
                if (trimmed.Length > 0) sb.AppendLine("- " + trimmed);
            }
            sb.AppendLine();
        }

        var result = sb.ToString().Trim();
        return result.Length == 0 ? null : result;
    }

    private async Task EmbedInBackgroundAsync(MemoryEntry entry)
    {
        try
        {
            var model = _keys.HelpEmbedModelId;
            if (string.IsNullOrWhiteSpace(model)) return;
            var vectors = await _embed.EmbedAsync(model, new[] { entry.Text }, CancellationToken.None);
            if (vectors.Count == 0) return;
            await _store.SaveVectorAsync(
                entry.Id,
                new MemoryVector(model, MemoryRules.TextHash(entry.Text), vectors[0], DateTime.UtcNow),
                CancellationToken.None);
        }
        catch
        {
            // Embedding is best-effort; keyword retrieval and core memories still work.
        }
    }
}
