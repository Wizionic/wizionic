using App.Core.Storage;
using App.Core.Sync;

namespace App.Shared.Services;

public sealed record MediaDeleteResult(bool Ok, string Message, int RemovedProjectLinks)
{
    public static MediaDeleteResult Success(string message, int removedProjectLinks) =>
        new(true, message, removedProjectLinks);
    public static MediaDeleteResult Fail(string message) =>
        new(false, message, 0);
}

/// <summary>
/// Deletes one media item at its canonical source (Gallery item or chat attachment), then
/// removes every project link and project-chat output chip that pointed at it.
/// </summary>
public sealed class MediaDeleteService
{
    private readonly IGalleryStore _gallery;
    private readonly IChatMediaLibrary _chatMedia;
    private readonly ProjectStore _projects;
    private readonly IConversationStore _conversations;
    private readonly ISyncService _sync;

    public MediaDeleteService(
        IGalleryStore gallery,
        IChatMediaLibrary chatMedia,
        ProjectStore projects,
        IConversationStore conversations,
        ISyncService sync)
    {
        _gallery = gallery;
        _chatMedia = chatMedia;
        _projects = projects;
        _conversations = conversations;
        _sync = sync;
    }

    public static bool IsChatBacked(string? imageId) => MediaRenameService.IsVirtualMediaId(imageId);

    public static bool IsChatImagePointer(string? imageId) =>
        !string.IsNullOrWhiteSpace(imageId)
        && ChatMediaLibrary.TryParseId(imageId, out _, out _, out _);

    public async Task<MediaDeleteResult> DeleteCreationsItemAsync(
        string? albumId,
        string? imageId,
        string? displayName = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(imageId))
            return MediaDeleteResult.Fail("This item is no longer available.");

        var chatBacked = IsChatBacked(imageId);
        var chatPointer = IsChatImagePointer(imageId);

        if (chatBacked)
        {
            string? convoId = null;
            if (ChatVirtualMedia.TryParseId(imageId, out _, out var mediaConvoId, out _, out _))
            {
                convoId = mediaConvoId;
                await _chatMedia.DeleteVirtualMediaAsync(imageId, ct);
            }
            else if (ChatMediaLibrary.TryParseId(imageId, out var pointerConvoId, out _, out _))
            {
                convoId = pointerConvoId;
                await _chatMedia.DeletePointerAsync(imageId, ct);
            }
            else
            {
                return MediaDeleteResult.Fail("This item is no longer available.");
            }

            if (!string.IsNullOrWhiteSpace(convoId))
                _sync.ScheduleAutoSyncConvoAfterLocalSave(convoId);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(albumId) || GalleryConstants.IsMyMediaAlbum(albumId))
                return MediaDeleteResult.Fail("This item is not available on this device yet.");

            var albumTitle = await _gallery.GetMetaTitleAsync(albumId, ct) ?? "Untitled";
            var now = DateTime.UtcNow;
            await _gallery.SoftDeleteImageAsync(albumId, imageId, ct);
            _sync.ScheduleAutoSyncAlbumImageDeleteAfterLocalDelete(albumId, imageId, now);
            _sync.ScheduleAutoSyncAlbumMetaAfterLocalSave(albumId, albumTitle);
        }

        var removedLinks = 0;
        var removedRowIds = new List<string>();
        var linksUpdated = true;
        try
        {
            var matches = await FindProjectLinksAsync(chatBacked, albumId ?? "", imageId, ct);
            foreach (var (rowId, _) in matches)
            {
                await _projects.DeleteAsync(rowId);
                removedLinks++;
                removedRowIds.Add(rowId);
            }

            if (removedLinks > 0)
                _sync.ScheduleProjectSync();

            if (matches.Count > 0)
            {
                await RemoveProjectChatOutputsAsync(
                    matches.Select(m => m.RowId).ToHashSet(StringComparer.OrdinalIgnoreCase),
                    MediaDeleteRules.ProjectsForLinks(matches.Select(m => m.RowId)),
                    ct);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // The canonical item is already deleted; report that link cleanup was incomplete.
            linksUpdated = false;
        }

        var removedProjects = MediaDeleteRules.CountProjects(removedRowIds);
        var message = MediaDeleteRules.DeletedMessage(displayName, chatBacked, chatPointer, removedProjects);
        if (!linksUpdated)
            message += " Some project links could not be updated yet.";
        return MediaDeleteResult.Success(message, removedLinks);
    }

    private async Task<List<(string RowId, ProjectMediaLink Link)>> FindProjectLinksAsync(
        bool chatBacked,
        string sourceAlbumId,
        string sourceImageId,
        CancellationToken ct)
    {
        var matches = new List<(string RowId, ProjectMediaLink Link)>();
        var rows = await _projects.IndexAsync();
        foreach (var row in rows.Where(r =>
                     r.Id.Contains(":m:", StringComparison.Ordinal)
                     && !ProjectStore.Deleted(r)))
        {
            ct.ThrowIfCancellationRequested();
            ProjectMediaLink? link;
            try { link = await _projects.ReadAsync<ProjectMediaLink>(row.Id); }
            catch { continue; }
            if (link is null)
                continue;
            if (!MediaDeleteRules.MatchesProjectLink(chatBacked, sourceAlbumId, sourceImageId, link))
                continue;
            matches.Add((row.Id, link));
        }
        return matches;
    }

    private async Task RemoveProjectChatOutputsAsync(
        IReadOnlySet<string> linkIds,
        IReadOnlyList<string> projectIds,
        CancellationToken ct)
    {
        if (linkIds.Count == 0 || projectIds.Count == 0)
            return;

        List<LocalConvo> index;
        try { index = await _conversations.LoadIndexAsync(ct); }
        catch { return; }

        // Output chips only exist in chats belonging to the affected projects: their own
        // project chats and any general chats explicitly linked into those projects.
        var linkedChatIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var projectId in projectIds)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                foreach (var chatId in await _projects.LinkedChatIdsAsync(projectId))
                    linkedChatIds.Add(chatId);
            }
            catch
            {
                // Project chat rows still remain eligible through their id prefix.
            }
        }

        var prefixes = projectIds.Select(ProjectStore.ChatPrefix).ToList();
        var candidates = index.Where(convo =>
            linkedChatIds.Contains(convo.Id)
            || prefixes.Any(prefix => convo.Id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));

        foreach (var convo in candidates)
        {
            ct.ThrowIfCancellationRequested();
            List<ChatMessage> messages;
            try { messages = await _conversations.LoadConversationAsync(convo.Id, ct); }
            catch { continue; }

            var changed = false;
            for (var i = 0; i < messages.Count; i++)
            {
                var msg = messages[i];
                if (msg.ProjectOutputs is not { Count: > 0 } outputs)
                    continue;

                var kept = outputs.Where(o => !linkIds.Contains(o.FileId)).ToList();
                if (kept.Count == outputs.Count)
                    continue;

                messages[i] = msg with { ProjectOutputs = kept.Count > 0 ? kept : null };
                changed = true;
            }

            if (!changed)
                continue;

            try
            {
                await _conversations.SaveConversationAsync(convo.Id, messages, ct);
                var updatedIndex = await _conversations.LoadIndexAsync(ct);
                await _conversations.UpdateIndexAfterSaveAsync(convo.Id, messages, updatedIndex, ct);
                _sync.ScheduleAutoSyncConvoAfterLocalSave(convo.Id);
            }
            catch
            {
                // Chat output chips are a mirror of the link; project rows are already removed.
            }
        }
    }
}
