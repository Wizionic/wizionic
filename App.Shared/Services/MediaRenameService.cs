using App.Core.Storage;
using App.Core.Sync;

namespace App.Shared.Services;

public sealed record MediaRenameResult(bool Ok, string Name, string Message)
{
    public static MediaRenameResult Success(string name) => new(true, name, $"Renamed to “{name}”.");
    public static MediaRenameResult Fail(string message) => new(false, "", message);
}

/// <summary>
/// Renames one media item at its canonical source (Gallery item or virtual chat attachment)
/// and propagates the name to every linked project Files entry and project-chat output chip.
/// </summary>
public sealed class MediaRenameService
{
    private readonly IGalleryStore _gallery;
    private readonly IChatMediaLibrary _chatMedia;
    private readonly ProjectStore _projects;
    private readonly IConversationStore _conversations;
    private readonly ISyncService _sync;

    public MediaRenameService(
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

    public static bool IsVirtualMediaId(string? imageId) =>
        !string.IsNullOrWhiteSpace(imageId)
        && (ChatVirtualMedia.IsId(imageId)
            || ChatMediaLibrary.TryParseId(imageId, out _, out _, out _));

    public async Task<MediaRenameResult> RenameCreationsItemAsync(
        string? albumId,
        string? imageId,
        string? proposedName,
        string? currentName,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(imageId))
            return MediaRenameResult.Fail("This item is no longer available.");

        var finalName = MediaRenameRules.Normalize(proposedName, currentName);
        if (finalName is null)
            return MediaRenameResult.Fail("Enter a file name.");

        var isVirtual = IsVirtualMediaId(imageId);
        if (isVirtual)
        {
            if (!await _chatMedia.RenameMediaAsync(imageId, finalName, ct))
                return MediaRenameResult.Fail("This item is no longer in its chat.");

            string? convoId = null;
            if (ChatVirtualMedia.TryParseId(imageId, out _, out var mediaConvoId, out _, out _))
                convoId = mediaConvoId;
            else if (ChatMediaLibrary.TryParseId(imageId, out var chatConvoId, out _, out _))
                convoId = chatConvoId;
            if (!string.IsNullOrWhiteSpace(convoId))
                _sync.ScheduleAutoSyncConvoAfterLocalSave(convoId);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(albumId) || GalleryConstants.IsMyMediaAlbum(albumId))
                return MediaRenameResult.Fail("This item is not available on this device yet.");

            if (!await _gallery.RenameImageAsync(albumId, imageId, finalName, ct))
                return MediaRenameResult.Fail("This item is not available on this device yet.");

            _sync.ScheduleAutoSyncAlbumImageAfterLocalSave(albumId, imageId);
        }

        await PropagateToProjectLinksAsync(isVirtual, albumId ?? "", imageId, finalName, ct);
        return MediaRenameResult.Success(finalName);
    }

    private async Task PropagateToProjectLinksAsync(
        bool virtualSource,
        string sourceAlbumId,
        string sourceImageId,
        string finalName,
        CancellationToken ct)
    {
        var matchedLinkIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var projectLinksChanged = false;

        try
        {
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

                var matches = virtualSource
                    ? string.Equals(link.ImageId, sourceImageId, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(link.AlbumId, sourceAlbumId, StringComparison.OrdinalIgnoreCase)
                      && string.Equals(link.ImageId, sourceImageId, StringComparison.OrdinalIgnoreCase);
                if (!matches)
                    continue;

                matchedLinkIds.Add(row.Id);
                if (string.Equals(link.Title, finalName, StringComparison.Ordinal)
                    && string.Equals(row.Name, finalName, StringComparison.Ordinal))
                    continue;

                await _projects.SaveAsync(row.Id, finalName, link with { Title = finalName });
                projectLinksChanged = true;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Rename of the canonical item already succeeded; link refresh is best-effort.
        }

        if (projectLinksChanged)
            _sync.ScheduleProjectSync();

        if (matchedLinkIds.Count > 0)
            await UpdateProjectChatOutputNamesAsync(matchedLinkIds, finalName, ct);
    }

    private async Task UpdateProjectChatOutputNamesAsync(
        IReadOnlySet<string> linkIds,
        string finalName,
        CancellationToken ct)
    {
        List<LocalConvo> index;
        try { index = await _conversations.LoadIndexAsync(ct); }
        catch { return; }

        foreach (var convo in index)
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

                List<ProjectSource>? updated = null;
                for (var j = 0; j < outputs.Count; j++)
                {
                    var output = outputs[j];
                    if (!linkIds.Contains(output.FileId)
                        || string.Equals(output.Name, finalName, StringComparison.Ordinal))
                        continue;

                    updated ??= outputs.ToList();
                    updated[j] = output with { Name = finalName };
                }

                if (updated is null)
                    continue;

                messages[i] = msg with { ProjectOutputs = updated };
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
                // Chat output chips are a secondary mirror; the canonical link and Files row are updated.
            }
        }
    }
}
