using App.Core.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace App.Shared.Services;

/// <summary>
/// Keyword search across locally stored, unlocked conversations. No model, cloud call,
/// or plaintext search index is involved; each chat is decrypted only while scanning.
/// </summary>
public sealed class ChatSearchService : IChatSearchService
{
    private readonly IServiceProvider _services;
    private readonly IServiceScopeFactory _scopeFactory;

    public ChatSearchService(IServiceProvider services, IServiceScopeFactory scopeFactory)
    {
        _services = services;
        _scopeFactory = scopeFactory;
    }

    public async Task<IReadOnlyList<ChatSearchHit>> SearchAsync(
        string query,
        IReadOnlyCollection<string> visibleConversationIds,
        IReadOnlySet<string>? unlockedConversationIds = null,
        int max = 20,
        IProgress<ChatSearchProgress>? progress = null,
        CancellationToken ct = default)
    {
        var q = (query ?? "").Trim();
        var tokens = ChatSearchRules.Tokenize(q);
        if (q.Length == 0 || tokens.Length == 0 || visibleConversationIds.Count == 0)
            return Array.Empty<ChatSearchHit>();

        var visible = visibleConversationIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var work = OpenStore();
        if (work.Store is null)
            return Array.Empty<ChatSearchHit>();

        var index = (await work.Store.LoadIndexAsync(ct))
            .Where(c => visible.Contains(c.Id))
            .ToList();
        var total = index.Count;
        progress?.Report(new ChatSearchProgress(0, total));
        var hits = new List<ChatSearchHit>();
        var searched = 0;

        foreach (var convo in index)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (convo.IsPasswordProtected
                    && (unlockedConversationIds is null || !unlockedConversationIds.Contains(convo.Id)))
                    continue;

                List<ChatMessage> messages;
                try { messages = await work.Store.LoadConversationAsync(convo.Id, ct); }
                catch { continue; }

                var titleScore = ChatSearchRules.Score(convo.Title, "", tokens);
                var bestScore = 0f;
                string bestItemId = "";
                var bestSnippet = "";
                var bestRole = "";
                DateTime? bestTime = null;

                var scanned = 0;
                foreach (var msg in messages)
                {
                    if ((++scanned & 31) == 0)
                        ct.ThrowIfCancellationRequested();
                    if (!ChatSearchRules.IsSearchableMessage(msg))
                        continue;
                    var plain = ChatSearchRules.ToPlain(msg.Content);
                    if (plain.Length == 0)
                        continue;
                    var score = ChatSearchRules.Score(convo.Title, plain, tokens);
                    if (score <= bestScore)
                        continue;
                    bestScore = score;
                    bestItemId = msg.ItemId ?? "";
                    bestSnippet = ChatSearchRules.Snippet(plain, q);
                    bestRole = msg.Role ?? "";
                    bestTime = msg.Timestamp ?? msg.ModifiedAt;
                }

                if (bestScore > 0)
                {
                    hits.Add(new ChatSearchHit(
                        convo.Id,
                        string.IsNullOrWhiteSpace(convo.Title) ? "(empty)" : convo.Title,
                        bestItemId,
                        bestSnippet,
                        bestRole,
                        bestTime ?? convo.LastUpdated,
                        bestScore));
                }
                else if (titleScore > 0)
                {
                    hits.Add(new ChatSearchHit(
                        convo.Id,
                        string.IsNullOrWhiteSpace(convo.Title) ? "(empty)" : convo.Title,
                        "",
                        "Title matches your search.",
                        "",
                        convo.LastUpdated,
                        titleScore));
                }
            }
            finally
            {
                searched++;
                progress?.Report(new ChatSearchProgress(searched, total));
            }
        }

        return hits
            .OrderByDescending(h => h.Score)
            .ThenByDescending(h => h.Timestamp ?? DateTime.MinValue)
            .ThenBy(h => h.ConversationTitle, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Clamp(max, 1, 40))
            .ToList();
    }

    private StoreScope OpenStore()
    {
        try
        {
            var store = _services.GetService<IConversationStore>();
            if (store is not null)
                return new StoreScope(store, null);
        }
        catch
        {
            // Singleton service resolving a scoped store.
        }

        var scope = _scopeFactory.CreateScope();
        return new StoreScope(scope.ServiceProvider.GetRequiredService<IConversationStore>(), scope);
    }

    private sealed class StoreScope(IConversationStore store, IServiceScope? owned) : IDisposable
    {
        public IConversationStore Store { get; } = store;
        public void Dispose() => owned?.Dispose();
    }
}
