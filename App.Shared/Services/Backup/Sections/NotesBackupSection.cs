using System.Text;
using App.Core.Backup;
using App.Core.Storage;
using App.Shared.Services;

namespace App.Shared.Services.Backup.Sections;

/// <summary>Notes: lossless notebook/entry JSON, per-notebook HTML, image/audio assets.</summary>
public sealed class NotesBackupSection : IBackupSectionHandler
{
    private readonly INoteStore _notes;
    private readonly INoteImageBlobStore? _blobs;
    private readonly INoteAudioStore? _audio;
    private readonly INotesSyncBridge? _sync;

    public NotesBackupSection(
        INoteStore notes,
        INoteImageBlobStore? blobs = null,
        INoteAudioStore? audio = null,
        INotesSyncBridge? sync = null)
    {
        _notes = notes;
        _blobs = blobs;
        _audio = audio;
        _sync = sync;
    }

    public BackupSection Section => BackupSection.Notes;
    public string Id => "notes";
    public bool IsSupported => true;

    public async Task<IReadOnlyList<BackupItemInfo>> ListItemsAsync(CancellationToken ct = default)
    {
        var index = await _notes.LoadIndexAsync(ct);
        return index
            .Select(n => new BackupItemInfo(n.Id, n.Title, n.IsPasswordProtected ? "password-protected" : null))
            .ToList();
    }

    public async Task<IReadOnlyList<BackupItemInfo>> ListBackupItemsAsync(
        BackupSectionContext context,
        CancellationToken ct = default)
    {
        var file = await ReadNotesFileAsync(context, ct);
        return file.Notebooks
            .Select(n => new BackupItemInfo(n.Id, n.Title, null, n.Entries.Count))
            .ToList();
    }

    public async Task<BackupSectionExport> ExportAsync(BackupSectionContext context, CancellationToken ct = default)
    {
        var index = await _notes.LoadIndexAsync(ct);
        var file = new NotesBackupFile();
        var blobFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var blobRecords = new Dictionary<string, NoteBlobBackup>(StringComparer.OrdinalIgnoreCase);
        var audioRecords = new Dictionary<string, NoteAudioBackup>(StringComparer.OrdinalIgnoreCase);
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rendered = new List<(NotebookBackup Notebook, string Folder)>();
        var skippedProtected = 0;
        var itemErrors = new List<string>();

        for (var i = 0; i < index.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var note = index[i];
            context.Report("notebook", i, index.Count);

            if (!context.IsItemSelected(note.Id))
                continue;

            if (note.IsPasswordProtected && !context.Settings.IncludeProtected)
            {
                skippedProtected++;
                continue;
            }

            List<ChatMessage> entries;
            try
            {
                entries = (await _notes.LoadNoteAsync(note.Id, ct))
                    .Where(e => e.DeletedAt is null)
                    .Select(CleanEntry)
                    .ToList();
            }
            catch (Exception ex)
            {
                itemErrors.Add($"{note.Title}: {ex.Message}");
                continue;
            }

            foreach (var entry in entries)
            {
                foreach (var hash in NoteImageBlobCodec.ReferencedHashes(entry.Content))
                {
                    if (blobFiles.ContainsKey(hash) || _blobs is null)
                        continue;

                    NoteImageBlob? blob;
                    try { blob = await _blobs.GetAsync(hash, ct); }
                    catch { blob = null; }
                    if (blob is null || string.IsNullOrEmpty(blob.DataBase64))
                        continue;

                    var extension = BackupPaths.ExtensionForContentType(blob.ContentType);
                    var relative = $"media/images/{hash}{extension}";
                    if (!TryDecodeBase64(blob.DataBase64, out var bytes))
                        continue;
                    await context.WriteBytesAsync(relative, bytes, ct, allowReuse: true);
                    blobFiles[hash] = relative;
                    var record = new NoteBlobBackup
                    {
                        Hash = hash,
                        ContentType = blob.ContentType,
                        Size = BytesOrLength(blob.Size, bytes.LongLength),
                        File = relative
                    };
                    blobRecords[hash] = record;
                    file.Blobs.Add(record);
                }

                if (_audio is null || !_audio.IsSupported)
                    continue;

                foreach (var clip in entry.AudioClips ?? [])
                {
                    if (audioRecords.ContainsKey(clip.Id))
                        continue;

                    byte[]? bytes;
                    try { bytes = await _audio.LoadBytesAsync(clip.Id, ct); }
                    catch { bytes = null; }
                    if (bytes is not { Length: > 0 })
                        continue;

                    var extension = BackupPaths.ExtensionForContentType(clip.ContentType);
                    var relative = $"media/audio/{BackupPaths.SafeFileSegment(clip.Id)}{extension}";
                    await context.WriteBytesAsync(relative, bytes, ct, allowReuse: true);
                    var record = new NoteAudioBackup
                    {
                        ClipId = clip.Id,
                        NotebookId = note.Id,
                        EntryId = entry.ItemId ?? "",
                        ContentType = clip.ContentType,
                        DurationMs = clip.DurationMs,
                        Size = bytes.LongLength,
                        CreatedAtUtc = clip.CreatedAt,
                        File = relative,
                        Cues = clip.Cues
                    };
                    audioRecords[clip.Id] = record;
                    file.Audio.Add(record);
                }
            }

            var conflicts = new List<NoteConflict>();
            try { conflicts = await _notes.LoadConflictsAsync(note.Id, ct); }
            catch { /* earlier versions are optional */ }

            var backup = new NotebookBackup
            {
                Id = note.Id,
                Title = note.Title,
                LastUpdatedUtc = note.LastUpdated,
                IsPasswordProtected = note.IsPasswordProtected,
                ProtectionChangedTicks = note.ProtectionChangedTicks,
                TitleChangedTicks = note.TitleChangedTicks,
                SortOrder = note.SortOrder,
                Entries = entries,
                EarlierVersions = conflicts
                    .Select(c => new EarlierVersionBackup
                    {
                        EntryId = c.EntryId,
                        DetectedAtUtc = c.DetectedAt,
                        Message = CleanEntry(c.Message)
                    })
                    .ToList()
            };
            file.Notebooks.Add(backup);

            var baseFolder = BackupPaths.SafeFileSegment(note.Title);
            var folder = BackupPaths.UniqueName(baseFolder, name => folders.Contains(name));
            folders.Add(folder);
            rendered.Add((backup, folder));
        }

        file.SkippedProtected = skippedProtected;
        await context.WriteTextAsync("notebooks.json", BackupJson.Serialize(file), ct);

        var blobPaths = blobRecords.Values.ToDictionary(b => b.Hash, b => b.File, StringComparer.OrdinalIgnoreCase);
        var audioMap = audioRecords.Values.ToDictionary(a => a.ClipId, a => a, StringComparer.OrdinalIgnoreCase);

        foreach (var (notebook, folder) in rendered)
        {
            var body = RenderNotebook(notebook, blobPaths, audioMap, "../../");
            await context.WriteTextAsync(
                $"notebooks/{folder}/notebook.html",
                BackupHtml.Page(notebook.Title, body,
                    notebook.LastUpdatedUtc.ToLocalTime().ToString("MMMM d, yyyy HH:mm")),
                ct);
        }

        var indexBody = new StringBuilder();
        if (skippedProtected > 0)
            indexBody.Append("<p class=\"warning\">")
                .Append(skippedProtected)
                .AppendLine(" password-protected notebook(s) were skipped. Enable \"Include password-protected\" before making the backup to include them.</p>");

        if (rendered.Count == 0)
        {
            indexBody.AppendLine("<p class=\"muted\">No notebooks were included in this backup.</p>");
        }
        else
        {
            indexBody.AppendLine("<h2>Notebooks</h2><ul class=\"toc\">");
            foreach (var (notebook, folder) in rendered)
            {
                indexBody.Append("<li><a href=\"notebooks/").Append(BackupHtml.Encode(folder))
                    .Append("/notebook.html\">").Append(BackupHtml.Encode(notebook.Title))
                    .Append("</a> <span class=\"muted\">(")
                    .Append(notebook.Entries.Count).AppendLine(" entries)</span></li>");
            }
            indexBody.AppendLine("</ul>");

            foreach (var (notebook, folder) in rendered)
            {
                indexBody.Append("<h2 id=\"").Append(BackupHtml.Encode(folder)).Append("\">")
                    .Append(BackupHtml.Encode(notebook.Title)).AppendLine("</h2>");
                indexBody.Append("<p class=\"meta\">")
                    .Append(BackupHtml.Encode(notebook.LastUpdatedUtc.ToLocalTime().ToString("MMM d, yyyy HH:mm")))
                    .Append(" · <a href=\"notebooks/").Append(BackupHtml.Encode(folder))
                    .AppendLine("/notebook.html\">open this notebook</a></p>");
                indexBody.AppendLine(RenderEntries(notebook, blobPaths, audioMap, ""));
            }
        }

        var totalEntries = file.Notebooks.Sum(n => n.Entries.Count);
        await context.WriteTextAsync(
            "index.html",
            BackupHtml.Page("Notes", indexBody.ToString(),
                $"{file.Notebooks.Count} notebook{(file.Notebooks.Count == 1 ? "" : "s")} · {totalEntries} entries"),
            ct);

        context.Report("done", 1, 1);
        var notesMessage = skippedProtected > 0
            ? $"Skipped {skippedProtected} password-protected notebook(s)."
            : file.Notebooks.Any(n => n.IsPasswordProtected)
                ? "Includes password-protected notebook(s) as plaintext."
                : null;
        if (itemErrors.Count > 0)
            notesMessage = string.Join(" ", new[] { notesMessage, "Could not read: " + string.Join("; ", itemErrors) }
                .Where(s => !string.IsNullOrWhiteSpace(s)));

        return new BackupSectionExport(file.Notebooks.Count, notesMessage);
    }

    public async Task<RestoreCounts> PreviewRestoreAsync(
        BackupSectionContext context,
        RestoreOptions options,
        CancellationToken ct = default)
    {
        var file = await ReadNotesFileAsync(context, ct);
        var manifest = (await _notes.LoadManifestEntriesAsync(ct: ct))
            .ToDictionary(e => e.Id, e => e, StringComparer.OrdinalIgnoreCase);

        var added = 0;
        var existing = 0;
        var deleted = 0;
        var missingEntries = 0;

        foreach (var notebook in file.Notebooks)
        {
            if (!context.IsItemSelected(notebook.Id))
                continue;

            if (manifest.TryGetValue(notebook.Id, out var local))
            {
                if (local.IsDeleted)
                    deleted++;
                else
                {
                    existing++;
                    var localEntries = (await _notes.LoadNoteAsync(notebook.Id, ct))
                        .Where(e => e.DeletedAt is null)
                        .Select(e => e.ItemId)
                        .Where(id => !string.IsNullOrEmpty(id))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    missingEntries += notebook.Entries.Count(e =>
                        string.IsNullOrEmpty(e.ItemId) || !localEntries.Contains(e.ItemId));
                }
            }
            else
            {
                added++;
                missingEntries += notebook.Entries.Count;
            }
        }

        return new RestoreCounts(added, existing, deleted, missingEntries, file.Notebooks.Count);
    }

    public async Task<RestoreSectionResult> RestoreAsync(
        BackupSectionContext context,
        RestoreOptions options,
        CancellationToken ct = default)
    {
        var file = await ReadNotesFileAsync(context, ct);
        var manifest = (await _notes.LoadManifestEntriesAsync(ct: ct))
            .ToDictionary(e => e.Id, e => e, StringComparer.OrdinalIgnoreCase);

        // Images first so restored bodies can resolve their hash references.
        if (_blobs is not null)
        {
            foreach (var blob in file.Blobs)
            {
                ct.ThrowIfCancellationRequested();
                byte[] bytes;
                try { bytes = await context.ReadBytesAsync(blob.File, ct); }
                catch { continue; }
                if (bytes.Length == 0)
                    continue;

                await _blobs.PutAsync(new NoteImageBlob(
                    blob.Hash,
                    blob.ContentType,
                    Convert.ToBase64String(bytes),
                    bytes.LongLength), ct);
            }
        }

        var imported = 0;
        var skipped = 0;
        var failed = 0;
        string? error = null;

        foreach (var notebook in file.Notebooks)
        {
            ct.ThrowIfCancellationRequested();
            if (!context.IsItemSelected(notebook.Id))
                continue;

            try
            {
                manifest.TryGetValue(notebook.Id, out var local);
                var isDeleted = local?.IsDeleted == true;
                var isExisting = local is not null && !isDeleted;
                var asCopy = options.RestoreAsCopy && (isExisting || isDeleted);

                if (isDeleted && !options.RestoreDeleted)
                {
                    skipped += notebook.Entries.Count;
                    continue;
                }

                var id = asCopy ? "restored-" + Guid.NewGuid().ToString("N") : notebook.Id;
                var title = asCopy ? RestoreCopyTitle(notebook.Title) : notebook.Title;

                var entries = notebook.Entries.Select(CleanEntry).ToList();
                var entryMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (asCopy)
                {
                    entries = entries.Select(e =>
                    {
                        var newId = Guid.NewGuid().ToString("N");
                        if (!string.IsNullOrEmpty(e.ItemId))
                            entryMap[e.ItemId] = newId;
                        return e with { ItemId = newId, DeletedAt = null };
                    }).ToList();
                }

                var overwrite = options.Mode == RestoreMode.Replace ||
                                asCopy ||
                                !isExisting ||
                                (isDeleted && options.RestoreDeleted);
                var addMissing = options.Mode == RestoreMode.Merge && !asCopy;

                if (_audio is not null && _audio.IsSupported)
                {
                    foreach (var clip in file.Audio.Where(a => a.NotebookId == notebook.Id))
                    {
                        byte[] bytes;
                        try { bytes = await context.ReadBytesAsync(clip.File, ct); }
                        catch { continue; }
                        if (bytes.Length == 0)
                            continue;

                        var entryId = asCopy &&
                                      entryMap.TryGetValue(clip.EntryId, out var copiedEntryId)
                            ? copiedEntryId
                            : asCopy
                                ? (entries.FirstOrDefault()?.ItemId ?? clip.EntryId)
                                : clip.EntryId;

                        await _audio.SaveAsync(
                            id,
                            entryId,
                            clip.ClipId,
                            clip.ContentType,
                            bytes,
                            clip.DurationMs,
                            clip.Cues,
                            ct);
                    }
                }

                var result = await _notes.RestoreNotebookAsync(new NotebookRestore(
                    id,
                    title,
                    entries,
                    notebook.TitleChangedTicks,
                    notebook.IsPasswordProtected,
                    notebook.ProtectionChangedTicks,
                    notebook.SortOrder,
                    Overwrite: overwrite,
                    AddMissingEntries: addMissing,
                    RestoreDeletedEntries: options.RestoreDeleted), ct);

                imported += result.ImportedEntries;
                skipped += result.SkippedEntries;
                if (!result.Changed && !asCopy)
                    skipped += notebook.Entries.Count;

                if (result.Changed && _sync is not null)
                    _sync.ScheduleAutoSyncNoteAfterLocalSave(id, title);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                failed++;
                error = AppendError(error, $"{notebook.Title}: {ex.Message}");
            }
        }

        return new RestoreSectionResult(Id, imported, skipped, failed, error);
    }

    private static async Task<NotesBackupFile> ReadNotesFileAsync(BackupSectionContext context, CancellationToken ct)
    {
        var json = await context.ReadTextAsync("notebooks.json", ct);
        var file = BackupJson.Deserialize<NotesBackupFile>(json)
                   ?? throw new InvalidDataException("notes/notebooks.json is missing or invalid.");
        if (!string.IsNullOrWhiteSpace(file.Schema) &&
            !file.Schema.StartsWith("wizionic.backup.notes/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unsupported notes backup schema: " + file.Schema);
        file.Notebooks ??= [];
        file.Blobs ??= [];
        file.Audio ??= [];
        foreach (var notebook in file.Notebooks)
        {
            notebook.Entries ??= [];
            notebook.EarlierVersions ??= [];
        }
        return file;
    }

    private static ChatMessage CleanEntry(ChatMessage entry) => entry with
    {
        DeletedAt = null,
        NoteAncestors = null,
        NotePosition = null,
        NotePositionClock = null
    };

    private static long BytesOrLength(long size, long length) => size > 0 ? size : length;

    private static bool TryDecodeBase64(string? value, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var b64 = value.Trim();
        if (b64.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var comma = b64.IndexOf(',');
            if (comma < 0)
                return false;
            b64 = b64[(comma + 1)..];
        }

        try
        {
            bytes = Convert.FromBase64String(b64);
            return bytes.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private static string RestoreCopyTitle(string? title)
    {
        var name = string.IsNullOrWhiteSpace(title) ? "Notebook" : title.Trim();
        return $"{name} (restored {DateTime.Now:yyyy-MM-dd})";
    }

    private static string? AppendError(string? current, string next) =>
        string.IsNullOrWhiteSpace(current) ? next : current + "; " + next;

    private static string RenderNotebook(
        NotebookBackup notebook,
        IReadOnlyDictionary<string, string> blobPaths,
        IReadOnlyDictionary<string, NoteAudioBackup> audio,
        string prefix)
    {
        var sb = new StringBuilder();
        sb.Append("<p class=\"meta\">")
            .Append(BackupHtml.Encode(notebook.LastUpdatedUtc.ToLocalTime().ToString("MMM d, yyyy HH:mm")))
            .Append(" · ").Append(notebook.Entries.Count).AppendLine(" entries</p>");
        sb.AppendLine(RenderEntries(notebook, blobPaths, audio, prefix));
        return sb.ToString();
    }

    private static string RenderEntries(
        NotebookBackup notebook,
        IReadOnlyDictionary<string, string> blobPaths,
        IReadOnlyDictionary<string, NoteAudioBackup> audio,
        string prefix)
    {
        var sb = new StringBuilder();
        foreach (var entry in notebook.Entries)
        {
            sb.AppendLine("<div class=\"note-entry\">");
            sb.Append("<div class=\"meta\">")
                .Append(BackupHtml.Encode(entry.Timestamp?.ToLocalTime().ToString("MMM d, yyyy HH:mm") ?? "no date"));
            if (!string.IsNullOrWhiteSpace(entry.ModelUsed))
                sb.Append(" &middot; via ").Append(BackupHtml.Encode(entry.ModelUsed));
            sb.AppendLine("</div>");

            var html = RenderEntryContent(entry, blobPaths, prefix);
            if (!string.IsNullOrWhiteSpace(html))
                sb.AppendLine(html);

            foreach (var clip in entry.AudioClips ?? [])
            {
                if (audio.TryGetValue(clip.Id, out var clipFile))
                {
                    sb.Append("<audio controls preload=\"none\" src=\"")
                        .Append(BackupHtml.Encode(prefix + clipFile.File)).AppendLine("\"></audio>");
                }
            }

            sb.AppendLine("</div>");
        }

        if (notebook.EarlierVersions.Count > 0)
        {
            sb.Append("<details><summary>Earlier versions (")
                .Append(notebook.EarlierVersions.Count).AppendLine(")</summary>");
            foreach (var earlier in notebook.EarlierVersions)
            {
                sb.Append("<div class=\"note-entry\"><div class=\"meta\">")
                    .Append(BackupHtml.Encode(earlier.DetectedAtUtc.ToLocalTime().ToString("MMM d, yyyy HH:mm")))
                    .AppendLine("</div>");
                sb.AppendLine(RenderEntryContent(earlier.Message, blobPaths, prefix));
                sb.AppendLine("</div>");
            }
            sb.AppendLine("</details>");
        }

        return sb.ToString();
    }

    private static string RenderEntryContent(
        ChatMessage entry,
        IReadOnlyDictionary<string, string> blobPaths,
        string prefix)
    {
        var content = entry.Content ?? "";
        if (string.IsNullOrWhiteSpace(content))
            return "";

        var html = NoteContentFormatter.IsHtml(entry.ContentFormat)
            ? NoteContentFormatter.ToDisplayHtml(content, entry.ContentFormat)
            : string.Equals(entry.ContentFormat, NoteContentFormatter.FormatMarkdown, StringComparison.OrdinalIgnoreCase)
                ? NoteContentFormatter.ToDisplayHtml(content, NoteContentFormatter.FormatMarkdown)
                : string.Join("", content
                    .Split(["\r\n", "\n"], StringSplitOptions.None)
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Select(p => $"<p>{BackupHtml.Encode(p)}</p>"));

        if (blobPaths.Count == 0)
            return html;

        var urls = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (hash, file) in blobPaths)
            urls[hash] = prefix + file;
        return NoteImageBlobCodec.Inline(html, urls);
    }
}
