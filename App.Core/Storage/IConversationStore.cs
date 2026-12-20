namespace App.Core.Storage;

public interface IConversationStore
{
    Task<List<LocalConvo>> LoadIndexAsync(CancellationToken ct = default);
    Task<List<SyncManifestEntry>> LoadManifestEntriesAsync(bool backfillMissingFingerprints = false, CancellationToken ct = default);

    Task<List<ChatMessage>> LoadConversationAsync(string id, CancellationToken ct = default);
    Task SaveConversationAsync(string id, List<ChatMessage> messages, CancellationToken ct = default);
    Task<DateTime> DeleteConversationAsync(string id, CancellationToken ct = default);
    /// <summary>Deletes several conversations locally and returns each tombstone timestamp for sync.</summary>
    Task<IReadOnlyList<(string Id, DateTime DeletedAt)>> DeleteConversationsAsync(
        IReadOnlyCollection<string> ids, CancellationToken ct = default);

    Task<string?> GetMetaTitleAsync(string id, CancellationToken ct = default);
    Task<(string Title, bool TitleIsCustom)> GetMetaTitleInfoAsync(string id, CancellationToken ct = default);
    Task SetConversationTitleAsync(string id, string title, CancellationToken ct = default);
    Task UpdateIndexAfterSaveAsync(string id, List<ChatMessage> messages, List<LocalConvo> currentIndex, CancellationToken ct = default);

    Task<string?> GetLastConvoIdAsync(CancellationToken ct = default);
    Task SetLastConvoIdAsync(string id, CancellationToken ct = default);

    Task<bool> ShouldAcceptIncomingContentAsync(string id, List<ChatMessage> messages, CancellationToken ct = default);
    Task<bool> TryApplyRemoteDeleteAsync(string id, long deletedAtTicks, CancellationToken ct = default);

    Task SetConversationSyncEnabledAsync(string id, bool enabled, CancellationToken ct = default);

    /// <summary>
    /// Marks a chat as password-protected (or clears protection).
    /// Unlocking is done in the UI by verifying the account password; this only stores the flag.
    /// When <paramref name="protectionChangedTicks"/> is null, stamps UtcNow (local user action).
    /// Sync should pass the remote peer's ticks so LWW converges correctly.
    /// </summary>
    Task SetPasswordProtectedAsync(string id, bool isProtected, long? protectionChangedTicks = null, CancellationToken ct = default);

    /// <summary>
    /// Pins/unpins a chat above the unpinned sidebar group.
    /// When <paramref name="pinnedChangedTicks"/> is null, stamps UtcNow (local action).
    /// Remote sync passes the peer's ticks so pin LWW converges.
    /// </summary>
    Task SetConversationPinnedAsync(string id, bool pinned, long? pinnedChangedTicks = null, CancellationToken ct = default);

    /// <summary>
    /// Sets sidebar order for chats (stable sort; does not change LastUpdated).
    /// </summary>
    Task ReorderConversationsAsync(IReadOnlyList<string> orderedIds, CancellationToken ct = default);

    /// <summary>
    /// Restores a conversation snapshot (backup import). Clears a local tombstone and
    /// writes the title/flags from the backup. The restored chat is stamped as updated
    /// now so the normal sync layer can propagate it.
    /// </summary>
    Task<ConversationRestoreResult> RestoreConversationAsync(
        ConversationRestore restore,
        CancellationToken ct = default);
}

public sealed record ConversationRestore(
    string Id,
    string Title,
    IReadOnlyList<ChatMessage> Messages,
    bool IsPinned = false,
    long PinnedChangedTicks = 0,
    bool IsPasswordProtected = false,
    long ProtectionChangedTicks = 0,
    int SortOrder = 0);

public sealed record ConversationRestoreResult(bool Changed, string Id);