using App.Core.Auth;
using App.Core.Memory;
using App.Core.Storage;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using AiChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace App.Shared.Services.Memory;

/// <summary>
/// Opt-in automatic memory extraction. Runs after a completed chat reply, asks the chat
/// model for a small JSON list of durable user facts, then stores validated entries with
/// provenance. Nothing is sent to a separate memory service.
/// </summary>
public sealed class MemoryExtractionService
{
    private readonly IMemoryService _memory;
    private readonly IKeyStore _keys;
    private readonly IAuthService _auth;
    private readonly ChatModelCatalogService _catalog;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public MemoryExtractionService(
        IMemoryService memory,
        IKeyStore keys,
        IAuthService auth,
        ChatModelCatalogService catalog,
        IServiceScopeFactory scopeFactory)
    {
        _memory = memory;
        _keys = keys;
        _auth = auth;
        _catalog = catalog;
        _scopeFactory = scopeFactory;
    }

    public async Task ExtractAsync(
        string modelId,
        string userMessage,
        string assistantReply,
        string conversationId,
        CancellationToken ct = default)
    {
        try
        {
            if (!_auth.IsAuthenticated || string.IsNullOrWhiteSpace(modelId) ||
                string.IsNullOrWhiteSpace(conversationId) ||
                string.IsNullOrWhiteSpace(userMessage) || string.IsNullOrWhiteSpace(assistantReply))
                return;

            var settings = _keys.GetMemorySettings();
            if (!settings.AutoCollect) return;

            await _gate.WaitAsync(ct);
            try
            {
                await ExtractCoreAsync(modelId, userMessage, assistantReply, conversationId, settings, ct);
            }
            finally
            {
                _gate.Release();
            }
        }
        catch
        {
            // Automatic memory is best-effort and must never affect chat.
        }
    }

    private async Task ExtractCoreAsync(
        string modelId,
        string userMessage,
        string assistantReply,
        string conversationId,
        MemorySettings settings,
        CancellationToken ct)
    {
        var project = ProjectStore.ProjectFromChat(conversationId);
        var useAccountMemory = await MemoryProjectPolicy.UseAccountMemoryAsync(_scopeFactory, project);
        var newScope = project ?? MemoryScopes.Global;
        var all = await _memory.LoadAsync(ct);
        var existing = all
            .Where(e => e.Status == MemoryStatuses.Active)
            .Where(e => MemoryScopes.InScope(e.Scope, project, useAccountMemory))
            .Where(e => !e.Sensitive || settings.IncludeSensitive)
            .OrderByDescending(e => e.UpdatedAtUtc)
            .Take(16)
            .ToList();

        var (system, user) = MemoryExtractionPrompt.Build(
            existing,
            Clip(userMessage, 6000),
            Clip(assistantReply, 6000),
            settings.IncludeSensitive);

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
            new ChatOptions { MaxOutputTokens = 900 },
            timeout.Token);
        var operations = MemoryExtractionParser.Parse(response.Text ?? "");
        if (operations.Count == 0) return;

        var latest = await _memory.LoadAsync(ct);
        var active = latest
            .Where(e => e.Status == MemoryStatuses.Active)
            .Where(e => MemoryScopes.InScope(e.Scope, project, useAccountMemory))
            .ToList();
        var seen = active.Select(e => MemoryRules.DedupeKey(e.Text)).ToHashSet(StringComparer.Ordinal);
        var applied = 0;

        foreach (var op in operations)
        {
            ct.ThrowIfCancellationRequested();
            if (applied >= 6) break;

            var text = MemoryRules.NormalizeText(op.Text);
            if (text.Length < 3 || MemoryRules.LooksLikeSecret(text)) continue;
            var sensitive = op.Sensitive || MemoryRules.LooksSensitive(text);
            if (sensitive && !settings.IncludeSensitive) continue;

            var kind = MemoryKinds.Normalize(op.Kind);
            var target = !string.IsNullOrWhiteSpace(op.Id)
                ? active.FirstOrDefault(e => string.Equals(e.Id, op.Id, StringComparison.Ordinal))
                : null;

            if (target is not null && op.Op is "update" or "supersede" or "replace")
            {
                await _memory.UpdateAsync(
                    target.Id, text, kind, target.Scope, target.Pinned, target.Sensitive || sensitive, ct);
                seen.Add(MemoryRules.DedupeKey(text));
                applied++;
                continue;
            }

            var subjectKey = string.IsNullOrWhiteSpace(op.SubjectKey) ? null : MemoryRules.NormalizeSubjectKey(op.SubjectKey);
            var byKey = subjectKey is null
                ? null
                : active.FirstOrDefault(e =>
                    string.Equals(e.SubjectKey, subjectKey, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(MemoryScopes.Normalize(e.Scope), newScope, StringComparison.OrdinalIgnoreCase));
            if (byKey is not null)
            {
                await _memory.UpdateAsync(
                    byKey.Id, text, kind, byKey.Scope, byKey.Pinned, byKey.Sensitive || sensitive, ct);
                seen.Add(MemoryRules.DedupeKey(text));
                applied++;
                continue;
            }

            var key = MemoryRules.DedupeKey(text);
            if (!seen.Add(key)) continue;

            await _memory.AddAsync(
                text,
                kind,
                newScope,
                pinned: false,
                sensitive: sensitive,
                origin: MemoryOrigins.Auto,
                ct: ct,
                sourceConversationId: conversationId,
                sourceExcerpt: op.Quote,
                extractorModelId: modelId,
                subjectKey: subjectKey,
                confidence: op.Confidence,
                validUntilUtc: op.ValidUntilUtc);
            applied++;
        }
    }

    private static string Clip(string? text, int max)
    {
        var s = (text ?? "").Trim();
        return s.Length <= max ? s : s[..max] + "…";
    }
}
