using App.Core.Auth;
using App.Core.Storage;
using Microsoft.JSInterop;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Net;

namespace App.Client.Services;

/// <summary>
/// Client-side storage for conversation history (multi-convo, titles, messages).
/// IndexedDB-backed; content blobs are AES-GCM encrypted at rest.
/// </summary>
public class WasmConversationStore : IConversationStore
{
    private const string LastConvoKey = "wasmchat-last-convo";
    private const string ConvoPrefix = "wasmchat-convo-";

    private readonly IAuthService _auth;
    private readonly ICryptoService _crypto;
    private readonly IJSRuntime _js;

    public WasmConversationStore(IAuthService auth, ICryptoService crypto, IJSRuntime js)
    {
        _auth = auth;
        _crypto = crypto;
        _js = js;
        _auth.OnChanged += () => { /* consumer decides when to reload */ };
    }

    private record StoredMeta(
        string key,
        string id,
        string @namespace,
        string title,
        string lastUpdated,
        bool syncEnabled,
        string? contentFingerprint,
        string? deletedAt,
        bool? titleIsCustom,
        int? sortOrder = null,
        bool? isPasswordProtected = null,
        long? protectionChangedTicks = null,
        bool? isPinned = null,
        long? pinnedChangedTicks = null);

    private static bool HasCustomTitle(StoredMeta? meta) => meta?.titleIsCustom == true;

    private string GetPrefix() => StorageNamespace.GetPrefix(_auth);

    private async Task<string> GetHistoryKeyAsync() =>
        await _auth.GetOrCreateHistoryEncryptionKeyAsync();

    private async Task<string?> ReadContentAsync(string fullKey)
    {
        var keyB64 = await GetHistoryKeyAsync();
        var stored = await _js.InvokeAsync<string>("idbGetContent", fullKey);
        if (string.IsNullOrEmpty(stored) || string.IsNullOrEmpty(keyB64))
            return stored;

        return await _crypto.DecryptAsync(keyB64, stored);
    }

    private async Task WriteContentAsync(string fullKey, string json)
    {
        var keyB64 = await GetHistoryKeyAsync();
        var toStore = json;
        if (!string.IsNullOrEmpty(keyB64))
            toStore = await _crypto.EncryptAsync(keyB64, json);

        await _js.InvokeVoidAsync("idbPutContent", fullKey, toStore);
    }

    public async Task<List<LocalConvo>> LoadIndexAsync(CancellationToken ct = default)
    {
        var ns = GetPrefix();
        var metas = await _js.InvokeAsync<List<StoredMeta>>("idbGetMetasByNamespace", ns);

        var live = metas.Where(m => string.IsNullOrEmpty(m.deletedAt)).ToList();

        // Backfill stable sort orders once so sync-driven lastUpdated changes do not reshuffle the sidebar.
        if (live.Count > 0 && live.All(m => (m.sortOrder ?? 0) == 0))
        {
            var ordered = live.OrderByDescending(m => m.lastUpdated).ToList();
            for (var i = 0; i < ordered.Count; i++)
            {
                var m = ordered[i];
                await PutMetaAsync(m with { sortOrder = i });
                ordered[i] = m with { sortOrder = i };
            }
            live = ordered;
        }

        return live
            .OrderBy(m => m.sortOrder ?? 0)
            .ThenByDescending(m => m.lastUpdated)
            .Select(m => new LocalConvo(
                m.id,
                m.title ?? "(empty)",
                DateTime.Parse(m.lastUpdated),
                m.sortOrder ?? 0,
                m.isPasswordProtected == true,
                m.protectionChangedTicks ?? 0,
                m.isPinned == true,
                m.pinnedChangedTicks ?? 0))
            .ToList();
    }

    private async Task PutMetaAsync(StoredMeta m)
    {
        await _js.InvokeVoidAsync("idbPutMeta", new
        {
            key = m.key,
            id = m.id,
            @namespace = m.@namespace,
            title = m.title,
            lastUpdated = m.lastUpdated,
            syncEnabled = m.syncEnabled,
            contentFingerprint = m.contentFingerprint,
            deletedAt = m.deletedAt ?? "",
            titleIsCustom = m.titleIsCustom ?? false,
            sortOrder = m.sortOrder ?? 0,
            isPasswordProtected = m.isPasswordProtected == true,
            protectionChangedTicks = m.protectionChangedTicks ?? 0,
            isPinned = m.isPinned == true,
            pinnedChangedTicks = m.pinnedChangedTicks ?? 0
        });
    }

    public async Task<List<SyncManifestEntry>> LoadManifestEntriesAsync(bool backfillMissingFingerprints = false, CancellationToken ct = default)
    {
        var ns = GetPrefix();
        var metas = await _js.InvokeAsync<List<StoredMeta>>("idbGetMetasByNamespace", ns);
        var entries = new List<SyncManifestEntry>();

        foreach (var m in metas)
        {
            var title = string.IsNullOrWhiteSpace(m.title) ? "(empty)" : m.title;
            long? deletedAtTicks = null;
            if (!string.IsNullOrEmpty(m.deletedAt))
                deletedAtTicks = DateTime.Parse(m.deletedAt).Ticks;

            var fingerprint = deletedAtTicks.HasValue
                ? DeleteSyncPayload.AckValue(deletedAtTicks.Value)
                : m.contentFingerprint ?? "";

            if (!deletedAtTicks.HasValue)
            {
                var messages = await LoadConversationAsync(m.id, ct);
                var computed = SyncFingerprint.ForConversation(m.id, title, messages, m.isPasswordProtected == true, m.protectionChangedTicks ?? 0, m.isPinned == true, m.pinnedChangedTicks ?? 0);
                if (!string.IsNullOrEmpty(fingerprint) && !string.Equals(fingerprint, computed, StringComparison.Ordinal))
                {
                    Console.WriteLine(
                        $"[WasmConvStore] Convo {m.id}: stored fingerprint does not match readable content " +
                        "(likely decrypt failure after key rotation); manifest will request resync");
                    fingerprint = computed;
                }
                else if (string.IsNullOrEmpty(fingerprint) && backfillMissingFingerprints)
                {
                    fingerprint = computed;
                    await PersistContentFingerprintAsync(m, title, fingerprint, deletedAt: null);
                }
            }

            entries.Add(new SyncManifestEntry(
                m.id,
                title,
                DateTime.Parse(m.lastUpdated).Ticks,
                fingerprint,
                deletedAtTicks));
        }

        return entries;
    }

    private async Task<StoredMeta?> GetMetaByIdAsync(string id)
    {
        var ns = GetPrefix();
        var metas = await _js.InvokeAsync<List<StoredMeta>>("idbGetMetasByNamespace", ns);
        return metas.FirstOrDefault(m => string.Equals(m.id, id, StringComparison.OrdinalIgnoreCase));
    }

    private async Task PersistContentFingerprintAsync(StoredMeta meta, string title, string fingerprint, string? deletedAt)
    {
        await _js.InvokeVoidAsync("idbPutMeta", new
        {
            key = meta.key,
            id = meta.id,
            @namespace = meta.@namespace,
            title,
            lastUpdated = meta.lastUpdated,
            syncEnabled = meta.syncEnabled,
            contentFingerprint = fingerprint,
            deletedAt = deletedAt ?? "",
            titleIsCustom = meta.titleIsCustom ?? false,
            sortOrder = meta.sortOrder ?? 0,
            isPasswordProtected = meta.isPasswordProtected == true,
            protectionChangedTicks = meta.protectionChangedTicks ?? 0,
            isPinned = meta.isPinned == true,
            pinnedChangedTicks = meta.pinnedChangedTicks ?? 0
        });
    }

    private async Task<DateTime> TombstoneDeleteConversationAsync(string id, DateTime? deletedAtUtc = null)
    {
        var deletedAt = deletedAtUtc ?? DateTime.UtcNow;
        var deletedAtIso = deletedAt.ToString("o");
        var ns = GetPrefix();
        var metaKey = ns + ConvoPrefix + id;
        var existing = await GetMetaByIdAsync(id);
        var title = existing?.title ?? "(deleted)";
        bool syncEnabled = _auth.IsAuthenticated && !string.IsNullOrEmpty(_auth.Email);

        await _js.InvokeVoidAsync("idbPutMeta", new
        {
            key = existing?.key ?? metaKey,
            id,
            @namespace = ns,
            title,
            lastUpdated = deletedAtIso,
            syncEnabled,
            contentFingerprint = DeleteSyncPayload.AckValue(deletedAt.Ticks),
            deletedAt = deletedAtIso,
            titleIsCustom = existing?.titleIsCustom ?? false,
            sortOrder = existing?.sortOrder ?? 0,
            isPasswordProtected = existing?.isPasswordProtected == true,
            protectionChangedTicks = existing?.protectionChangedTicks ?? 0,
            isPinned = existing?.isPinned == true,
            pinnedChangedTicks = existing?.pinnedChangedTicks ?? 0
        });

        await _js.InvokeVoidAsync("idbDeleteConvoContent", existing?.key ?? metaKey);

        return deletedAt;
    }

    public async Task<bool> ShouldAcceptIncomingContentAsync(string id, List<ChatMessage> messages, CancellationToken ct = default)
    {
        var meta = await GetMetaByIdAsync(id);
        if (meta == null || string.IsNullOrEmpty(meta.deletedAt))
            return true;

        var deletedAtTicks = DateTime.Parse(meta.deletedAt).Ticks;
        return ChatMessageHelper.GetLatestContentTicks(messages) > deletedAtTicks;
    }

    public async Task<bool> TryApplyRemoteDeleteAsync(string id, long deletedAtTicks, CancellationToken ct = default)
    {
        var remoteDeletedAt = new DateTime(deletedAtTicks, DateTimeKind.Utc);
        var meta = await GetMetaByIdAsync(id);
        if (meta == null)
            return false;

        if (!string.IsNullOrEmpty(meta.deletedAt))
        {
            var localDeletedAt = SyncTime.ParseUtcTicks(meta.deletedAt);
            if (localDeletedAt >= deletedAtTicks)
                return false;
        }
        else
        {
            // Judge by message content, not by lastUpdated: a metadata-only save bumps the
            // timestamp and used to make this device refuse a legitimate delete.
            var contentTicks = ChatMessageHelper.GetLatestContentTicks(await LoadConversationAsync(id, ct));
            if (contentTicks > deletedAtTicks)
                return false;
        }

        await TombstoneDeleteConversationAsync(id, remoteDeletedAt);
        return true;
    }

    public async Task<string?> GetLastConvoIdAsync(CancellationToken ct = default)
    {
        var ns = GetPrefix();
        var settingKey = ns + LastConvoKey;
        return await _js.InvokeAsync<string>("idbGetSetting", settingKey);
    }

    public async Task SetLastConvoIdAsync(string id, CancellationToken ct = default)
    {
        var ns = GetPrefix();
        var settingKey = ns + LastConvoKey;
        await _js.InvokeVoidAsync("idbPutSetting", settingKey, id);
    }

    public async Task<List<ChatMessage>> LoadConversationAsync(string id, CancellationToken ct = default)
    {
        var ns = GetPrefix();
        var fullKey = ns + ConvoPrefix + id;
        var json = await ReadContentAsync(fullKey);

        if (string.IsNullOrEmpty(json))
            return new List<ChatMessage>();

        var messages = JsonSerializer.Deserialize<List<ChatMessage>>(json) ?? new();
        return ChatMessageHelper.NormalizeAll(messages);
    }

    public async Task SaveConversationAsync(string id, List<ChatMessage> messages, CancellationToken ct = default)
    {
        var ns = GetPrefix();
        var fullKey = ns + ConvoPrefix + id;
        var json = JsonSerializer.Serialize(messages);
        await WriteContentAsync(fullKey, json);
    }

    public async Task<ConversationRestoreResult> RestoreConversationAsync(
        ConversationRestore restore,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(restore.Id))
            throw new ArgumentException("A conversation id is required.", nameof(restore));

        var id = restore.Id.Trim();
        var ns = GetPrefix();
        var metaKey = ns + ConvoPrefix + id;
        var existing = await GetMetaByIdAsync(id);
        var key = existing?.key ?? metaKey;
        var title = NormalizeCustomTitle(restore.Title ?? "");
        var messages = restore.Messages?.ToList() ?? [];
        var now = DateTime.UtcNow.ToString("o");
        var syncEnabled = _auth.IsAuthenticated && !string.IsNullOrEmpty(_auth.Email);
        var fingerprint = SyncFingerprint.ForConversation(
            id, title, messages, restore.IsPasswordProtected, restore.ProtectionChangedTicks,
            restore.IsPinned, restore.PinnedChangedTicks);

        await WriteContentAsync(key, JsonSerializer.Serialize(messages));

        await _js.InvokeVoidAsync("idbPutMeta", new
        {
            key,
            id,
            @namespace = ns,
            title,
            lastUpdated = now,
            syncEnabled,
            contentFingerprint = fingerprint,
            deletedAt = "",
            titleIsCustom = true,
            sortOrder = existing?.sortOrder ?? restore.SortOrder,
            isPasswordProtected = restore.IsPasswordProtected,
            protectionChangedTicks = restore.ProtectionChangedTicks,
            isPinned = restore.IsPinned,
            pinnedChangedTicks = restore.PinnedChangedTicks
        });

        return new ConversationRestoreResult(true, id);
    }

    public Task<DateTime> DeleteConversationAsync(string id, CancellationToken ct = default) =>
        TombstoneDeleteConversationAsync(id);

    public async Task<IReadOnlyList<(string Id, DateTime DeletedAt)>> DeleteConversationsAsync(
        IReadOnlyCollection<string> ids, CancellationToken ct = default)
    {
        var results = new List<(string Id, DateTime DeletedAt)>();
        foreach (var id in ids.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var deletedAt = await TombstoneDeleteConversationAsync(id);
            results.Add((id, deletedAt));
        }
        return results;
    }

    public async Task<string?> GetMetaTitleAsync(string id, CancellationToken ct = default)
    {
        var meta = await GetMetaByIdAsync(id);
        return meta?.title;
    }

    public async Task<(string Title, bool TitleIsCustom)> GetMetaTitleInfoAsync(string id, CancellationToken ct = default)
    {
        var meta = await GetMetaByIdAsync(id);
        var title = string.IsNullOrWhiteSpace(meta?.title) ? "(empty)" : meta.title;
        return (title, HasCustomTitle(meta));
    }

    public async Task SetConversationTitleAsync(string id, string title, CancellationToken ct = default)
    {
        var ns = GetPrefix();
        var metaKey = ns + ConvoPrefix + id;
        var existing = await GetMetaByIdAsync(id);
        var normalizedTitle = NormalizeCustomTitle(title);
        var now = DateTime.UtcNow.ToString("o");
        bool syncEnabled = existing?.syncEnabled
            ?? (_auth.IsAuthenticated && !string.IsNullOrEmpty(_auth.Email));
        var messages = await LoadConversationAsync(id, ct);
        var isProtected = existing?.isPasswordProtected == true;
        var protectionTicks = existing?.protectionChangedTicks ?? 0;
        var contentFingerprint = SyncFingerprint.ForConversation(id, normalizedTitle, messages, isProtected, protectionTicks, existing?.isPinned == true, existing?.pinnedChangedTicks ?? 0);

        await _js.InvokeVoidAsync("idbPutMeta", new
        {
            key = existing?.key ?? metaKey,
            id,
            @namespace = ns,
            title = normalizedTitle,
            lastUpdated = now,
            syncEnabled,
            contentFingerprint,
            deletedAt = existing?.deletedAt ?? "",
            titleIsCustom = true,
            sortOrder = existing?.sortOrder ?? 0,
            isPasswordProtected = isProtected,
            protectionChangedTicks = protectionTicks,
            isPinned = existing?.isPinned == true,
            pinnedChangedTicks = existing?.pinnedChangedTicks ?? 0
        });
    }

    public async Task UpdateIndexAfterSaveAsync(string id, List<ChatMessage> messages, List<LocalConvo> currentIndex, CancellationToken ct = default)
    {
        var existing = await GetMetaByIdAsync(id);

        string title;
        bool titleIsCustom;
        if (HasCustomTitle(existing))
        {
            title = string.IsNullOrWhiteSpace(existing!.title) ? "(empty)" : existing.title;
            titleIsCustom = true;
        }
        else
        {
            var raw = messages.FirstOrDefault(m => ChatMessageHelper.IsVisible(m) && (m.Role == "user" || m.User == "LocalUser"))?.Content
                      ?? messages.FirstOrDefault(m => ChatMessageHelper.IsVisible(m))?.Content;
            title = string.IsNullOrWhiteSpace(raw) ? "(empty)" : StripHtmlForTitle(raw);
            titleIsCustom = false;
        }

        var ns = GetPrefix();
        var metaKey = ns + ConvoPrefix + id;
        var now = DateTime.UtcNow.ToString("o");
        bool syncEnabled = _auth.IsAuthenticated && !string.IsNullOrEmpty(_auth.Email);
        var isProtected = existing?.isPasswordProtected == true;
        var protectionTicks = existing?.protectionChangedTicks ?? 0;
        var contentFingerprint = SyncFingerprint.ForConversation(id, title, messages, isProtected, protectionTicks, existing?.isPinned == true, existing?.pinnedChangedTicks ?? 0);

        int sortOrder;
        if (existing is null)
        {
            var known = currentIndex.FirstOrDefault(c => c.Id == id);
            if (known is not null)
                sortOrder = known.SortOrder;
            else if (currentIndex.Count > 0)
                // New chats appear at the top without reshuffling existing SortOrders.
                sortOrder = currentIndex.Min(c => c.SortOrder) - 1;
            else
                sortOrder = 0;
        }
        else
        {
            sortOrder = existing.sortOrder ?? 0;
        }

        await _js.InvokeVoidAsync("idbPutMeta", new
        {
            key = existing?.key ?? metaKey,
            id,
            @namespace = ns,
            title,
            lastUpdated = now,
            syncEnabled,
            contentFingerprint,
            deletedAt = existing?.deletedAt ?? "",
            titleIsCustom,
            sortOrder,
            isPasswordProtected = isProtected,
            protectionChangedTicks = protectionTicks,
            isPinned = existing?.isPinned == true,
            pinnedChangedTicks = existing?.pinnedChangedTicks ?? 0
        });

        await SetLastConvoIdAsync(id, ct);
    }

    public async Task SetConversationSyncEnabledAsync(string id, bool enabled, CancellationToken ct = default)
    {
        var ns = GetPrefix();
        var metaKey = ns + ConvoPrefix + id;

        var existing = (await _js.InvokeAsync<List<StoredMeta>>("idbGetMetasByNamespace", ns))
                       .FirstOrDefault(m => m.id == id);

        var now = existing?.lastUpdated ?? DateTime.UtcNow.ToString("o");

        await _js.InvokeVoidAsync("idbPutMeta", new
        {
            key = metaKey,
            id,
            @namespace = ns,
            title = existing?.title ?? "(empty)",
            lastUpdated = now,
            syncEnabled = enabled,
            contentFingerprint = existing?.contentFingerprint ?? "",
            deletedAt = existing?.deletedAt ?? "",
            titleIsCustom = existing?.titleIsCustom ?? false,
            sortOrder = existing?.sortOrder ?? 0,
            isPasswordProtected = existing?.isPasswordProtected == true,
            protectionChangedTicks = existing?.protectionChangedTicks ?? 0,
            isPinned = existing?.isPinned == true,
            pinnedChangedTicks = existing?.pinnedChangedTicks ?? 0
        });
    }

    public async Task SetPasswordProtectedAsync(string id, bool isProtected, long? protectionChangedTicks = null, CancellationToken ct = default)
    {
        var existing = await GetMetaByIdAsync(id);
        if (existing == null)
            return;

        var title = string.IsNullOrWhiteSpace(existing.title) ? "(empty)" : existing.title;
        var messages = await LoadConversationAsync(id, ct);
        var ticks = protectionChangedTicks is > 0 ? protectionChangedTicks.Value : DateTime.UtcNow.Ticks;
        var contentFingerprint = SyncFingerprint.ForConversation(id, title, messages, isProtected, ticks, existing.isPinned == true, existing.pinnedChangedTicks ?? 0);

        await _js.InvokeVoidAsync("idbPutMeta", new
        {
            key = existing.key,
            id = existing.id,
            @namespace = existing.@namespace,
            title = existing.title,
            lastUpdated = DateTime.UtcNow.ToString("o"),
            syncEnabled = existing.syncEnabled,
            contentFingerprint,
            deletedAt = existing.deletedAt ?? "",
            titleIsCustom = existing.titleIsCustom ?? false,
            sortOrder = existing.sortOrder ?? 0,
            isPasswordProtected = isProtected,
            protectionChangedTicks = ticks,
            isPinned = existing.isPinned == true,
            pinnedChangedTicks = existing.pinnedChangedTicks ?? 0
        });
    }

    public async Task SetConversationPinnedAsync(string id, bool pinned, long? pinnedChangedTicks = null, CancellationToken ct = default)
    {
        var existing = await GetMetaByIdAsync(id);
        if (existing == null)
            return;

        var ticks = pinnedChangedTicks is > 0 ? pinnedChangedTicks.Value : DateTime.UtcNow.Ticks;
        var title = string.IsNullOrWhiteSpace(existing.title) ? "(empty)" : existing.title;
        var messages = await LoadConversationAsync(id, ct);
        var fingerprint = SyncFingerprint.ForConversation(
            id,
            title,
            messages,
            existing.isPasswordProtected == true,
            existing.protectionChangedTicks ?? 0,
            pinned,
            ticks);

        await _js.InvokeVoidAsync("idbPutMeta", new
        {
            key = existing.key,
            id = existing.id,
            @namespace = existing.@namespace,
            title = existing.title,
            lastUpdated = existing.lastUpdated,
            syncEnabled = existing.syncEnabled,
            contentFingerprint = fingerprint,
            deletedAt = existing.deletedAt ?? "",
            titleIsCustom = existing.titleIsCustom ?? false,
            sortOrder = existing.sortOrder ?? 0,
            isPasswordProtected = existing.isPasswordProtected == true,
            protectionChangedTicks = existing.protectionChangedTicks ?? 0,
            isPinned = pinned,
            pinnedChangedTicks = ticks
        });
    }

    public async Task ReorderConversationsAsync(IReadOnlyList<string> orderedIds, CancellationToken ct = default)
    {
        if (orderedIds.Count == 0)
            return;

        var ns = GetPrefix();
        var metas = await _js.InvokeAsync<List<StoredMeta>>("idbGetMetasByNamespace", ns);
        var byId = metas
            .Where(m => string.IsNullOrEmpty(m.deletedAt))
            .ToDictionary(m => m.id, StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < orderedIds.Count; i++)
        {
            if (!byId.TryGetValue(orderedIds[i], out var m))
                continue;

            await _js.InvokeVoidAsync("idbPutMeta", new
            {
                key = m.key,
                id = m.id,
                @namespace = m.@namespace,
                title = m.title,
                lastUpdated = m.lastUpdated,
                syncEnabled = m.syncEnabled,
                contentFingerprint = m.contentFingerprint,
                deletedAt = m.deletedAt ?? "",
                titleIsCustom = m.titleIsCustom ?? false,
                sortOrder = i,
                isPasswordProtected = m.isPasswordProtected == true,
                protectionChangedTicks = m.protectionChangedTicks ?? 0,
                isPinned = m.isPinned == true,
                pinnedChangedTicks = m.pinnedChangedTicks ?? 0
            });
        }
    }

    private static string StripHtmlForTitle(string htmlOrText)
    {
        if (string.IsNullOrWhiteSpace(htmlOrText)) return "(empty)";
        var plain = Regex.Replace(htmlOrText, "<.*?>", string.Empty);
        plain = WebUtility.HtmlDecode(plain).Trim();
        if (plain.Length > 30) plain = plain[..30] + "...";
        return plain;
    }

    private static string NormalizeCustomTitle(string title)
    {
        var trimmed = title.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return "(empty)";
        return trimmed.Length > 80 ? trimmed[..80] : trimmed;
    }
}