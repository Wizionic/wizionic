using System.Net;
using System.Text.RegularExpressions;
using App.Core.Storage;
using App.Shared.Services;

namespace App.Shared.Services.Projects;

public sealed record ProjectNoteHit(
    string NoteId,
    string? EntryId,
    string Title,
    string Snippet,
    double Score);

public sealed record ProjectChatHit(
    string ChatId,
    string Title,
    string? MessageId,
    string Role,
    string Snippet,
    double Score);

public sealed class ProjectSearchResult
{
    public List<ProjectFileHit> Files { get; set; } = new();
    public List<ProjectNoteHit> Notes { get; set; } = new();
    public List<ProjectChatHit> Chats { get; set; } = new();
}

public interface IProjectSearchService
{
    Task<ProjectSearchResult> SearchAsync(
        string projectId,
        string query,
        CancellationToken ct = default);
}

/// <summary>
/// Project-scoped search across indexed files, linked notes, and project chats.
/// Search is local and bounded; no server calls.
/// </summary>
public sealed class ProjectSearchService : IProjectSearchService
{
    private const int MaxNotes = 10;
    private const int MaxChats = 10;

    private readonly ProjectRetrieval _retrieval;
    private readonly ProjectStore _projects;
    private readonly INoteStore _notes;
    private readonly IConversationStore _conversations;

    public ProjectSearchService(
        ProjectRetrieval retrieval,
        ProjectStore projects,
        INoteStore notes,
        IConversationStore conversations)
    {
        _retrieval = retrieval ?? throw new ArgumentNullException(nameof(retrieval));
        _projects = projects ?? throw new ArgumentNullException(nameof(projects));
        _notes = notes ?? throw new ArgumentNullException(nameof(notes));
        _conversations = conversations ?? throw new ArgumentNullException(nameof(conversations));
    }

    public async Task<ProjectSearchResult> SearchAsync(
        string projectId,
        string query,
        CancellationToken ct = default)
    {
        var result = new ProjectSearchResult();
        var words = QueryWords(query);
        if (string.IsNullOrWhiteSpace(projectId) || words.Length == 0)
            return result;

        result.Files = (await _retrieval.SearchAsync(projectId, query, 12, ct)).ToList();

        await SearchNotesAsync(projectId, words, result, ct);
        await SearchChatsAsync(projectId, words, result, ct);
        return result;
    }

    private async Task SearchNotesAsync(
        string projectId,
        string[] words,
        ProjectSearchResult result,
        CancellationToken ct)
    {
        List<LocalNote> noteIndex;
        try { noteIndex = await _notes.LoadIndexAsync(ct); }
        catch { noteIndex = new List<LocalNote>(); }

        var noteById = noteIndex.ToDictionary(n => n.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var row in (await _projects.IndexAsync())
                     .Where(r => r.Id.StartsWith(projectId + ":n:") && !ProjectStore.Deleted(r)))
        {
            ct.ThrowIfCancellationRequested();
            var link = await _projects.ReadAsync<ProjectNoteLink>(row.Id);
            if (link is null)
                continue;
            if (noteById.TryGetValue(link.NoteId, out var note) && note.IsPasswordProtected)
                continue;

            List<ChatMessage> entries;
            try { entries = await _notes.LoadNoteAsync(link.NoteId, ct); }
            catch { continue; }

            var title = string.IsNullOrWhiteSpace(link.Title) ? note?.Title ?? "Note" : link.Title;
            foreach (var entry in entries.Where(ChatMessageHelper.IsVisible))
            {
                if (!string.IsNullOrWhiteSpace(link.EntryId) &&
                    !string.Equals(entry.ItemId, link.EntryId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var plain = ToPlain(entry.Content, entry.ContentFormat);
                var score = Score(plain, words);
                if (score <= 0)
                    continue;

                var snippet = MakeSnippet(plain, words);
                if (snippet is null)
                    continue;

                result.Notes.Add(new ProjectNoteHit(
                    link.NoteId,
                    link.EntryId,
                    title,
                    snippet,
                    score));
            }
        }

        result.Notes = result.Notes
            .GroupBy(h => (h.NoteId, h.EntryId, h.Snippet))
            .Select(g => g.First())
            .OrderByDescending(h => h.Score)
            .Take(MaxNotes)
            .ToList();
    }

    private async Task SearchChatsAsync(
        string projectId,
        string[] words,
        ProjectSearchResult result,
        CancellationToken ct)
    {
        List<LocalConvo> index;
        try { index = await _conversations.LoadIndexAsync(ct); }
        catch { index = new List<LocalConvo>(); }

        var prefix = ProjectStore.ChatPrefix(projectId);
        List<string> linked;
        try { linked = await _projects.LinkedChatIdsAsync(projectId); }
        catch { linked = new List<string>(); }

        foreach (var convo in index
                     .Where(c => c.Id.StartsWith(prefix, StringComparison.Ordinal) ||
                                 linked.Contains(c.Id, StringComparer.OrdinalIgnoreCase))
                     .Take(30))
        {
            ct.ThrowIfCancellationRequested();
            List<ChatMessage> messages;
            try { messages = await _conversations.LoadConversationAsync(convo.Id, ct); }
            catch { continue; }

            foreach (var message in messages.Where(ChatMessageHelper.IsVisible))
            {
                var plain = ToPlain(message.Content, message.ContentFormat);
                var score = Score(plain, words);
                if (score <= 0)
                    continue;

                var snippet = MakeSnippet(plain, words);
                if (snippet is null)
                    continue;

                result.Chats.Add(new ProjectChatHit(
                    convo.Id,
                    convo.Title,
                    message.ItemId,
                    message.Role ?? "message",
                    snippet,
                    score));
            }
        }

        result.Chats = result.Chats
            .GroupBy(h => (h.ChatId, h.MessageId, h.Snippet))
            .Select(g => g.First())
            .OrderByDescending(h => h.Score)
            .Take(MaxChats)
            .ToList();
    }

    private static string[] QueryWords(string query) =>
        Regex.Matches((query ?? "").ToLowerInvariant(), @"[\p{L}\p{N}]{2,}")
            .Select(m => m.Value)
            .Distinct()
            .Take(80)
            .ToArray();

    private static int Score(string text, string[] words) =>
        words.Count(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));

    private static string ToPlain(string? content, string? contentFormat)
    {
        if (string.IsNullOrWhiteSpace(content))
            return "";

        var text = string.Equals(contentFormat, "html", StringComparison.OrdinalIgnoreCase) ||
                   content.Contains('<')
            ? ProjectRetrieval.HtmlToText(content)
            : content;
        return Regex.Replace(WebUtility.HtmlDecode(text), @"\s+", " ").Trim();
    }

    private static string? MakeSnippet(string text, string[] words)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var index = -1;
        var length = 0;
        foreach (var word in words)
        {
            var at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase);
            if (at >= 0 && (index < 0 || at < index))
            {
                index = at;
                length = word.Length;
            }
        }

        if (index < 0)
            return null;

        var start = Math.Max(0, index - 80);
        var end = Math.Min(text.Length, index + Math.Max(length, 1) + 180);
        var snippet = text[start..end].Trim();
        if (start > 0) snippet = "…" + snippet;
        if (end < text.Length) snippet += "…";
        return snippet;
    }
}

public sealed class NullProjectSearchService : IProjectSearchService
{
    public static readonly NullProjectSearchService Instance = new();

    public Task<ProjectSearchResult> SearchAsync(
        string projectId,
        string query,
        CancellationToken ct = default) =>
        Task.FromResult(new ProjectSearchResult());
}
