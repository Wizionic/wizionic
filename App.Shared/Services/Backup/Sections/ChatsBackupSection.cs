using System.Text;
using App.Core.Backup;
using App.Core.Storage;
using App.Core.Sync;
using App.Shared.Services;

namespace App.Shared.Services.Backup.Sections;

/// <summary>Chats: one lossless JSON file per conversation, readable HTML, and attachment files.</summary>
public sealed class ChatsBackupSection : IBackupSectionHandler
{
    private readonly IConversationStore _store;
    private readonly ISyncService? _sync;

    public ChatsBackupSection(IConversationStore store, ISyncService? sync = null)
    {
        _store = store;
        _sync = sync;
    }

    public BackupSection Section => BackupSection.Chats;
    public string Id => "chats";
    public bool IsSupported => true;

    public async Task<IReadOnlyList<BackupItemInfo>> ListItemsAsync(CancellationToken ct = default)
    {
        var index = await _store.LoadIndexAsync(ct);
        return index
            .Select(c => new BackupItemInfo(c.Id, c.Title, c.IsPasswordProtected ? "password-protected" : null))
            .ToList();
    }

    public async Task<IReadOnlyList<BackupItemInfo>> ListBackupItemsAsync(
        BackupSectionContext context,
        CancellationToken ct = default)
    {
        var file = await ReadChatsFileAsync(context, ct);
        return file.Conversations
            .Select(c => new BackupItemInfo(c.Id, c.Title, null, c.MessageCount))
            .ToList();
    }

    public async Task<BackupSectionExport> ExportAsync(BackupSectionContext context, CancellationToken ct = default)
    {
        var index = await _store.LoadIndexAsync(ct);
        var file = new ChatsBackupFile();
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mediaFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var itemErrors = new List<string>();
        var skippedProtected = 0;

        for (var i = 0; i < index.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var convo = index[i];
            context.Report("conversation", i, index.Count);

            if (!context.IsItemSelected(convo.Id))
                continue;

            if (convo.IsPasswordProtected && !context.Settings.IncludeProtected)
            {
                skippedProtected++;
                continue;
            }

            List<ChatMessage> messages;
            try
            {
                messages = (await _store.LoadConversationAsync(convo.Id, ct))
                    .Where(m => m.DeletedAt is null)
                    .ToList();
            }
            catch (Exception ex)
            {
                itemErrors.Add($"{convo.Title}: {ex.Message}");
                continue;
            }

            var attachmentPaths = new Dictionary<(int Message, int Attachment), string>();
            var attachmentFiles = new List<ChatBackupAttachmentFile>();
            for (var m = 0; m < messages.Count; m++)
            {
                var attachments = messages[m].Attachments;
                if (attachments is null)
                    continue;

                for (var a = 0; a < attachments.Count; a++)
                {
                    var attachment = attachments[a];
                    if (!TryDecodeBase64(attachment.DataBase64, out var bytes))
                        continue;

                    var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
                    var extension = BackupPaths.ExtensionForContentType(attachment.ContentType, attachment.Name);
                    var relative = $"media/{hash}{extension}";
                    if (mediaFiles.TryAdd(hash, relative))
                        await context.WriteBytesAsync(relative, bytes, ct, allowReuse: true);
                    else
                        relative = mediaFiles[hash];
                    attachmentPaths[(m, a)] = relative;
                    attachmentFiles.Add(new ChatBackupAttachmentFile
                    {
                        MessageIndex = m,
                        AttachmentIndex = a,
                        File = relative
                    });
                }
            }

            var messagesForBackup = messages
                .Select(message => message with
                {
                    Attachments = message.Attachments?
                        .Select(attachment => attachment with { DataBase64 = "" })
                        .ToList()
                })
                .ToList();

            var baseFolder = BackupPaths.SafeFileSegment(convo.Title);
            var folder = BackupPaths.UniqueName(baseFolder, name => folders.Contains(name));
            folders.Add(folder);

            var backup = new ChatBackupConversation
            {
                Id = convo.Id,
                Title = convo.Title,
                LastUpdatedUtc = convo.LastUpdated,
                IsPasswordProtected = convo.IsPasswordProtected,
                ProtectionChangedTicks = convo.ProtectionChangedTicks,
                IsPinned = convo.IsPinned,
                PinnedChangedTicks = convo.PinnedChangedTicks,
                SortOrder = convo.SortOrder,
                Messages = messagesForBackup,
                AttachmentFiles = attachmentFiles
            };

            var jsonFile = $"conversations/{folder}/chat.json";
            await context.WriteTextAsync(jsonFile, BackupJson.Serialize(backup), ct);
            await context.WriteTextAsync(
                $"conversations/{folder}/chat.html",
                BuildConversationHtml(backup, attachmentPaths, "../../"),
                ct);

            file.Conversations.Add(new ChatBackupIndexEntry
            {
                Id = convo.Id,
                Title = convo.Title,
                LastUpdatedUtc = convo.LastUpdated,
                IsPasswordProtected = convo.IsPasswordProtected,
                ProtectionChangedTicks = convo.ProtectionChangedTicks,
                IsPinned = convo.IsPinned,
                PinnedChangedTicks = convo.PinnedChangedTicks,
                SortOrder = convo.SortOrder,
                MessageCount = messages.Count,
                File = jsonFile
            });
        }

        file.SkippedProtected = skippedProtected;
        await context.WriteTextAsync("conversations.json", BackupJson.Serialize(file), ct);
        await context.WriteTextAsync("index.html", BuildIndex(file), ct);
        context.Report("done", 1, 1);
        var notes = new List<string>();
        if (skippedProtected > 0)
            notes.Add($"Skipped {skippedProtected} password-protected chat(s).");
        else if (file.Conversations.Any(c => c.IsPasswordProtected))
            notes.Add("Includes password-protected chat(s) as plaintext.");
        if (itemErrors.Count > 0)
            notes.Add("Could not read: " + string.Join("; ", itemErrors));
        return new BackupSectionExport(file.Conversations.Count, notes.Count == 0 ? null : string.Join(" ", notes));
    }

    public async Task<RestoreCounts> PreviewRestoreAsync(
        BackupSectionContext context,
        RestoreOptions options,
        CancellationToken ct = default)
    {
        var file = await ReadChatsFileAsync(context, ct);
        var manifest = (await _store.LoadManifestEntriesAsync(ct: ct))
            .ToDictionary(e => e.Id, e => e, StringComparer.OrdinalIgnoreCase);

        var added = 0;
        var existing = 0;
        var deleted = 0;
        var missing = 0;

        foreach (var convo in file.Conversations)
        {
            if (!context.IsItemSelected(convo.Id))
                continue;

            if (manifest.TryGetValue(convo.Id, out var local))
            {
                if (local.IsDeleted)
                    deleted++;
                else
                    existing++;
            }
            else
            {
                added++;
            }

            missing += convo.MessageCount;
        }

        return new RestoreCounts(added, existing, deleted, missing, file.Conversations.Count);
    }

    public async Task<RestoreSectionResult> RestoreAsync(
        BackupSectionContext context,
        RestoreOptions options,
        CancellationToken ct = default)
    {
        var file = await ReadChatsFileAsync(context, ct);
        var manifest = (await _store.LoadManifestEntriesAsync(ct: ct))
            .ToDictionary(e => e.Id, e => e, StringComparer.OrdinalIgnoreCase);
        var imported = 0;
        var skipped = 0;
        var failed = 0;
        string? error = null;

        foreach (var entry in file.Conversations)
        {
            ct.ThrowIfCancellationRequested();
            if (!context.IsItemSelected(entry.Id))
                continue;

            try
            {
                manifest.TryGetValue(entry.Id, out var local);
                var isDeleted = local?.IsDeleted == true;
                var isExisting = local is not null && !isDeleted;
                if (isDeleted && !options.RestoreDeleted)
                {
                    skipped++;
                    continue;
                }

                var asCopy = options.RestoreAsCopy && (isExisting || isDeleted);
                if (isExisting && options.Mode == RestoreMode.Merge && !asCopy)
                {
                    skipped++;
                    continue;
                }

                var conversation = BackupJson.Deserialize<ChatBackupConversation>(
                    await context.ReadTextAsync(entry.File, ct));
                if (conversation is null)
                    throw new InvalidDataException("Chat file is invalid: " + entry.File);
                conversation.Messages ??= [];
                conversation.AttachmentFiles ??= [];

                foreach (var attachmentFile in conversation.AttachmentFiles)
                {
                    if (attachmentFile.MessageIndex < 0 ||
                        attachmentFile.MessageIndex >= conversation.Messages.Count)
                        continue;

                    var message = conversation.Messages[attachmentFile.MessageIndex];
                    if (message.Attachments is null ||
                        attachmentFile.AttachmentIndex < 0 ||
                        attachmentFile.AttachmentIndex >= message.Attachments.Count)
                        continue;

                    byte[] bytes;
                    try { bytes = await context.ReadBytesAsync(attachmentFile.File, ct); }
                    catch { continue; }
                    if (bytes.Length == 0)
                        continue;

                    var attachments = message.Attachments.ToList();
                    attachments[attachmentFile.AttachmentIndex] =
                        attachments[attachmentFile.AttachmentIndex] with
                        {
                            DataBase64 = Convert.ToBase64String(bytes)
                        };
                    conversation.Messages[attachmentFile.MessageIndex] = message with { Attachments = attachments };
                }

                var id = asCopy ? "restored-" + Guid.NewGuid().ToString("N") : conversation.Id;
                var title = asCopy ? CopyTitle(conversation.Title) : conversation.Title;
                var messages = conversation.Messages
                    .Where(m => m.DeletedAt is null)
                    .ToList();

                var result = await _store.RestoreConversationAsync(new ConversationRestore(
                    id,
                    title,
                    messages,
                    conversation.IsPinned,
                    conversation.PinnedChangedTicks,
                    conversation.IsPasswordProtected,
                    conversation.ProtectionChangedTicks,
                    conversation.SortOrder), ct);

                if (result.Changed)
                {
                    imported++;
                    _sync?.ScheduleAutoSyncConvoAfterLocalSave(id, title);
                }
                else
                {
                    skipped++;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                failed++;
                error = AppendError(error, $"{entry.Title}: {ex.Message}");
            }
        }

        return new RestoreSectionResult(Id, imported, skipped, failed, error);
    }

    private static async Task<ChatsBackupFile> ReadChatsFileAsync(BackupSectionContext context, CancellationToken ct)
    {
        var json = await context.ReadTextAsync("conversations.json", ct);
        var file = BackupJson.Deserialize<ChatsBackupFile>(json)
                   ?? throw new InvalidDataException("chats/conversations.json is missing or invalid.");
        if (!string.IsNullOrWhiteSpace(file.Schema) &&
            !file.Schema.StartsWith("wizionic.backup.chats/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unsupported chats backup schema: " + file.Schema);
        file.Conversations ??= [];
        return file;
    }

    private static string BuildConversationHtml(
        ChatBackupConversation conversation,
        IReadOnlyDictionary<(int Message, int Attachment), string> attachmentPaths,
        string prefix)
    {
        var body = new StringBuilder();
        body.Append("<p class=\"meta\">")
            .Append(BackupHtml.Encode(conversation.LastUpdatedUtc.ToLocalTime().ToString("MMM d, yyyy HH:mm")))
            .Append(" · ").Append(conversation.Messages.Count).AppendLine(" messages</p>");

        for (var i = 0; i < conversation.Messages.Count; i++)
        {
            var message = conversation.Messages[i];
            body.AppendLine("<div class=\"note-entry\">");
            body.Append("<div class=\"meta\">")
                .Append(BackupHtml.Encode(string.IsNullOrWhiteSpace(message.Role) ? "message" : message.Role));
            if (message.Timestamp is not null)
                body.Append(" · ").Append(BackupHtml.Encode(message.Timestamp.Value.ToLocalTime().ToString("MMM d, yyyy HH:mm")));
            if (!string.IsNullOrWhiteSpace(message.ModelUsed))
                body.Append(" · via ").Append(BackupHtml.Encode(message.ModelUsed));
            body.AppendLine("</div>");

            var html = NoteContentFormatter.ToDisplayHtml(message.Content, message.ContentFormat);
            if (!string.IsNullOrWhiteSpace(html))
                body.AppendLine(html);

            if (message.Attachments is { Count: > 0 })
            {
                for (var a = 0; a < message.Attachments.Count; a++)
                {
                    var attachment = message.Attachments[a];
                    attachmentPaths.TryGetValue((i, a), out var file);
                    if (attachment.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) && file is not null)
                    {
                        body.Append("<p><img src=\"").Append(BackupHtml.Encode(prefix + file))
                            .Append("\" alt=\"").Append(BackupHtml.Encode(attachment.Name)).AppendLine("\"></p>");
                    }
                    else if (file is not null)
                    {
                        body.Append("<p><a href=\"").Append(BackupHtml.Encode(prefix + file)).Append("\">")
                            .Append(BackupHtml.Encode(attachment.Name)).AppendLine("</a></p>");
                    }
                    else
                    {
                        body.Append("<p class=\"muted\">Attachment: ")
                            .Append(BackupHtml.Encode(attachment.Name)).AppendLine("</p>");
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(message.ToolTrace))
            {
                body.AppendLine("<details><summary>Tool calls</summary><pre>");
                body.AppendLine(BackupHtml.Encode(message.ToolTrace));
                body.AppendLine("</pre></details>");
            }

            body.AppendLine("</div>");
        }

        return BackupHtml.Page(conversation.Title, body.ToString(),
            conversation.LastUpdatedUtc.ToLocalTime().ToString("MMMM d, yyyy HH:mm"));
    }

    private static string BuildIndex(ChatsBackupFile file)
    {
        var body = new StringBuilder();
        if (file.Conversations.Count == 0)
        {
            body.AppendLine("<p class=\"muted\">No chats were included in this backup.</p>");
            return BackupHtml.Page("Chats", body.ToString(), "0 chats");
        }

        body.AppendLine("<ul class=\"toc\">");
        foreach (var convo in file.Conversations.OrderByDescending(c => c.LastUpdatedUtc))
        {
            var folder = Path.GetDirectoryName(convo.File)?.Replace('\\', '/') ?? "";
            var name = folder.Split('/').LastOrDefault() ?? "";
            body.Append("<li><a href=\"conversations/").Append(BackupHtml.Encode(name))
                .Append("/chat.html\">").Append(BackupHtml.Encode(convo.Title))
                .Append("</a> <span class=\"muted\">(").Append(convo.MessageCount)
                .Append(" messages · ").Append(BackupHtml.Encode(convo.LastUpdatedUtc.ToLocalTime().ToString("MMM d, yyyy")));
            if (convo.IsPinned)
                body.Append(" · pinned");
            body.AppendLine(")</span></li>");
        }
        body.AppendLine("</ul>");

        return BackupHtml.Page("Chats", body.ToString(),
            $"{file.Conversations.Count} chat{(file.Conversations.Count == 1 ? "" : "s")}");
    }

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

    private static string CopyTitle(string? title)
    {
        var name = string.IsNullOrWhiteSpace(title) ? "Chat" : title.Trim();
        return $"{name} (restored {DateTime.Now:yyyy-MM-dd})";
    }

    private static string? AppendError(string? current, string next) =>
        string.IsNullOrWhiteSpace(current) ? next : current + "; " + next;
}
