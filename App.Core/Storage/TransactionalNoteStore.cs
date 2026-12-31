using System.Globalization;
using System.Text.Json;
using App.Core.Auth;
using App.Core.Diagnostics;

namespace App.Core.Storage;

public sealed record NoteMutation(string? Title = null, List<ChatMessage>? Entries = null,
    long? TitleTicks = null, bool? Protected = null, long? ProtectionTicks = null,
    bool Remote = false, long? DeleteTicks = null, bool Repair = false, bool LegacyPeer = false);
public sealed record NoteCommit(bool Changed, string Fingerprint, NoteSyncPayload? Payload);

// Matches the existing IndexedDB record names. Exact clock strings also survive the JS
// number boundary, while the numeric fields remain readable by earlier releases.
public sealed record NoteHeader(string Key, string Id, string Namespace, string Title, string LastUpdated,
    bool SyncEnabled, string? ContentFingerprint, string? DeletedAt, bool? IsPasswordProtected = false,
    int? SortOrder = null, long? ProtectionChangedTicks = null, long? TitleChangedTicks = null,
    string? ExactProtection = null, string? ExactTitle = null)
{
    public long ProtectionClock() => long.TryParse(ExactProtection, out var n) ? n : ProtectionChangedTicks ?? 0;
    public long TitleClock() => long.TryParse(ExactTitle, out var n) ? n : TitleChangedTicks ?? 0;
}
public sealed record NoteSnapshot(NoteHeader? Meta, string? Content);
public sealed record NotebookDraft(string Session, ChatMessage Original, string Html);

public abstract class TransactionalNoteStore(IAuthService auth, ICryptoService crypto, INoteImageBlobStore? blobs) : INoteStore
{
    private readonly INoteImageBlobStore? _blobs = blobs;
    private const string Verified = "v3:";
    protected abstract Task<List<NoteHeader>> HeadersAsync(string ns, CancellationToken ct);
    protected abstract Task<NoteSnapshot> ReadAsync(string key, CancellationToken ct);
    // Compare and write under one database transaction (including across browser tabs).
    protected abstract Task<bool> ReplaceAsync(NoteSnapshot expected, NoteHeader meta, string? content, CancellationToken ct);
    protected abstract Task SetOrderAsync(string key, int order, CancellationToken ct);
    protected abstract Task RemoveDraftRowAsync(string key, CancellationToken ct);
    private string Namespace => StorageNamespace.GetPrefix(auth);
    private static string Key(string ns, string id) => ns + "n-wasmchat-note-" + id;
    private string DraftNamespace(string id) => Namespace + "note-drafts:" + id + ":";
    private string ConflictNamespace(string id) => Namespace + "note-conflicts:" + id + ":";
    private const int MaxConflictsPerNote = 40;

    public async Task<List<NoteConflict>> LoadConflictsAsync(string id, CancellationToken ct = default)
    {
        var list = new List<NoteConflict>();
        var ns = ConflictNamespace(id);
        var key = await auth.GetOrCreateHistoryEncryptionKeyAsync();
        foreach (var header in (await HeadersAsync(ns, ct)).OrderByDescending(h => h.LastUpdated, StringComparer.Ordinal))
        {
            var row = await ReadAsync(header.Key, ct);
            if (row.Content is null) continue;
            var json = await crypto.DecryptAsync(key, row.Content, ct);
            if (string.IsNullOrWhiteSpace(json)) continue;
            var conflict = JsonSerializer.Deserialize<NoteConflict>(json);
            if (conflict is not null) list.Add(conflict);
        }
        return list;
    }

    public Task DismissConflictAsync(string id, NoteConflict conflict, CancellationToken ct = default) =>
        RemoveDraftRowAsync(ConflictKey(ConflictNamespace(id), conflict), ct);

    private static string ConflictKey(string ns, NoteConflict c) => ns + c.EntryId + ":" + c.VersionHash;

    /// <summary>
    /// Encrypted side store for versions that lost a merge. Written before the body so an
    /// interrupted save never leaves the losing text unrecoverable. Deduplicated by version.
    /// </summary>
    private async Task SaveConflictsAsync(string id, IReadOnlyList<NoteConflict> conflicts, CancellationToken ct)
    {
        if (conflicts.Count == 0) return;
        var ns = ConflictNamespace(id);
        var headers = await HeadersAsync(ns, ct);
        var known = headers.Select(h => h.Key).ToHashSet(StringComparer.Ordinal);
        var key = await auth.GetOrCreateHistoryEncryptionKeyAsync();
        foreach (var conflict in conflicts)
        {
            var rowKey = ConflictKey(ns, conflict);
            if (known.Contains(rowKey)) continue;
            var json = JsonSerializer.Serialize(conflict);
            var cipher = await crypto.EncryptAsync(key, json, ct);
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(cipher) || cipher == json)
                throw new InvalidOperationException("Could not encrypt the earlier version of this entry.");
            var meta = new NoteHeader(rowKey, conflict.EntryId, ns, "(earlier version)",
                conflict.DetectedAt.ToString("o"), false, null, null);
            if (!await ReplaceAsync(await ReadAsync(rowKey, ct), meta, cipher, ct))
                throw new IOException("The earlier version changed while saving.");
            known.Add(rowKey);
        }

        var extra = known.Count - MaxConflictsPerNote;
        if (extra > 0)
        {
            foreach (var old in headers.OrderBy(h => h.LastUpdated, StringComparer.Ordinal).Take(extra))
                await RemoveDraftRowAsync(old.Key, ct);
        }
    }

    /// <summary>
    /// Turns pre-v3 "recovered copy" entries back into archived earlier versions of their
    /// parent entry. Idempotent; safe to run on every notebook open.
    /// </summary>
    public async Task<int> ArchiveRecoveredCopiesAsync(string id, CancellationToken ct = default)
    {
        var entries = await LoadNoteAsync(id, ct);
        static string? ParentOf(string? itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return null;
            var at = itemId.IndexOf("-recovered-", StringComparison.Ordinal);
            return at <= 0 ? null : itemId[..at];
        }

        var live = entries.Where(e => e.DeletedAt is null && !string.IsNullOrEmpty(e.ItemId)).ToList();
        var ids = live.Select(e => e.ItemId!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var copies = live.Where(e => ParentOf(e.ItemId) is { } parent && ids.Contains(parent)).ToList();
        if (copies.Count == 0) return 0;

        var archived = copies
            .Select(c => new NoteConflict(ParentOf(c.ItemId)!, c,
                NoteSyncMerger.EffectiveTime(c) is var t && t > DateTime.UnixEpoch ? t : DateTime.UtcNow))
            .ToList();
        await SaveConflictsAsync(id, archived, ct);

        var tombstones = copies
            .Select(c => NoteSyncMerger.Edited(c, ChatMessageHelper.SoftDelete(c)))
            .ToList();
        await CommitAsync(id, new(Entries: tombstones), ct);
        return copies.Count;
    }

    public async Task<List<NotebookDraft>> LoadDraftsAsync(string id, CancellationToken ct = default)
    {
        var drafts = new List<NotebookDraft>();
        foreach (var m in (await HeadersAsync(DraftNamespace(id), ct)).OrderByDescending(h => h.LastUpdated))
        {
            var row = await ReadAsync(m.Key, ct);
            if (row.Content != null) drafts.Add(JsonSerializer.Deserialize<NotebookDraft>(await crypto.DecryptAsync(
                await auth.GetOrCreateHistoryEncryptionKeyAsync(), row.Content, ct)) ?? throw new InvalidDataException("Invalid note draft."));
        }
        return drafts;
    }
    public async Task WriteDraftAsync(string id, NotebookDraft draft, CancellationToken ct = default)
    {
        var ns = DraftNamespace(id);
        var json = JsonSerializer.Serialize(draft);
        var key = await auth.GetOrCreateHistoryEncryptionKeyAsync();
        var cipher = await crypto.EncryptAsync(key, json, ct);
        if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(cipher) || json == cipher) throw new InvalidOperationException("Could not encrypt draft.");
        var meta = new NoteHeader(ns + draft.Session, draft.Session, ns, "Draft", DateTime.UtcNow.ToString("o"), false, null, null);
        if (!await ReplaceAsync(await ReadAsync(meta.Key, ct), meta, cipher, ct)) throw new IOException("Draft changed during save.");
    }
    public Task ClearDraftAsync(string id, string session, CancellationToken ct = default) => RemoveDraftRowAsync(DraftNamespace(id) + session, ct);
    private static DateTime Utc(string value) => DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();
    private static string WireFingerprint(NoteHeader meta) => meta.ContentFingerprint is {} fp && fp.StartsWith(Verified, StringComparison.Ordinal) ? fp[Verified.Length..] : meta.ContentFingerprint ?? "";

    public async Task<List<LocalNote>> LoadIndexAsync(CancellationToken ct = default) =>
        (await HeadersAsync(Namespace, ct)).Where(m => string.IsNullOrEmpty(m.DeletedAt))
        .OrderBy(m => m.SortOrder ?? 0).ThenByDescending(m => m.LastUpdated, StringComparer.Ordinal)
        .Select(m => new LocalNote(m.Id, m.Title, Utc(m.LastUpdated), m.IsPasswordProtected == true,
            m.SortOrder ?? 0, m.ProtectionClock(), m.TitleClock(), WireFingerprint(m))).ToList();

    public async Task<List<SyncManifestEntry>> LoadManifestEntriesAsync(bool backfillMissingFingerprints = false, CancellationToken ct = default)
    {
        using var trace = PerfTrace.Begin("notes.manifest");
        var headers = await HeadersAsync(Namespace, ct);
        var list = new List<SyncManifestEntry>(headers.Count);
        foreach (var header in headers)
        {
            var m = header;
            if (backfillMissingFingerprints && string.IsNullOrEmpty(m.DeletedAt) && m.ContentFingerprint?.StartsWith(Verified, StringComparison.Ordinal) != true)
            {
                await CommitAsync(m.Id, new(Repair: true), ct);
                m = (await ReadAsync(m.Key, ct)).Meta ?? m;
            }
            list.Add(new(m.Id, m.Title, Utc(m.LastUpdated).Ticks, WireFingerprint(m),
                string.IsNullOrEmpty(m.DeletedAt) ? null : Utc(m.DeletedAt).Ticks));
        }
        return list;
    }

    private async Task<List<ChatMessage>> DecodeAsync(NoteSnapshot row, CancellationToken ct)
    {
        if (row.Content is null && (row.Meta == null || !string.IsNullOrEmpty(row.Meta.DeletedAt))) return [];
        if (string.IsNullOrEmpty(row.Content)) throw new InvalidDataException("Notebook body is missing.");
        var json = await crypto.DecryptAsync(await auth.GetOrCreateHistoryEncryptionKeyAsync(), row.Content, ct);
        return NoteSyncMerger.OrderForDisplay(NoteSyncMerger.Normalize(
            JsonSerializer.Deserialize<List<ChatMessage>>(json) ?? throw new InvalidDataException("Invalid notebook body.")));
    }

    public async Task<List<ChatMessage>> LoadNoteAsync(string id, CancellationToken ct = default) =>
        await DecodeAsync(await ReadAsync(Key(Namespace, id), ct), ct);
    public async Task<string?> GetMetaTitleAsync(string id, CancellationToken ct = default) => (await ReadAsync(Key(Namespace, id), ct)).Meta?.Title;
    public async Task<NoteSyncPayload?> ReadPayloadAsync(string id, CancellationToken ct = default)
    {
        var row = await ReadAsync(Key(Namespace, id), ct);
        var m = row.Meta;
        return m == null || !string.IsNullOrEmpty(m.DeletedAt) ? null : Payload(m, await DecodeAsync(row, ct));
    }
    private static NoteSyncPayload Payload(NoteHeader m, List<ChatMessage> entries)
    {
        var fingerprint = SyncFingerprint.ForNote(m.Id, m.Title, entries, m.IsPasswordProtected == true,
            m.ProtectionClock(), m.TitleClock());
        return new(m.Id, m.Title, entries, m.IsPasswordProtected == true,
            m.ProtectionClock() == 0 ? null : m.ProtectionClock(),
            m.TitleClock() == 0 ? null : m.TitleClock(),
            Protocol: NoteSyncPayload.CurrentProtocol,
            Revision: fingerprint);
    }

    public async Task<NoteCommit> CommitAsync(string id, NoteMutation mutation, CancellationToken ct = default)
    {
        using var trace = PerfTrace.Begin($"note.commit {id}");
        var ns = Namespace;
        var key = Key(ns, id);
        var incoming = mutation.Entries == null ? null : NoteSyncMerger.Normalize(mutation.Entries);
        if (incoming is not null && incoming.Count > 0)
            incoming = await ExtractInlineImagesAsync(incoming, ct);
        var now = DateTime.UtcNow;
        for (var attempt = 0; ; attempt++)
        {
            if (attempt >= 8)
                throw new IOException("The notebook kept changing while saving. Try again.");
            ct.ThrowIfCancellationRequested();
            if (ns != Namespace) throw new InvalidOperationException("Notebook user changed during save.");
            var row = await ReadAsync(key, ct);
            var old = row.Meta;
            var m = old ?? new NoteHeader(key, id, ns, mutation.Title ?? "Untitled", now.ToString("o"), auth.IsAuthenticated, null, null,
                SortOrder: (await HeadersAsync(ns, ct)).Select(x => x.SortOrder ?? 0).DefaultIfEmpty(-1).Max() + 1);
            var deleted = string.IsNullOrEmpty(m.DeletedAt) ? 0 : Utc(m.DeletedAt).Ticks;
            if (mutation.DeleteTicks is long d)
            {
                if (deleted >= d) return new(false, WireFingerprint(m), null);
                if (mutation.Remote && deleted == 0 && old != null)
                {
                    var existing = await DecodeAsync(row, ct);
                    if (Math.Max(ChatMessageHelper.GetLatestContentTicks(existing), Math.Max(m.TitleClock(), m.ProtectionClock())) > d)
                        return new(false, SyncFingerprint.ForNote(id, m.Title, existing, m.IsPasswordProtected == true, m.ProtectionClock(), m.TitleClock()), Payload(m, existing));
                }
                var stamp = new DateTime(d, DateTimeKind.Utc).ToString("o");
                var tombstone = m with { DeletedAt = stamp, LastUpdated = stamp, ContentFingerprint = DeleteSyncPayload.AckValue(d) };
                if (await ReplaceAsync(row, tombstone, null, ct)) return new(true, tombstone.ContentFingerprint!, null);
                continue;
            }
            if (deleted != 0 && (incoming == null || ChatMessageHelper.GetLatestContentTicks(incoming) <= deleted))
            {
                if (!mutation.Remote && !mutation.Repair) throw new InvalidOperationException("Notebook was deleted before the edit was saved.");
                return new(false, WireFingerprint(m), null);
            }
            var local = await DecodeAsync(row, ct);
            var merge = incoming == null
                ? new MergeResult(local, [])
                : NoteSyncMerger.Merge(local, incoming,
                    detectConflicts: !mutation.LegacyPeer,
                    preferIncoming: !mutation.Remote);
            var entries = merge.Entries;
            if (!mutation.LegacyPeer && merge.Conflicts.Count > 0)
                await SaveConflictsAsync(id, merge.Conflicts, ct);
            var title = m.Title;
            var titleClock = m.TitleClock();
            if (mutation.Remote && old != null)
                ChatMessageHelper.TryResolveIncomingNoteTitle(mutation.Title, mutation.TitleTicks, m.Title, titleClock, id, out title, out titleClock);
            else if (mutation.Remote) titleClock = mutation.TitleTicks ?? 0;
            else if (mutation.TitleTicks.HasValue && (old == null || mutation.Title != title))
                (title, titleClock) = (mutation.Title ?? title, mutation.TitleTicks.Value);
            var locked = m.IsPasswordProtected == true;
            var lockClock = m.ProtectionClock();
            if (mutation.Remote)
                PasswordProtectionSync.TryResolve(mutation.Protected, mutation.ProtectionTicks, locked, lockClock, out locked, out lockClock);
            else if (mutation.Protected is bool flag && flag != locked)
                (locked, lockClock) = (flag, mutation.ProtectionTicks ?? now.Ticks);
            var fp = SyncFingerprint.ForNote(id, title, entries, locked, lockClock, titleClock);
            var previousFp = SyncFingerprint.ForNote(id, m.Title, local, m.IsPasswordProtected == true, m.ProtectionClock(), m.TitleClock());
            var changed = old == null || deleted != 0 || previousFp != fp;
            // Merge bookkeeping (ancestry, display position) must also be persisted, otherwise
            // the two devices keep rediscovering the same divergence on every exchange.
            var writeBody = changed || Bookkeeping(entries) != Bookkeeping(local);
            var next = m with { Title = title, TitleChangedTicks = titleClock, ExactTitle = titleClock.ToString(),
                IsPasswordProtected = locked, ProtectionChangedTicks = lockClock, ExactProtection = lockClock.ToString(),
                LastUpdated = changed ? now.ToString("o") : m.LastUpdated, DeletedAt = null, ContentFingerprint = Verified + fp };
            if (writeBody || m.ContentFingerprint != next.ContentFingerprint)
            {
                var json = JsonSerializer.Serialize(entries);
                var secret = await auth.GetOrCreateHistoryEncryptionKeyAsync();
                var cipher = await crypto.EncryptAsync(secret, json, ct);
                if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(cipher) || cipher == json)
                    throw new InvalidOperationException("Could not encrypt notebook.");
                if (ns != Namespace) throw new InvalidOperationException("Notebook user changed during save.");
                if (!await ReplaceAsync(row, next, cipher, ct)) continue;
            }
            return new(changed, fp, Payload(next, entries));
        }
    }
    /// <summary>
    /// Moves pasted screenshots out of the entry body into the blob store, leaving a short
    /// hash reference. Runs before merging so the compact form is what gets compared and sent.
    /// </summary>
    private async Task<List<ChatMessage>> ExtractInlineImagesAsync(List<ChatMessage> entries, CancellationToken ct)
    {
        if (_blobs is null)
            return entries;

        List<ChatMessage>? rewritten = null;
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var content = entry.Content;
            if (string.IsNullOrEmpty(content) || content.IndexOf("data:image/", StringComparison.OrdinalIgnoreCase) < 0)
                continue;

            var compact = await NoteImageBlobCodec.ExtractAsync(content, _blobs, ct);
            if (string.Equals(compact, content, StringComparison.Ordinal))
                continue;

            rewritten ??= entries.ToList();
            rewritten[i] = entry with { Content = compact };
        }
        return rewritten ?? entries;
    }

    private static string Bookkeeping(IEnumerable<ChatMessage> entries) =>
        string.Join(";", entries.Select(e =>
            $"{e.ItemId}|{e.NotePosition}|{e.NotePositionClock}|{(e.NoteAncestors is { Count: > 0 } a ? string.Join(",", a) : "")}"));

    public virtual async Task<DateTime> DeleteNoteAsync(string id, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        await CommitAsync(id, new(DeleteTicks: now.Ticks), ct);
        await DeleteSideRecordsAsync(id, ct);
        return now;
    }

    /// <summary>Drafts and earlier versions of a notebook that no longer exists.</summary>
    private async Task DeleteSideRecordsAsync(string id, CancellationToken ct)
    {
        foreach (var ns in new[] { DraftNamespace(id), ConflictNamespace(id) })
        {
            foreach (var header in await HeadersAsync(ns, ct))
                await RemoveDraftRowAsync(header.Key, ct);
        }
    }

    public async Task<bool> TryApplyRemoteDeleteAsync(string id, long deletedAtTicks, CancellationToken ct = default) =>
        (await ApplyRemoteDeleteAsync(id, deletedAtTicks, ct)).Changed;

    /// <summary>Applies a peer's tombstone. Returns the commit so the sender can be acked.</summary>
    public virtual async Task<NoteCommit> ApplyRemoteDeleteAsync(string id, long deletedAtTicks, CancellationToken ct = default)
    {
        var applied = await CommitAsync(id, new(Remote: true, DeleteTicks: deletedAtTicks), ct);
        if (applied.Changed) await DeleteSideRecordsAsync(id, ct);
        return applied;
    }
    public async Task<NotebookRestoreResult> RestoreNotebookAsync(NotebookRestore restore, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(restore.Id))
            throw new ArgumentException("A notebook id is required.", nameof(restore));

        var id = restore.Id.Trim();
        var ns = Namespace;
        var key = Key(ns, id);

        var incoming = NoteSyncMerger.Normalize(restore.Entries ?? []);
        incoming = restore.RestoreDeletedEntries
            ? incoming.Select(e => e with { DeletedAt = null }).ToList()
            : incoming.Where(e => e.DeletedAt is null).ToList();
        incoming = await ExtractInlineImagesAsync(incoming, ct);

        var now = DateTime.UtcNow;
        for (var attempt = 0; ; attempt++)
        {
            if (attempt >= 8)
                throw new IOException("The notebook kept changing while restoring. Try again.");
            ct.ThrowIfCancellationRequested();
            if (ns != Namespace)
                throw new InvalidOperationException("Notebook user changed during restore.");

            var row = await ReadAsync(key, ct);
            var old = row.Meta;
            var local = await DecodeAsync(row, ct);

            List<ChatMessage> entries;
            int imported;
            int skipped;

            if (restore.Overwrite)
            {
                entries = incoming;
                imported = incoming.Count;
                skipped = 0;
            }
            else
            {
                (entries, imported, skipped) = MergeRestoredEntries(
                    local, incoming, restore.AddMissingEntries, restore.RestoreDeletedEntries);
            }

            var wasDeleted = old is not null && !string.IsNullOrEmpty(old.DeletedAt);
            var useRestoreTitle = old is null || restore.Overwrite || wasDeleted ||
                                  string.IsNullOrWhiteSpace(old.Title) ||
                                  string.Equals(old.Title, id, StringComparison.Ordinal);
            var title = useRestoreTitle
                ? (string.IsNullOrWhiteSpace(restore.Title) ? (old?.Title ?? "Untitled") : restore.Title)
                : old!.Title;

            var titleClock = useRestoreTitle
                ? now.Ticks
                : old!.TitleClock();

            var keepLocalProtection = old is not null && !restore.Overwrite && !wasDeleted;
            var locked = keepLocalProtection
                ? old!.IsPasswordProtected == true
                : restore.IsPasswordProtected;
            var lockClock = keepLocalProtection
                ? old!.ProtectionClock()
                : now.Ticks;

            var sortOrder = old?.SortOrder ?? restore.SortOrder;
            var fingerprint = SyncFingerprint.ForNote(id, title, entries, locked, lockClock, titleClock);
            var previousFingerprint = old is null
                ? null
                : SyncFingerprint.ForNote(id, old.Title, local, old.IsPasswordProtected == true,
                    old.ProtectionClock(), old.TitleClock());
            var changed = old is null ||
                          !string.IsNullOrEmpty(old.DeletedAt) ||
                          !string.Equals(previousFingerprint, fingerprint, StringComparison.Ordinal);
            if (!changed)
                return new NotebookRestoreResult(false, id, imported, skipped);

            var head = old ?? new NoteHeader(
                key, id, ns, title, now.ToString("o"), auth.IsAuthenticated, null, null,
                IsPasswordProtected: false, SortOrder: sortOrder, ProtectionChangedTicks: 0, TitleChangedTicks: 0);
            var next = head with
            {
                Title = title,
                TitleChangedTicks = titleClock,
                ExactTitle = titleClock.ToString(),
                IsPasswordProtected = locked,
                ProtectionChangedTicks = lockClock,
                ExactProtection = lockClock.ToString(),
                LastUpdated = now.ToString("o"),
                DeletedAt = null,
                ContentFingerprint = Verified + fingerprint,
                SortOrder = sortOrder
            };

            var json = JsonSerializer.Serialize(entries);
            var secret = await auth.GetOrCreateHistoryEncryptionKeyAsync();
            var cipher = await crypto.EncryptAsync(secret, json, ct);
            if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(cipher) || cipher == json)
                throw new InvalidOperationException("Could not encrypt notebook.");

            if (ns != Namespace)
                throw new InvalidOperationException("Notebook user changed during restore.");

            if (await ReplaceAsync(row, next, cipher, ct))
                return new NotebookRestoreResult(true, id, imported, skipped);
        }
    }

    private static (List<ChatMessage> Entries, int Imported, int Skipped) MergeRestoredEntries(
        IReadOnlyList<ChatMessage> local,
        IReadOnlyList<ChatMessage> incoming,
        bool addMissingEntries,
        bool restoreDeletedEntries)
    {
        var entries = local.ToList();
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < entries.Count; i++)
        {
            var itemId = entries[i].ItemId;
            if (!string.IsNullOrEmpty(itemId))
                index[itemId] = i;
        }

        var imported = 0;
        var skipped = 0;
        foreach (var entry in incoming)
        {
            var itemId = entry.ItemId;
            if (string.IsNullOrEmpty(itemId))
            {
                skipped++;
                continue;
            }

            if (!index.TryGetValue(itemId, out var at))
            {
                if (!addMissingEntries)
                {
                    skipped++;
                    continue;
                }

                index[itemId] = entries.Count;
                entries.Add(entry);
                imported++;
                continue;
            }

            if (restoreDeletedEntries && entries[at].DeletedAt is not null)
            {
                entries[at] = entry with { DeletedAt = null };
                imported++;
            }
            else
            {
                // Merge keeps the user's current live entry, even if the backup body differs.
                skipped++;
            }
        }

        return (entries, imported, skipped);
    }

    public async Task SetPasswordProtectedAsync(string id, bool isProtected, long? protectionChangedTicks = null, CancellationToken ct = default) =>
        await CommitAsync(id, new(Protected: isProtected, ProtectionTicks: protectionChangedTicks), ct);
    public async Task ReorderNotesAsync(IReadOnlyList<string> orderedIds, CancellationToken ct = default)
    {
        var ns = Namespace;
        for (int i = 0; i < orderedIds.Count; i++) await SetOrderAsync(Key(ns, orderedIds[i]), i, ct);
    }
}
