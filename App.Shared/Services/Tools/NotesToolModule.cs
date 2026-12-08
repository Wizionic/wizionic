using System.ComponentModel;
using System.Text;
using App.Core.Storage;
using App.Core.Tools;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using ChatMessage = App.Core.Storage.ChatMessage;

namespace App.Shared.Services.Tools;

/// <summary>
/// Native notes tools: list/create notebooks, add/append entries (text + optional chat images).
/// Resolves <see cref="INoteStore"/> at call time (same DI pattern as Gallery/Calendar tools).
/// </summary>
public sealed class NotesToolModule : IToolModule
{
    private readonly IServiceProvider _services;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConversationMediaBuffer _media;
    private readonly IToolConversationContext _convoCtx;
    private readonly IToolExecutionTrace _trace;
    private readonly INotesSearchService _search;

    public NotesToolModule(
        IServiceProvider services,
        IServiceScopeFactory scopeFactory,
        IConversationMediaBuffer media,
        IToolConversationContext convoCtx,
        IToolExecutionTrace trace,
        INotesSearchService search)
    {
        _services = services;
        _scopeFactory = scopeFactory;
        _media = media;
        _convoCtx = convoCtx;
        _trace = trace;
        _search = search;
    }

    public string ModuleName => "Notes";
    public bool IsAvailable => true;

    public IReadOnlyList<AITool> GetTools() =>
    [
        AIFunctionFactory.Create(ListNotebooksAsync,
            new AIFunctionFactoryOptions
            {
                Name = "list_notebooks",
                Description =
                    "List the user's notebooks (id and title). " +
                    "Use before add_note_entry when the user names a notebook."
            }),
        AIFunctionFactory.Create(SearchNotesAsync,
            new AIFunctionFactoryOptions
            {
                Name = "search_notes",
                Description =
                    "Search the user's notebooks by keyword. Use this BEFORE list_note_entries " +
                    "when the user asks what they wrote, to find a topic, or to look something up in notes. " +
                    "Password-protected notebooks are skipped until unlocked in the Notes UI. " +
                    "Returns notebook_id, entry_id, and a short snippet."
            }),
        AIFunctionFactory.Create(ListNoteEntriesAsync,
            new AIFunctionFactoryOptions
            {
                Name = "list_note_entries",
                Description =
                    "List entries in a notebook (entry_id, preview, attachment count). " +
                    "Use before append_to_note_entry to pick the right entry_id."
            }),
        AIFunctionFactory.Create(CreateNotebookAsync,
            new AIFunctionFactoryOptions
            {
                Name = "create_notebook",
                Description =
                    "Create a new empty notebook with the given title. " +
                    "Returns notebook_id. Then call add_note_entry to add content."
            }),
        AIFunctionFactory.Create(AddNoteEntryAsync,
            new AIFunctionFactoryOptions
            {
                Name = "add_note_entry",
                Description =
                    "Add a new entry to a notebook. " +
                    "notebook_name is fuzzy-matched; creates the notebook if create_if_missing is true (default). " +
                    "text is stored as a note entry (HTML-friendly). " +
                    "Optional generation_id attaches a recent chat-generated image to the entry " +
                    "(same buffer as save_to_gallery). Omit generation_id to attach the latest chat image when include_latest_image is true."
            }),
        AIFunctionFactory.Create(AppendToNoteEntryAsync,
            new AIFunctionFactoryOptions
            {
                Name = "append_to_note_entry",
                Description =
                    "Append text and/or an image to an existing note entry (entry_id from list_note_entries). " +
                    "Text is appended as a new paragraph. Images are added as attachments."
            }),
        AIFunctionFactory.Create(UpdateNoteEntryAsync,
            new AIFunctionFactoryOptions
            {
                Name = "update_note_entry",
                Description =
                    "Replace the full content of an existing note entry. " +
                    "ONLY call this when the user explicitly asked to save/overwrite/update that note " +
                    "(or confirmed a chat draft looks good to save). " +
                    "Do not call it for summarize, explain, or rewrite-in-chat. " +
                    "overwrite_confirmed must be true. Prefer compact HTML " +
                    "(headings, <ol><li data-list=\"bullet\"> lists). notebook is id or title; " +
                    "entry_id from the open-note context or list_note_entries."
            })
    ];

    private NotesWorkScope OpenScope()
    {
        try
        {
            var store = _services.GetService<INoteStore>();
            if (store != null)
            {
                return new NotesWorkScope(
                    store,
                    _services.GetService<INotesSyncBridge>(),
                    owned: null);
            }
        }
        catch
        {
            // Singleton → scoped
        }

        var scope = _scopeFactory.CreateScope();
        return new NotesWorkScope(
            scope.ServiceProvider.GetRequiredService<INoteStore>(),
            scope.ServiceProvider.GetService<INotesSyncBridge>(),
            scope);
    }

    private sealed class NotesWorkScope : IDisposable
    {
        public INoteStore Store { get; }
        public INotesSyncBridge? Sync { get; }
        private readonly IServiceScope? _owned;

        public NotesWorkScope(INoteStore store, INotesSyncBridge? sync, IServiceScope? owned)
        {
            Store = store;
            Sync = sync;
            _owned = owned;
        }

        public void Dispose() => _owned?.Dispose();
    }

    [Description("Search notebooks by keyword.")]
    private async Task<string> SearchNotesAsync(
        [Description("Search query (topic, phrase, or keywords).")] string query,
        [Description("Max hits to return (1-20). Default 8.")] int max = 8)
    {
        max = Math.Clamp(max, 1, 20);
        _trace.Record($"📝 search_notes(query=\"{query}\", max={max})");
        if (string.IsNullOrWhiteSpace(query))
            return "search_notes failed: query is required.";

        try
        {
            var hits = await _search.SearchAsync(query.Trim(), max);
            if (hits.Count == 0)
                return "No matching notes. Protected notebooks are skipped until unlocked. Try different keywords or list_notebooks.";

            var sb = new StringBuilder();
            sb.AppendLine("Note search results:");
            foreach (var h in hits)
            {
                sb.AppendLine(
                    $"- notebook_id={h.NotebookId} title=\"{h.NotebookTitle}\" entry_id={h.EntryId} snippet=\"{h.Snippet}\"");
            }
            return sb.ToString().TrimEnd();
        }
        catch (Exception ex)
        {
            _trace.Record($"   ❌ {ex.Message}");
            return "search_notes failed: " + ex.Message;
        }
    }

    [Description("List notebooks.")]
    private async Task<string> ListNotebooksAsync()
    {
        _trace.Record("📝 list_notebooks()");
        try
        {
            using var work = OpenScope();
            var notes = await work.Store.LoadIndexAsync();
            if (notes.Count == 0)
                return "No notebooks yet. create_notebook or add_note_entry (with create_if_missing) will create one.";

            var sb = new StringBuilder();
            sb.AppendLine("Notebooks:");
            foreach (var n in notes.OrderBy(x => x.SortOrder).ThenByDescending(x => x.LastUpdated))
            {
                var lockMark = n.IsPasswordProtected ? " [password-protected]" : "";
                sb.AppendLine(
                    $"- notebook_id={n.Id} title=\"{n.Title}\"{lockMark} updated={n.LastUpdated.ToLocalTime():yyyy-MM-dd HH:mm}");
            }
            return sb.ToString().TrimEnd();
        }
        catch (Exception ex)
        {
            _trace.Record($"   ❌ {ex.Message}");
            return "Failed to list notebooks: " + ex.Message;
        }
    }

    [Description("List entries in a notebook.")]
    private async Task<string> ListNoteEntriesAsync(
        [Description("Notebook id or title fragment.")] string notebook,
        [Description("Max entries to return (1-40). Default 20.")] int max = 20)
    {
        max = Math.Clamp(max, 1, 40);
        _trace.Record($"📝 list_note_entries(notebook=\"{notebook}\", max={max})");
        try
        {
            using var work = OpenScope();
            var notes = await work.Store.LoadIndexAsync();
            var note = ResolveNotebook(notes, notebook);
            if (note is null)
                return $"No notebook matched \"{notebook}\". Call list_notebooks.";

            if (note.IsPasswordProtected)
                return $"Notebook \"{note.Title}\" is password-protected and cannot be read via tools while locked.";

            var entries = await work.Store.LoadNoteAsync(note.Id);
            var visible = entries.Where(ChatMessageHelper.IsVisible).ToList();
            if (visible.Count == 0)
                return $"Notebook \"{note.Title}\" (id={note.Id}) has no entries yet.";

            var sb = new StringBuilder();
            sb.AppendLine($"Entries in \"{note.Title}\" (notebook_id={note.Id}), newest last:");
            var take = visible.TakeLast(max).ToList();
            var startIndex = Math.Max(0, visible.Count - take.Count);
            for (var i = 0; i < take.Count; i++)
            {
                var e = take[i];
                var preview = PreviewText(e.Content, 120);
                var att = e.Attachments?.Count ?? 0;
                var attMark = att > 0 ? $" attachments={att}" : "";
                sb.AppendLine(
                    $"- entry_id={e.ItemId} index={startIndex + i}{attMark} preview=\"{preview}\"");
            }
            if (visible.Count > max)
                sb.AppendLine($"… {visible.Count - max} older entr(y/ies) omitted.");
            return sb.ToString().TrimEnd();
        }
        catch (Exception ex)
        {
            _trace.Record($"   ❌ {ex.Message}");
            return "Failed to list note entries: " + ex.Message;
        }
    }

    [Description("Create a new notebook.")]
    private async Task<string> CreateNotebookAsync(
        [Description("Title for the new notebook.")] string title,
        [Description("Optional first entry text.")] string? initial_text = null)
    {
        _trace.Record($"📝 create_notebook(title=\"{title}\")");
        if (string.IsNullOrWhiteSpace(title))
            return "create_notebook failed: title is required.";

        try
        {
            using var work = OpenScope();
            var id = Guid.NewGuid().ToString("N");
            var t = title.Trim();
            var entries = new List<ChatMessage>();
            if (!string.IsNullOrWhiteSpace(initial_text))
            {
                entries.Add(MakeTextEntry(initial_text.Trim()));
            }

            await work.Store.CommitAsync(id, new(t, entries, DateTime.UtcNow.Ticks));
            work.Sync?.ScheduleAutoSyncNoteAfterLocalSave(id, t);
            await LinkProjectNoteAsync(id, entries.FirstOrDefault()?.ItemId, t);

            _trace.Record($"   ✅ notebook_id={id}");
            return entries.Count == 0
                ? $"Created notebook_id={id} title=\"{t}\" (empty). Use add_note_entry to add content."
                : $"Created notebook_id={id} title=\"{t}\" with 1 entry (entry_id={entries[0].ItemId}).";
        }
        catch (Exception ex)
        {
            _trace.Record($"   ❌ {ex.Message}");
            return "create_notebook failed: " + ex.Message;
        }
    }

    [Description("Add a new entry to a notebook.")]
    private async Task<string> AddNoteEntryAsync(
        [Description("Notebook title fragment or notebook_id.")] string notebook_name,
        [Description("Text body for the new entry (plain text or simple HTML/markdown).")] string? text = null,
        [Description("If true (default), create the notebook when no match is found.")] bool create_if_missing = true,
        [Description("Optional generation_id of a chat-generated image to attach.")] string? generation_id = null,
        [Description("If true and no generation_id, attach the most recent chat image.")] bool include_latest_image = false,
        [Description("Optional image file name when attaching.")] string? image_name = null)
    {
        _trace.Record(
            $"📝 add_note_entry(notebook=\"{notebook_name}\", hasText={!string.IsNullOrWhiteSpace(text)}, " +
            $"gen={generation_id ?? (include_latest_image ? "latest" : "none")})");

        if (string.IsNullOrWhiteSpace(notebook_name))
            return "add_note_entry failed: notebook_name is required.";

        if (string.IsNullOrWhiteSpace(text) && string.IsNullOrWhiteSpace(generation_id) && !include_latest_image)
            return "add_note_entry failed: provide text and/or an image (generation_id or include_latest_image=true).";

        try
        {
            using var work = OpenScope();
            var notes = await work.Store.LoadIndexAsync();
            var note = ResolveNotebook(notes, notebook_name);
            string notebookId;
            string title;

            if (note is null)
            {
                if (!create_if_missing)
                    return $"No notebook matched \"{notebook_name}\". Call list_notebooks or set create_if_missing=true.";

                notebookId = Guid.NewGuid().ToString("N");
                title = notebook_name.Trim();
            }
            else
            {
                if (note.IsPasswordProtected)
                    return $"Notebook \"{note.Title}\" is password-protected; unlock it in the Notes UI first.";
                notebookId = note.Id;
                title = note.Title;
            }

            List<Attachment>? attachments = null;
            string? usedGen = null;
            if (!string.IsNullOrWhiteSpace(generation_id) || include_latest_image)
            {
                if (!TryResolveImage(generation_id, include_latest_image, image_name, out var att, out usedGen, out var err))
                    return "add_note_entry failed: " + err;
                attachments = [att];
            }

            var entry = MakeTextEntry(text ?? "", attachments);
            await work.Store.CommitAsync(notebookId, new(title, [entry]));
            work.Sync?.ScheduleAutoSyncNoteAfterLocalSave(notebookId, title);
            await LinkProjectNoteAsync(notebookId, entry.ItemId, title);

            var imgNote = usedGen is null ? "" : $" image generation_id={usedGen}";
            _trace.Record($"   ✅ entry_id={entry.ItemId} notebook_id={notebookId}");
            return $"Added entry_id={entry.ItemId} to notebook_id={notebookId} title=\"{title}\".{imgNote}";
        }
        catch (Exception ex)
        {
            _trace.Record($"   ❌ {ex.Message}");
            return "add_note_entry failed: " + ex.Message;
        }
    }

    [Description("Append text and/or an image to an existing entry.")]
    private async Task<string> AppendToNoteEntryAsync(
        [Description("Notebook id or title.")] string notebook,
        [Description("entry_id from list_note_entries.")] string entry_id,
        [Description("Text to append (new paragraph).")] string? text = null,
        [Description("Optional generation_id of a chat image to attach.")] string? generation_id = null,
        [Description("If true and no generation_id, attach the most recent chat image.")] bool include_latest_image = false,
        [Description("Optional image file name when attaching.")] string? image_name = null)
    {
        _trace.Record(
            $"📝 append_to_note_entry(notebook=\"{notebook}\", entry={entry_id}, " +
            $"hasText={!string.IsNullOrWhiteSpace(text)}, gen={generation_id ?? (include_latest_image ? "latest" : "none")})");

        if (string.IsNullOrWhiteSpace(entry_id))
            return "append_to_note_entry failed: entry_id is required.";

        if (string.IsNullOrWhiteSpace(text) && string.IsNullOrWhiteSpace(generation_id) && !include_latest_image)
            return "append_to_note_entry failed: provide text and/or an image.";

        try
        {
            using var work = OpenScope();
            var notes = await work.Store.LoadIndexAsync();
            var note = ResolveNotebook(notes, notebook);
            if (note is null)
                return $"No notebook matched \"{notebook}\".";
            if (note.IsPasswordProtected)
                return $"Notebook \"{note.Title}\" is password-protected.";

            var entries = await work.Store.LoadNoteAsync(note.Id);
            var idx = entries.FindIndex(e =>
                string.Equals(e.ItemId, entry_id, StringComparison.OrdinalIgnoreCase)
                && e.DeletedAt is null);
            if (idx < 0)
                return $"No entry_id={entry_id} in notebook \"{note.Title}\".";

            var existing = entries[idx];
            var content = existing.Content ?? "";
            if (!string.IsNullOrWhiteSpace(text))
            {
                var appendHtml = TextToHtmlParagraphs(text.Trim());
                if (NoteContentFormatter.IsHtml(existing.ContentFormat) || LooksLikeHtml(content))
                {
                    content = (content ?? "").TrimEnd() + appendHtml;
                }
                else if (string.IsNullOrWhiteSpace(content))
                {
                    content = text.Trim();
                }
                else
                {
                    content = content.TrimEnd() + "\n\n" + text.Trim();
                }
            }

            List<Attachment>? attachments = existing.Attachments is { Count: > 0 }
                ? new List<Attachment>(existing.Attachments)
                : null;

            string? usedGen = null;
            if (!string.IsNullOrWhiteSpace(generation_id) || include_latest_image)
            {
                if (!TryResolveImage(generation_id, include_latest_image, image_name, out var att, out usedGen, out var err))
                    return "append_to_note_entry failed: " + err;
                attachments ??= new List<Attachment>();
                attachments.Add(att);
            }

            var format = existing.ContentFormat;
            if (string.IsNullOrWhiteSpace(format) && LooksLikeHtml(content))
                format = NoteContentFormatter.FormatHtml;
            if (!string.IsNullOrWhiteSpace(text) && (NoteContentFormatter.IsHtml(format) || LooksLikeHtml(content)))
                format = NoteContentFormatter.FormatHtml;

            entries[idx] = ChatMessageHelper.TouchModified(
                existing with { Attachments = attachments },
                content: content,
                contentFormat: format);

            await work.Store.CommitAsync(note.Id, new(note.Title, [NoteSyncMerger.Edited(existing, entries[idx])]));
            work.Sync?.ScheduleAutoSyncNoteAfterLocalSave(note.Id, note.Title);
            await LinkProjectNoteAsync(note.Id, entry_id, note.Title);

            var imgNote = usedGen is null ? "" : $" Attached image generation_id={usedGen}.";
            _trace.Record($"   ✅ appended entry_id={entry_id}");
            return $"Updated entry_id={entry_id} in notebook \"{note.Title}\".{imgNote}";
        }
        catch (Exception ex)
        {
            _trace.Record($"   ❌ {ex.Message}");
            return "append_to_note_entry failed: " + ex.Message;
        }
    }

    [Description("Replace the full content of an existing note entry.")]
    private async Task<string> UpdateNoteEntryAsync(
        [Description("Notebook id or title.")] string notebook,
        [Description("entry_id from list_note_entries or the open-note context.")] string entry_id,
        [Description("Replacement body (markdown or HTML).")] string text,
        [Description("Must be true only when the user explicitly asked to save/overwrite/update the existing note.")] bool overwrite_confirmed = false)
    {
        _trace.Record($"📝 update_note_entry(notebook=\"{notebook}\", entry={entry_id}, confirmed={overwrite_confirmed})");

        if (!overwrite_confirmed)
        {
            _trace.Record("   ⛔ overwrite not confirmed — left notebook unchanged");
            return "Did not change the notebook. Show the result in chat first. " +
                   "Call update_note_entry again with overwrite_confirmed=true only after the user explicitly asks to save or overwrite the existing note.";
        }

        if (string.IsNullOrWhiteSpace(entry_id))
            return "update_note_entry failed: entry_id is required.";
        if (string.IsNullOrWhiteSpace(text))
            return "update_note_entry failed: text is required.";

        try
        {
            using var work = OpenScope();
            var notes = await work.Store.LoadIndexAsync();
            var note = ResolveNotebook(notes, notebook);
            if (note is null)
                return $"No notebook matched \"{notebook}\".";
            if (note.IsPasswordProtected)
                return $"Notebook \"{note.Title}\" is password-protected.";

            var entries = await work.Store.LoadNoteAsync(note.Id);
            var idx = entries.FindIndex(e =>
                string.Equals(e.ItemId, entry_id, StringComparison.OrdinalIgnoreCase)
                && e.DeletedAt is null);
            if (idx < 0)
                return $"No entry_id={entry_id} in notebook \"{note.Title}\".";

            var existing = entries[idx];
            var html = NoteContentFormatter.ToQuillHtml(text);
            entries[idx] = ChatMessageHelper.TouchModified(
                existing,
                content: html,
                contentFormat: NoteContentFormatter.FormatHtml);

            await work.Store.CommitAsync(note.Id, new(note.Title, [NoteSyncMerger.Edited(existing, entries[idx])]));
            work.Sync?.ScheduleAutoSyncNoteAfterLocalSave(note.Id, note.Title);
            await LinkProjectNoteAsync(note.Id, entry_id, note.Title);

            _trace.Record($"   ✅ replaced entry_id={entry_id}");
            return $"Replaced entry_id={entry_id} in notebook \"{note.Title}\" (notebook_id={note.Id}).";
        }
        catch (Exception ex)
        {
            _trace.Record($"   ❌ {ex.Message}");
            return "update_note_entry failed: " + ex.Message;
        }
    }

    // ── helpers ────────────────────────────────────────────────────────────

    /// <summary>When saving from a project chat, also file a live note link into that project.</summary>
    private async Task LinkProjectNoteAsync(string noteId, string? entryId, string title)
    {
        var convo = _convoCtx.ConversationId;
        var project = convo is null ? null : ProjectStore.ProjectFromChat(convo);
        if (project is null) return;
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<ProjectStore>();
            var sync = scope.ServiceProvider.GetService<App.Core.Sync.ISyncService>();
            // Reuse an existing link for this note in the project instead of duplicating.
            string? linkId = null;
            long createdTicks = 0;
            foreach (var row in (await store.IndexAsync()).Where(r => r.Id.StartsWith(project + ":n:") && !ProjectStore.Deleted(r)))
            {
                var l = await store.ReadAsync<ProjectNoteLink>(row.Id);
                if (l?.NoteId == noteId) { linkId = row.Id; createdTicks = l.CreatedTicks; break; }
            }
            linkId ??= project + ":n:" + Guid.NewGuid().ToString("N");
            await store.SaveAsync(linkId, title, new ProjectNoteLink(noteId, entryId, title, convo, createdTicks > 0 ? createdTicks : DateTime.UtcNow.Ticks));
            sync?.ScheduleProjectSync();
        }
        catch { /* linking is best-effort; the note itself is already saved */ }
    }

    private bool TryResolveImage(
        string? generationId,
        bool includeLatest,
        string? imageName,
        out Attachment attachment,
        out string? usedGenId,
        out string error)
    {
        attachment = null!;
        usedGenId = null;
        error = "";
        var convoId = _convoCtx.ConversationId ?? "_default";

        BufferedImage? img = null;
        if (!string.IsNullOrWhiteSpace(generationId)
            && _media.TryGetImage(convoId, generationId, out var byId) && byId != null)
        {
            img = byId;
        }
        else if (includeLatest || string.IsNullOrWhiteSpace(generationId))
        {
            if (_media.TryGetLatestImage(convoId, out var latest) && latest != null)
                img = latest;
        }

        if (img is null)
        {
            error = "no chat image available. Generate an image first, or pass generation_id / include_latest_image=true.";
            return false;
        }

        var b64 = NormalizeBase64(img.Base64);
        if (string.IsNullOrEmpty(b64))
        {
            error = "image data was empty.";
            return false;
        }

        long size;
        try { size = Convert.FromBase64String(b64).LongLength; }
        catch
        {
            error = "invalid image base64.";
            return false;
        }

        var name = string.IsNullOrWhiteSpace(imageName)
            ? (img.Name ?? "note-image.png")
            : imageName.Trim();
        var ct = string.IsNullOrWhiteSpace(img.ContentType) ? "image/png" : img.ContentType;
        attachment = new Attachment(name, ct, b64, size);
        usedGenId = img.GenerationId;
        return true;
    }

    private static ChatMessage MakeTextEntry(string text, List<Attachment>? attachments = null)
    {
        var html = string.IsNullOrWhiteSpace(text) ? "" : NoteContentFormatter.ToQuillHtml(text);
        // Prefer HTML so Notes Quill display is consistent; empty content ok if image-only
        var format = string.IsNullOrEmpty(html) && attachments is { Count: > 0 }
            ? NoteContentFormatter.FormatHtml
            : (string.IsNullOrEmpty(html) ? null : NoteContentFormatter.FormatHtml);

        if (string.IsNullOrEmpty(html) && attachments is { Count: > 0 })
            html = "<p><br></p>";

        return ChatMessageHelper.Normalize(new ChatMessage(
            Role: "user",
            Content: html,
            Timestamp: DateTime.UtcNow,
            ContentFormat: format,
            Attachments: attachments));
    }

    private static string TextToHtmlParagraphs(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";

        // Already HTML
        if (LooksLikeHtml(text))
            return text.Trim();

        var parts = text.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            parts = [text.Trim()];

        var sb = new StringBuilder();
        foreach (var p in parts)
        {
            var escaped = System.Net.WebUtility.HtmlEncode(p).Replace("\n", "<br>");
            sb.Append("<p>").Append(escaped).Append("</p>");
        }
        return sb.ToString();
    }

    private static bool LooksLikeHtml(string s) =>
        s.Contains('<') && s.Contains('>') &&
        (s.Contains("<p", StringComparison.OrdinalIgnoreCase)
         || s.Contains("<div", StringComparison.OrdinalIgnoreCase)
         || s.Contains("<br", StringComparison.OrdinalIgnoreCase)
         || s.Contains("<ul", StringComparison.OrdinalIgnoreCase)
         || s.Contains("<h", StringComparison.OrdinalIgnoreCase));

    private static LocalNote? ResolveNotebook(List<LocalNote> notes, string nameOrId)
    {
        var q = nameOrId.Trim();
        var byId = notes.FirstOrDefault(n => string.Equals(n.Id, q, StringComparison.OrdinalIgnoreCase));
        if (byId is not null) return byId;
        var exact = notes.FirstOrDefault(n => string.Equals(n.Title, q, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;
        return notes.FirstOrDefault(n => n.Title.Contains(q, StringComparison.OrdinalIgnoreCase));
    }

    private static string PreviewText(string? content, int max)
    {
        if (string.IsNullOrWhiteSpace(content)) return "(empty)";
        var t = content
            .Replace("<br>", " ", StringComparison.OrdinalIgnoreCase)
            .Replace("<br/>", " ", StringComparison.OrdinalIgnoreCase)
            .Replace("<br />", " ", StringComparison.OrdinalIgnoreCase);
        t = System.Text.RegularExpressions.Regex.Replace(t, "<[^>]+>", " ");
        t = System.Net.WebUtility.HtmlDecode(t);
        t = System.Text.RegularExpressions.Regex.Replace(t, @"\s+", " ").Trim();
        if (t.Length <= max) return t;
        return t[..(max - 1)] + "…";
    }

    private static string NormalizeBase64(string input)
    {
        var s = input.Trim();
        var comma = s.IndexOf(',');
        if (s.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma > 0)
            s = s[(comma + 1)..];
        return s.Replace("\r", "").Replace("\n", "").Trim();
    }
}
