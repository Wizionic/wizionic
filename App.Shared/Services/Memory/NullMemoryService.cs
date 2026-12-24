using App.Core.Memory;

namespace App.Shared.Services.Memory;

/// <summary>No-op memory service for host/SSR. Real memory lives in the WASM/MAUI clients.</summary>
public sealed class NullMemoryService : IMemoryService
{
    public static readonly NullMemoryService Instance = new();
    private NullMemoryService() { }

    public event Action? Changed { add { } remove { } }
    public MemorySettings GetSettings() => new();
    public Task SaveSettingsAsync(MemorySettings settings, CancellationToken ct = default) => Task.CompletedTask;
    public Task<List<MemoryEntry>> LoadAsync(CancellationToken ct = default) => Task.FromResult(new List<MemoryEntry>());

    public Task<MemoryEntry> AddAsync(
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
        DateTime? validUntilUtc = null) =>
        Task.FromResult(new MemoryEntry { Id = MemoryIds.NewId(), Text = text ?? "" });

    public Task UpdateAsync(string id, string text, string kind, string scope, bool pinned, bool sensitive, CancellationToken ct = default) =>
        Task.CompletedTask;

    public Task DeleteAsync(string id, CancellationToken ct = default) => Task.CompletedTask;
    public Task DeleteAllAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task<List<MemoryScopeOption>> GetScopeOptionsAsync(CancellationToken ct = default) =>
        Task.FromResult(new List<MemoryScopeOption> { new(MemoryScopes.Global, "Global (all chats)") });
    public Task<MemoryPromptResult> BuildPromptBlockAsync(string query, string? conversationId, CancellationToken ct = default) =>
        Task.FromResult(MemoryPromptResult.Empty);
    public Task<string> ExportMarkdownAsync(bool includeSensitive = false, CancellationToken ct = default) =>
        Task.FromResult("");
    public Task<string> ExportJsonAsync(bool includeSensitive = false, CancellationToken ct = default) =>
        Task.FromResult("{}");
    public Task<int> ImportAsync(string content, CancellationToken ct = default) => Task.FromResult(0);
}
