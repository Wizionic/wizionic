using System.Text.Json;

namespace App.Core.Storage;

/// <summary>
/// Merges two notebook versions by entry instead of overwriting the whole notebook.
/// Entries are matched by <see cref="ChatMessage.ItemId"/>. The result is deterministic and
/// idempotent: two devices in the same state always agree, so echoes stop instead of looping.
/// Losing bodies are reported as <see cref="NoteConflict"/> values for the encrypted archive;
/// they are never inserted as extra visible entries.
/// </summary>
/// <summary>A losing body kept out of the notebook, shown as "Earlier version" on its entry.</summary>
public sealed record NoteConflict(string EntryId, ChatMessage Message, DateTime DetectedAt)
{
    public string VersionHash => SyncFingerprint.ForEntry(Message);
}

public sealed record MergeResult(List<ChatMessage> Entries, List<NoteConflict> Conflicts);

public static class NoteSyncMerger
{
    // Stable on old notebooks too: inspecting the same legacy body on two devices must
    // not manufacture two different entry IDs, timestamps, or manifest fingerprints.
    public static List<ChatMessage> Normalize(IEnumerable<ChatMessage> entries)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return entries.Select((entry, i) =>
        {
            var id = entry.ItemId;
            if (string.IsNullOrEmpty(id) || !seen.Add(id))
            {
                id = "legacy-" + SyncFingerprint.Compute($"{i}:{JsonSerializer.Serialize(entry, SyncJson.Options)}");
                seen.Add(id);
            }
            return entry with { ItemId = id, Timestamp = entry.Timestamp ?? entry.ModifiedAt ?? DateTime.UnixEpoch };
        }).ToList();
    }

    /// <summary>
    /// Applies the local display order. Positioned entries come first in position order;
    /// legacy or newly added entries without a position follow in their existing order.
    /// </summary>
    public static List<ChatMessage> OrderForDisplay(IEnumerable<ChatMessage> entries) =>
        entries.Select((entry, index) => (Entry: entry, Index: index))
            .OrderBy(item => item.Entry.NotePosition ?? int.MaxValue)
            .ThenBy(item => item.Index)
            .Select(item => item.Entry)
            .ToList();

    private static string Version(ChatMessage m) => SyncFingerprint.ForEntry(m);

    public static ChatMessage Edited(ChatMessage original, ChatMessage edit) => edit with
    {
        NoteAncestors = Version(original) == Version(edit) ? original.NoteAncestors : Ancestors(original.NoteAncestors, [Version(original)])
    };

    private static List<string>? Ancestors(IEnumerable<string>? a, IEnumerable<string>? b)
    {
        var ids = (a ?? []).Union(b ?? [], StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return ids.Count == 0 ? null : ids;
    }

    public static List<ChatMessage> MergeEntries(IReadOnlyList<ChatMessage> local, IReadOnlyList<ChatMessage> remote) =>
        Merge(local, remote).Entries;

    /// <summary>
    /// Convergent merge. The same pair of versions always produces the same notebook,
    /// whichever side is "local", and merging an echo is a no-op. Divergent versions are
    /// never turned into extra visible entries; the losing body is returned in
    /// <see cref="MergeResult.Conflicts"/> for the encrypted archive instead.
    /// </summary>
    public static MergeResult Merge(
        IReadOnlyList<ChatMessage>? localEntries,
        IReadOnlyList<ChatMessage>? remoteEntries,
        bool detectConflicts = true,
        bool preferIncoming = false)
    {
        var local = Normalize(localEntries ?? []);
        var remote = Normalize(remoteEntries ?? []);
        var rows = new Dictionary<string, ChatMessage>(StringComparer.OrdinalIgnoreCase);
        var conflicts = new List<NoteConflict>();
        var conflictIds = new HashSet<string>(StringComparer.Ordinal);

        // Entry order is device-local by design: a remote merge never reorders the notebook.
        // Local order is kept; entries we have never seen are appended in the incoming order.
        var order = new List<string>(local.Count + remote.Count);
        var ordered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in local)
            if (!string.IsNullOrEmpty(entry.ItemId) && ordered.Add(entry.ItemId!))
                order.Add(entry.ItemId!);
        foreach (var entry in remote)
            if (!string.IsNullOrEmpty(entry.ItemId) && ordered.Add(entry.ItemId!))
                order.Add(entry.ItemId!);

        void Add(ChatMessage m)
        {
            var id = m.ItemId!;
            if (!rows.TryGetValue(id, out var l)) { rows[id] = m; return; }
            if (l == m) return;

            var lv = SyncFingerprint.ForEntry(l);
            var rv = SyncFingerprint.ForEntry(m);
            var ancestry = Ancestors(l.NoteAncestors, m.NoteAncestors);

            ChatMessage winner;
            if (SameVisibleContent(l, m))
            {
                // Same text: keep one copy and just record both histories. Never a conflict.
                winner = PickStable(l, m, lv, rv);
            }
            else if (l.NoteAncestors?.Contains(rv) == true)
            {
                winner = l;
            }
            else if (m.NoteAncestors?.Contains(lv) == true)
            {
                winner = m;
            }
            else
            {
                // A local save is the user's explicit intent: keep their text and archive the
                // other version. Remote merges use the stable order instead.
                winner = preferIncoming ? m : PickStable(l, m, lv, rv);
                var loser = ReferenceEquals(winner, l) ? m : l;
                if (detectConflicts && loser.DeletedAt is null && !string.IsNullOrEmpty(loser.ItemId)
                    && !loser.ItemId!.Contains("-recovered-", StringComparison.Ordinal)
                    && conflictIds.Add(loser.ItemId! + ":" + (ReferenceEquals(winner, l) ? rv : lv)))
                {
                    conflicts.Add(new NoteConflict(id, loser, EffectiveTime(loser)));
                }
                // Remember both tips so a repeat merge sees a common history and stays quiet.
                ancestry = Ancestors(ancestry, [lv, rv]);
            }

            // Positions are presentation state, not content: only a local save may change them.
            var positionFrom = preferIncoming ? m : l;
            var background = PickBackground(l, m);
            rows[id] = winner with
            {
                NoteAncestors = ancestry,
                NotePosition = positionFrom.NotePosition,
                NotePositionClock = positionFrom.NotePositionClock,
                NoteBackgroundColor = background.Color,
                NoteBackgroundChangedTicks = background.Clock
            };
        }

        foreach (var entry in local) Add(entry);
        foreach (var entry in remote) Add(entry);

        var entries = OrderForDisplay(order
            .Where(rows.ContainsKey)
            .Select(id => rows[id]));
        return new MergeResult(entries, conflicts);
    }

    /// <summary>Total order on two concurrent versions; independent of argument order.</summary>
    private static ChatMessage PickStable(ChatMessage a, ChatMessage b, string ah, string bh)
    {
        var cmp = EffectiveTime(a).CompareTo(EffectiveTime(b));
        if (cmp != 0) return cmp > 0 ? a : b;
        if (a.DeletedAt.HasValue != b.DeletedAt.HasValue) return a.DeletedAt.HasValue ? a : b;
        cmp = string.CompareOrdinal(ah, bh);
        if (cmp != 0) return cmp > 0 ? a : b;
        return string.CompareOrdinal(a.ItemId ?? "", b.ItemId ?? "") >= 0 ? a : b;
    }

    private static (string? Color, long Clock, bool HasMetadata) Background(ChatMessage m)
    {
        var color = NotePaperStyle.NormalizeColor(m.NoteBackgroundColor);
        var hasMetadata = m.NoteBackgroundChangedTicks.HasValue || m.NoteBackgroundColor is not null;
        var clock = m.NoteBackgroundChangedTicks ??
                    (m.NoteBackgroundColor is not null ? m.ModifiedAt?.Ticks ?? m.Timestamp?.Ticks ?? 0 : 0);
        return (color, clock, hasMetadata);
    }

    /// <summary>Resolves paper independently from text so color-only edits do not create conflicts.</summary>
    private static (string? Color, long? Clock) PickBackground(ChatMessage a, ChatMessage b)
    {
        var first = Background(a);
        var second = Background(b);
        if (!first.HasMetadata && !second.HasMetadata)
            return (null, null);

        if (first.Clock != second.Clock)
            return first.Clock > second.Clock ? (first.Color, first.Clock) : (second.Color, second.Clock);

        var colorComparison = string.CompareOrdinal(first.Color ?? "", second.Color ?? "");
        if (colorComparison != 0)
            return colorComparison > 0 ? (first.Color, first.Clock) : (second.Color, second.Clock);

        if (first.HasMetadata != second.HasMetadata)
            return first.HasMetadata ? (first.Color, first.Clock) : (second.Color, second.Clock);

        return (first.Color, first.Clock);
    }

    private static bool SameVisibleContent(ChatMessage a, ChatMessage b) =>
        string.Equals(a.Content ?? "", b.Content ?? "", StringComparison.Ordinal)
        && string.Equals(a.ContentFormat ?? "", b.ContentFormat ?? "", StringComparison.OrdinalIgnoreCase)
        && a.DeletedAt.HasValue == b.DeletedAt.HasValue
        && string.Equals(a.Role ?? "", b.Role ?? "", StringComparison.OrdinalIgnoreCase)
        && string.Equals(AttachmentsKey(a), AttachmentsKey(b), StringComparison.Ordinal)
        && string.Equals(AudioKey(a), AudioKey(b), StringComparison.Ordinal);

    private static string AttachmentsKey(ChatMessage m) => m.Attachments is { Count: > 0 }
        ? string.Join(";", m.Attachments.Select(a =>
            $"{a.Name}|{a.ContentType}|{a.Size}|{SyncFingerprint.Compute(a.DataBase64 ?? "")}"))
        : "";

    private static string AudioKey(ChatMessage m) => m.AudioClips is { Count: > 0 }
        ? string.Join(";", m.AudioClips.Select(c => c.Id))
        : "";

    public static DateTime EffectiveTime(ChatMessage m) =>
        new[] { m.Timestamp, m.ModifiedAt, m.DeletedAt }.Max() ?? DateTime.UnixEpoch;
}

