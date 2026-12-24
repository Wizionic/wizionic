using App.Core.Auth;
using App.Core.Memory;
using App.Core.Storage;
using Microsoft.Extensions.AI;
using AiChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace App.Shared.Services.Memory;

/// <summary>
/// Opt-in LLM consolidation of related memories. Candidate grouping and validation are local;
/// the model only proposes merge/supersede operations for memories already in one scope.
/// Every applied change keeps the source entries (status superseded) and records provenance so
/// the newest run can be undone. No memory is ever hard-deleted by consolidation.
/// </summary>
public sealed class MemoryConsolidationService : IMemoryConsolidationService
{
    private static readonly TimeSpan AutoInterval = TimeSpan.FromHours(24);

    private readonly IMemoryService _memory;
    private readonly IMemoryStore _store;
    private readonly IKeyStore _keys;
    private readonly IAuthService _auth;
    private readonly ChatModelCatalogService _catalog;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public MemoryConsolidationService(
        IMemoryService memory,
        IMemoryStore store,
        IKeyStore keys,
        IAuthService auth,
        ChatModelCatalogService catalog)
    {
        _memory = memory;
        _store = store;
        _keys = keys;
        _auth = auth;
        _catalog = catalog;
    }

    public async Task<MemoryConsolidationOutcome> ConsolidateAsync(string modelId, CancellationToken ct = default)
    {
        if (!_auth.IsAuthenticated) throw new InvalidOperationException("Sign in to consolidate memories.");
        if (string.IsNullOrWhiteSpace(modelId)) throw new InvalidOperationException("Select a chat model first.");

        await _gate.WaitAsync(ct);
        try
        {
            return await RunAsync(modelId.Trim(), _keys.GetMemorySettings(), ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<MemoryConsolidationOutcome> MaybeAutoConsolidateAsync(string? modelId, CancellationToken ct = default)
    {
        try
        {
            if (!_auth.IsAuthenticated || string.IsNullOrWhiteSpace(modelId))
                return MemoryConsolidationOutcome.Skipped;
            var settings = _keys.GetMemorySettings();
            if (!settings.ConsolidateAutomatically)
                return MemoryConsolidationOutcome.Skipped;
            if (settings.LastConsolidationAtUtc is { } last &&
                DateTime.UtcNow - last.ToUniversalTime() < AutoInterval)
                return MemoryConsolidationOutcome.Skipped;

            if (!await _gate.WaitAsync(0, ct))
                return MemoryConsolidationOutcome.Skipped;
            try
            {
                var latest = _keys.GetMemorySettings();
                if (!latest.ConsolidateAutomatically)
                    return MemoryConsolidationOutcome.Skipped;
                if (latest.LastConsolidationAtUtc is { } last2 &&
                    DateTime.UtcNow - last2.ToUniversalTime() < AutoInterval)
                    return MemoryConsolidationOutcome.Skipped;
                return await RunAsync(modelId.Trim(), latest, ct);
            }
            finally
            {
                _gate.Release();
            }
        }
        catch
        {
            // Background consolidation is best-effort. Record the attempt so a failing model
            // is not retried after every message.
            try { await MarkLastRunAsync(DateTime.UtcNow, CancellationToken.None); }
            catch { /* settings are optional */ }
            return MemoryConsolidationOutcome.Skipped;
        }
    }

    private async Task<MemoryConsolidationOutcome> RunAsync(
        string modelId,
        MemorySettings settings,
        CancellationToken ct)
    {
        var resolvedModelId = ModelProfileId.ResolveChatModelId(_keys, modelId)?.Trim();
        if (string.IsNullOrWhiteSpace(resolvedModelId))
            throw new InvalidOperationException("The selected model profile has no chat model.");
        modelId = resolvedModelId;

        var all = await _memory.LoadAsync(ct);
        var now = DateTime.UtcNow;
        var groups = MemoryConsolidationPlanner.SelectCandidateGroups(all, now, settings.IncludeSensitive);
        if (groups.Count == 0)
        {
            await MarkLastRunAsync(now, ct);
            return new MemoryConsolidationOutcome(
                "", 0, 0, 0, 0, modelId, "No related memories needed consolidation.");
        }

        var (system, user) = MemoryConsolidationPrompt.Build(groups, settings.IncludeSensitive);
        var client = _catalog.GetChatClientForModel(modelId);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var history = new List<AiChatMessage>
        {
            new(ChatRole.System, system),
            new(ChatRole.User, user)
        };
        var response = await client.GetResponseAsync(
            history,
            new ChatOptions { MaxOutputTokens = 1200 },
            timeout.Token);
        var operations = MemoryConsolidationParser.Parse(response.Text ?? "");
        var validation = MemoryConsolidationValidator.Validate(
            operations, all, settings.IncludeSensitive, now);

        var runId = validation.Plans.Count == 0 ? "" : Guid.NewGuid().ToString("N");
        var merged = 0;
        var superseded = 0;
        foreach (var plan in validation.Plans)
        {
            ct.ThrowIfCancellationRequested();
            var (created, old) = MemoryConsolidationApplier.Apply(plan, runId, modelId, now);
            await _store.SaveAsync(created, ct);
            foreach (var source in old)
                await _store.SaveAsync(source, ct);
            if (plan.Op == "merge") merged++;
            else superseded++;
        }

        await MarkLastRunAsync(now, ct);
        var summary = BuildSummary(groups.Count, merged, superseded, validation.Flagged);
        return new MemoryConsolidationOutcome(
            runId, groups.Count, merged, superseded, validation.Flagged, modelId, summary);
    }

    public async Task<int> UndoLastConsolidationAsync(CancellationToken ct = default)
    {
        if (!_auth.IsAuthenticated) throw new InvalidOperationException("Sign in to undo consolidation.");
        await _gate.WaitAsync(ct);
        try
        {
            var entries = await _memory.LoadAsync(ct);
            var byId = entries
                .GroupBy(e => e.Id, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

            var latestRun = entries
                .Where(e => !string.IsNullOrWhiteSpace(e.ConsolidationRunId) &&
                            e.ConsolidatedFromIds is { Length: > 0 })
                .GroupBy(e => e.ConsolidationRunId!, StringComparer.Ordinal)
                .OrderByDescending(g => g.Max(e => e.ConsolidatedAtUtc ?? DateTime.MinValue))
                .ThenByDescending(g => g.Key, StringComparer.Ordinal)
                .FirstOrDefault();
            if (latestRun is null) return 0;

            var pairs = new List<(MemoryEntry Generated, List<MemoryEntry> Sources)>();
            var claimedSourceIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var generated in latestRun)
            {
                var sources = new List<MemoryEntry>();
                foreach (var sourceId in generated.ConsolidatedFromIds ?? Array.Empty<string>())
                {
                    if (!byId.TryGetValue(sourceId, out var source) ||
                        !string.Equals(source.Status, MemoryStatuses.Superseded, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(source.SupersededById, generated.Id, StringComparison.Ordinal) ||
                        !claimedSourceIds.Add(sourceId))
                    {
                        throw new InvalidOperationException(
                            "This consolidation can’t be undone automatically because its memories have changed.");
                    }
                    sources.Add(source);
                }
                pairs.Add((generated, sources));
            }

            var now = DateTime.UtcNow;
            var restored = 0;
            foreach (var (_, sources) in pairs)
            {
                foreach (var source in sources)
                {
                    await _store.SaveAsync(
                        source with
                        {
                            Status = MemoryStatuses.Active,
                            SupersededById = null,
                            UpdatedAtUtc = now
                        },
                        ct);
                    restored++;
                }
            }
            foreach (var (generated, _) in pairs)
                await _store.DeleteAsync(generated.Id, ct);

            await MarkLastRunAsync(now, ct);
            return restored;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task MarkLastRunAsync(DateTime nowUtc, CancellationToken ct)
    {
        try
        {
            var fresh = _keys.GetMemorySettings();
            fresh.LastConsolidationAtUtc = nowUtc;
            await _keys.SetMemorySettingsAsync(fresh, ct);
        }
        catch
        {
            // The consolidation itself succeeded; the throttle timestamp is best-effort.
        }
    }

    private static string BuildSummary(int groups, int merged, int superseded, int flagged)
    {
        var parts = new List<string>();
        if (merged > 0) parts.Add($"{merged} merged");
        if (superseded > 0) parts.Add($"{superseded} superseded");
        if (flagged > 0) parts.Add($"{flagged} conflict{(flagged == 1 ? "" : "s")} left for review");
        if (parts.Count == 0)
            return groups == 0 ? "No related memories needed consolidation." : "No duplicate or stale memories found.";
        return "Consolidated memories: " + string.Join(", ", parts) + ".";
    }
}
