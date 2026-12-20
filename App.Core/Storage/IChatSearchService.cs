namespace App.Core.Storage;

/// <summary>Local keyword search across regular sidebar conversations.</summary>
public interface IChatSearchService
{
    Task<IReadOnlyList<ChatSearchHit>> SearchAsync(
        string query,
        IReadOnlyCollection<string> visibleConversationIds,
        IReadOnlySet<string>? unlockedConversationIds = null,
        int max = 20,
        IProgress<ChatSearchProgress>? progress = null,
        CancellationToken ct = default);
}

public sealed record ChatSearchHit(
    string ConversationId,
    string ConversationTitle,
    string MessageItemId,
    string Snippet,
    string Role,
    DateTime? Timestamp,
    float Score);

public readonly record struct ChatSearchProgress(int Searched, int Total);
