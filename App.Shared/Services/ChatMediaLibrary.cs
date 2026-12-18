using App.Core.Diagnostics;
using App.Core.Storage;
using Microsoft.JSInterop;

namespace App.Shared.Services;

/// <summary>
/// Scans conversations for image attachments and exposes them as virtual gallery images.
/// Image id format: <c>chat|{convoId}|{messageItemId}|{attachmentIndex}</c>.
/// </summary>
public sealed class ChatMediaLibrary : IChatMediaLibrary
{
    private const string IdPrefix = "chat|";
    private const long SmallImageFallbackBytes = 180 * 1024;

    private readonly IConversationStore _conversations;
    private readonly IGalleryStore _gallery;
    private readonly IJSRuntime _js;

    public ChatMediaLibrary(
        IConversationStore conversations,
        IGalleryStore gallery,
        IJSRuntime js)
    {
        _conversations = conversations ?? throw new ArgumentNullException(nameof(conversations));
        _gallery = gallery ?? throw new ArgumentNullException(nameof(gallery));
        _js = js ?? throw new ArgumentNullException(nameof(js));
    }

    public async Task<List<GalleryImage>> LoadThumbsAsync(CancellationToken ct = default)
    {
        using var trace = PerfTrace.Begin("gallery.chatMedia.thumbs");
        var list = new List<GalleryImage>();
        await foreach (var item in EnumerateChatImagesAsync(ct))
        {
            var size = item.Att.Size > 0 ? item.Att.Size : (long)(item.Att.DataBase64.Length * 0.75);
            var (thumb, w, h) = await PrepareThumbAsync(item.Att.DataBase64, item.Att.ContentType, size);
            list.Add(new GalleryImage(
                Id: item.ImageId,
                Name: string.IsNullOrWhiteSpace(item.Att.Name) ? "chat-image.png" : item.Att.Name,
                ContentType: item.Att.ContentType,
                DataBase64: "", // grid must not hold multi-MB strings for every tile
                Size: size,
                ThumbnailBase64: thumb,
                Width: w,
                Height: h,
                Timestamp: item.Timestamp,
                ModifiedAt: item.Timestamp));
        }

        // Newest first
        return list
            .OrderByDescending(i => i.Timestamp ?? DateTime.MinValue)
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private async Task<(string? Thumb, int? W, int? H)> PrepareThumbAsync(
        string base64, string contentType, long approxBytes)
    {
        try
        {
            var prep = await _js.InvokeAsync<PrepResult?>("galleryPrepareImage", base64, contentType, 400);
            if (prep != null && !string.IsNullOrEmpty(prep.thumbnailBase64))
            {
                int? w = prep.width > 0 ? prep.width : null;
                int? h = prep.height > 0 ? prep.height : null;
                return (prep.thumbnailBase64, w, h);
            }
        }
        catch { /* fall through */ }

        // Small images: use full payload as tile source so the grid is not blank.
        if (approxBytes > 0 && approxBytes <= SmallImageFallbackBytes)
            return (base64, null, null);
        return (base64, null, null); // still show something for local My Media
    }

    private sealed class PrepResult
    {
        public int width { get; set; }
        public int height { get; set; }
        public string? thumbnailBase64 { get; set; }
    }

    public async Task<GalleryImage?> LoadImageAsync(string imageId, CancellationToken ct = default)
    {
        if (!TryParseId(imageId, out var convoId, out var itemId, out var attIndex))
            return null;

        var msgs = await _conversations.LoadConversationAsync(convoId, ct);
        var msg = msgs.FirstOrDefault(m =>
            m.DeletedAt is null
            && MessageMatchesItemId(m, itemId));
        if (msg?.Attachments == null)
            return null;

        var images = msg.Attachments
            .Where(a => IsImageAttachment(a))
            .ToList();
        if (attIndex < 0 || attIndex >= images.Count)
            return null;

        var att = images[attIndex];
        var ts = msg.ModifiedAt ?? msg.Timestamp ?? DateTime.UtcNow;
        return new GalleryImage(
            Id: imageId,
            Name: string.IsNullOrWhiteSpace(att.Name) ? "chat-image.png" : att.Name,
            ContentType: att.ContentType,
            DataBase64: att.DataBase64,
            Size: att.Size > 0 ? att.Size : (long)(att.DataBase64.Length * 0.75),
            ThumbnailBase64: null,
            Timestamp: ts,
            ModifiedAt: ts);
    }

    public async Task DeletePointerAsync(string imageId, CancellationToken ct = default)
    {
        if (!TryParseId(imageId, out var convoId, out var itemId, out var attIndex))
            return;

        var msgs = await _conversations.LoadConversationAsync(convoId, ct);
        var msgIndex = msgs.FindIndex(m =>
            m.DeletedAt is null
            && MessageMatchesItemId(m, itemId));
        if (msgIndex < 0)
            return;

        var msg = msgs[msgIndex];
        if (msg.Attachments == null || msg.Attachments.Count == 0)
            return;

        // Remove the Nth *image* attachment (same ordering as LoadThumbs)
        var imageOrdinal = -1;
        for (var i = 0; i < msg.Attachments.Count; i++)
        {
            if (!IsImageAttachment(msg.Attachments[i]))
                continue;
            imageOrdinal++;
            if (imageOrdinal != attIndex)
                continue;

            msg.Attachments.RemoveAt(i);
            var now = DateTime.UtcNow;
            msgs[msgIndex] = msg with
            {
                Attachments = msg.Attachments.Count > 0 ? msg.Attachments : null,
                ModifiedAt = now
            };
            await _conversations.SaveConversationAsync(convoId, msgs, ct);
            var index = await _conversations.LoadIndexAsync(ct);
            await _conversations.UpdateIndexAfterSaveAsync(convoId, msgs, index, ct);
            return;
        }
    }

    public async Task<string> CopyToAlbumAsync(string imageId, string targetAlbumId, CancellationToken ct = default)
    {
        if (GalleryConstants.IsMyMediaAlbum(targetAlbumId))
            throw new InvalidOperationException("Cannot add images into My Media (virtual album).");

        var img = await LoadImageAsync(imageId, ct);
        if (img == null || string.IsNullOrWhiteSpace(img.DataBase64))
            throw new InvalidOperationException("Chat image not found.");

        byte[] raw;
        try
        {
            raw = Convert.FromBase64String(NormalizeBase64(img.DataBase64));
        }
        catch
        {
            throw new InvalidOperationException("Invalid image data.");
        }

        var newId = Guid.NewGuid().ToString("N");
        await _gallery.UpsertImageFromRawBytesAsync(
            targetAlbumId,
            newId,
            img.Name,
            img.ContentType,
            raw,
            ct);
        return newId;
    }

    public async Task<int> CountImagesAsync(CancellationToken ct = default)
    {
        var n = 0;
        await foreach (var _ in EnumerateChatImagesAsync(ct))
            n++;
        return n;
    }

    private async IAsyncEnumerable<ChatImageRef> EnumerateChatImagesAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var index = await _conversations.LoadIndexAsync(ct);
        foreach (var convo in index.OrderByDescending(c => c.LastUpdated))
        {
            ct.ThrowIfCancellationRequested();
            List<ChatMessage> msgs;
            try
            {
                msgs = await _conversations.LoadConversationAsync(convo.Id, ct);
            }
            catch
            {
                continue;
            }

            foreach (var msg in msgs.Where(m => m.DeletedAt is null && m.Attachments is { Count: > 0 }))
            {
                var itemId = string.IsNullOrWhiteSpace(msg.ItemId)
                    ? StableFallbackItemId(msg)
                    : msg.ItemId!;
                var attIndex = 0;
                foreach (var att in msg.Attachments!)
                {
                    if (!IsImageAttachment(att))
                        continue;
                    var imageId = BuildId(convo.Id, itemId, attIndex);
                    yield return new ChatImageRef(
                        imageId,
                        convo.Id,
                        itemId,
                        attIndex,
                        att,
                        msg.ModifiedAt ?? msg.Timestamp ?? convo.LastUpdated);
                    attIndex++;
                }
            }
        }
    }

    private static bool IsImageAttachment(Attachment a) =>
        a.ContentType != null
        && a.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
        && !string.IsNullOrWhiteSpace(a.DataBase64);

    public static string BuildId(string convoId, string itemId, int attIndex) =>
        $"{IdPrefix}{convoId}|{itemId}|{attIndex}";

    public static bool TryParseId(string imageId, out string convoId, out string itemId, out int attIndex)
    {
        convoId = "";
        itemId = "";
        attIndex = -1;
        if (string.IsNullOrWhiteSpace(imageId) || !imageId.StartsWith(IdPrefix, StringComparison.Ordinal))
            return false;

        var rest = imageId[IdPrefix.Length..];
        var parts = rest.Split('|');
        if (parts.Length != 3)
            return false;
        if (!int.TryParse(parts[2], out attIndex) || attIndex < 0)
            return false;
        convoId = parts[0];
        itemId = parts[1];
        return !string.IsNullOrWhiteSpace(convoId) && !string.IsNullOrWhiteSpace(itemId);
    }

    private static bool MessageMatchesItemId(ChatMessage msg, string itemId)
    {
        var actual = string.IsNullOrWhiteSpace(msg.ItemId)
            ? StableFallbackItemId(msg)
            : msg.ItemId!;
        return string.Equals(actual, itemId, StringComparison.OrdinalIgnoreCase);
    }

    private static string StableFallbackItemId(ChatMessage msg)
    {
        // Legacy messages without ItemId: deterministic FNV-1a (not string.GetHashCode,
        // which is randomized per process and would make virtual IDs unreachable after restart).
        var text = $"{(msg.Role ?? "")}\n{(msg.Timestamp ?? DateTime.MinValue).Ticks}\n{msg.Content ?? ""}";
        uint hash = 2166136261;
        foreach (var ch in text)
        {
            hash ^= ch;
            hash *= 16777619;
        }
        var t = (msg.Timestamp ?? DateTime.MinValue).Ticks;
        return $"legacy-{t:x}-{hash:x8}";
    }

    private static string NormalizeBase64(string b64)
    {
        var s = b64.Trim();
        var comma = s.IndexOf(',');
        if (s.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma > 0)
            s = s[(comma + 1)..];
        return s;
    }

    public async Task<List<GalleryImage>> LoadVirtualMediaThumbsAsync(string kind, CancellationToken ct = default)
    {
        if (!ChatVirtualMediaKinds.IsKnown(kind))
            return new();
        var list = new List<GalleryImage>();
        await foreach (var item in EnumerateVirtualMediaAsync(kind, ct))
        {
            var size = item.Att.Size > 0 ? item.Att.Size : (long)(item.Att.DataBase64.Length * 0.75);
            list.Add(new GalleryImage(
                Id: item.ImageId,
                Name: string.IsNullOrWhiteSpace(item.Att.Name) ? $"{kind}-{item.ImageId[..Math.Min(12, item.ImageId.Length)]}" : item.Att.Name,
                ContentType: item.Att.ContentType,
                DataBase64: "",
                Size: size,
                ThumbnailBase64: item.Att.ThumbnailBase64,
                Timestamp: item.Timestamp,
                ModifiedAt: item.Timestamp));
        }

        return list
            .OrderByDescending(i => i.Timestamp ?? DateTime.MinValue)
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<GalleryImage?> LoadVirtualMediaAsync(string imageId, CancellationToken ct = default)
    {
        if (!ChatVirtualMedia.TryParseId(imageId, out var kind, out var convoId, out var itemId, out var targetOrdinal))
            return null;

        var msgs = await _conversations.LoadConversationAsync(convoId, ct);
        var msg = msgs.FirstOrDefault(m =>
            m.DeletedAt is null
            && MessageMatchesItemId(m, itemId));
        if (msg?.Attachments == null)
            return null;

        var ordinal = 0;
        foreach (var att in msg.Attachments)
        {
            if (!ChatVirtualMediaKinds.Matches(kind, att.ContentType) || string.IsNullOrWhiteSpace(att.DataBase64))
                continue;
            if (ordinal++ != targetOrdinal)
                continue;

            var ts = msg.ModifiedAt ?? msg.Timestamp ?? DateTime.UtcNow;
            return new GalleryImage(
                Id: imageId,
                Name: string.IsNullOrWhiteSpace(att.Name) ? $"{kind}.bin" : att.Name,
                ContentType: att.ContentType,
                DataBase64: att.DataBase64,
                Size: att.Size > 0 ? att.Size : (long)(att.DataBase64.Length * 0.75),
                ThumbnailBase64: att.ThumbnailBase64,
                Timestamp: ts,
                ModifiedAt: ts);
        }

        return null;
    }

    public Task DeleteVirtualMediaAsync(string imageId, CancellationToken ct = default) =>
        MutateVirtualMediaAsync(imageId, (att, _) => (null, true), ct);

    public Task SetVirtualMediaThumbnailAsync(string imageId, string thumbnailBase64, CancellationToken ct = default) =>
        MutateVirtualMediaAsync(imageId, (att, _) => (att with { ThumbnailBase64 = thumbnailBase64 }, false), ct);

    public async Task<bool> RenameMediaAsync(string imageId, string newName, CancellationToken ct = default)
    {
        if (ChatVirtualMedia.IsId(imageId))
        {
            return await MutateVirtualMediaAsync(
                imageId,
                (att, _) => (att with { Name = newName }, false),
                ct);
        }

        if (!TryParseId(imageId, out var convoId, out var itemId, out var attIndex))
            return false;

        var msgs = await _conversations.LoadConversationAsync(convoId, ct);
        var msgIndex = msgs.FindIndex(m =>
            m.DeletedAt is null
            && MessageMatchesItemId(m, itemId));
        if (msgIndex < 0)
            return false;

        var msg = msgs[msgIndex];
        if (msg.Attachments == null || msg.Attachments.Count == 0)
            return false;

        var imageOrdinal = -1;
        for (var i = 0; i < msg.Attachments.Count; i++)
        {
            if (!IsImageAttachment(msg.Attachments[i]))
                continue;
            imageOrdinal++;
            if (imageOrdinal != attIndex)
                continue;

            var list = msg.Attachments.ToList();
            list[i] = list[i] with { Name = newName };
            msgs[msgIndex] = msg with { Attachments = list };
            await _conversations.SaveConversationAsync(convoId, msgs, ct);
            var index = await _conversations.LoadIndexAsync(ct);
            await _conversations.UpdateIndexAfterSaveAsync(convoId, msgs, index, ct);
            return true;
        }

        return false;
    }

    private async Task<bool> MutateVirtualMediaAsync(
        string imageId,
        Func<Attachment, int, (Attachment? Replacement, bool Remove)?> mutate,
        CancellationToken ct)
    {
        if (!ChatVirtualMedia.TryParseId(imageId, out var kind, out var convoId, out var itemId, out var targetOrdinal))
            return false;

        var msgs = await _conversations.LoadConversationAsync(convoId, ct);
        var msgIndex = msgs.FindIndex(m =>
            m.DeletedAt is null
            && MessageMatchesItemId(m, itemId));
        if (msgIndex < 0)
            return false;

        var msg = msgs[msgIndex];
        if (msg.Attachments == null || msg.Attachments.Count == 0)
            return false;

        var list = msg.Attachments.ToList();
        var ordinal = 0;
        for (var i = 0; i < list.Count; i++)
        {
            var att = list[i];
            if (!ChatVirtualMediaKinds.Matches(kind, att.ContentType) || string.IsNullOrWhiteSpace(att.DataBase64))
                continue;
            if (ordinal++ != targetOrdinal)
                continue;

            var action = mutate(att, i);
            if (action is null)
                return false;
            var removed = action.Value.Remove;
            if (removed)
                list.RemoveAt(i);
            else if (action.Value.Replacement is { } replacement)
                list[i] = replacement;

            // Caching a poster/thumbnail or renaming is metadata only: keep the original message time
            // so media views do not reorder old clips as if they were newly generated.
            msgs[msgIndex] = msg with
            {
                Attachments = list.Count > 0 ? list : null,
                ModifiedAt = removed ? DateTime.UtcNow : msg.ModifiedAt
            };
            await _conversations.SaveConversationAsync(convoId, msgs, ct);
            var index = await _conversations.LoadIndexAsync(ct);
            await _conversations.UpdateIndexAfterSaveAsync(convoId, msgs, index, ct);
            return true;
        }

        return false;
    }

    public async Task<IReadOnlyList<(string AlbumId, string ImageId)>> PrepareLegacyVirtualMediaAsync(
        string kind, string albumId, CancellationToken ct = default)
    {
        if (!ChatVirtualMediaKinds.IsKnown(kind))
            return Array.Empty<(string, string)>();

        var physical = await _gallery.LoadAlbumThumbsAsync(albumId, ct);
        var byId = physical
            .Where(p => p.DeletedAt is null && !string.IsNullOrWhiteSpace(p.Id))
            .GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        if (byId.Count == 0)
            return Array.Empty<(string, string)>();

        var refs = new HashSet<(string AlbumId, string ImageId)>();
        var index = await _conversations.LoadIndexAsync(ct);
        foreach (var convo in index)
        {
            ct.ThrowIfCancellationRequested();
            List<ChatMessage> msgs;
            try { msgs = await _conversations.LoadConversationAsync(convo.Id, ct); }
            catch { continue; }

            var changed = false;
            for (var m = 0; m < msgs.Count; m++)
            {
                var msg = msgs[m];
                if (msg.DeletedAt is not null || msg.Attachments is not { Count: > 0 })
                    continue;

                var list = msg.Attachments.ToList();
                var msgChanged = false;
                for (var i = 0; i < list.Count; i++)
                {
                    var att = list[i];
                    if (!ChatVirtualMediaKinds.Matches(kind, att.ContentType)
                        || string.IsNullOrWhiteSpace(att.DataBase64)
                        || string.IsNullOrWhiteSpace(att.GalleryImageId))
                        continue;
                    if (!byId.TryGetValue(att.GalleryImageId, out var phys))
                        continue;
                    if (!string.IsNullOrWhiteSpace(att.GalleryAlbumId)
                        && !string.Equals(att.GalleryAlbumId, albumId, StringComparison.OrdinalIgnoreCase))
                        continue;

                    refs.Add((albumId, phys.Id));
                    if (string.IsNullOrWhiteSpace(att.ThumbnailBase64)
                        && !string.IsNullOrWhiteSpace(phys.ThumbnailBase64))
                    {
                        list[i] = att with { ThumbnailBase64 = phys.ThumbnailBase64 };
                        msgChanged = true;
                    }
                }

                if (msgChanged)
                {
                    msgs[m] = msg with { Attachments = list };
                    changed = true;
                }
            }

            if (changed)
            {
                await _conversations.SaveConversationAsync(convo.Id, msgs, ct);
                var updatedIndex = await _conversations.LoadIndexAsync(ct);
                await _conversations.UpdateIndexAfterSaveAsync(convo.Id, msgs, updatedIndex, ct);
            }
        }

        return refs.ToList();
    }

    private async IAsyncEnumerable<VirtualMediaRef> EnumerateVirtualMediaAsync(
        string kind,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var index = await _conversations.LoadIndexAsync(ct);
        foreach (var convo in index.OrderByDescending(c => c.LastUpdated))
        {
            ct.ThrowIfCancellationRequested();
            List<ChatMessage> msgs;
            try { msgs = await _conversations.LoadConversationAsync(convo.Id, ct); }
            catch { continue; }

            foreach (var msg in msgs.Where(m => m.DeletedAt is null && m.Attachments is { Count: > 0 }))
            {
                var itemId = string.IsNullOrWhiteSpace(msg.ItemId)
                    ? StableFallbackItemId(msg)
                    : msg.ItemId!;
                var ordinal = 0;
                foreach (var att in msg.Attachments!)
                {
                    if (!ChatVirtualMediaKinds.Matches(kind, att.ContentType) || string.IsNullOrWhiteSpace(att.DataBase64))
                        continue;
                    var imageId = ChatVirtualMedia.BuildId(kind, convo.Id, itemId, ordinal);
                    ordinal++;
                    yield return new VirtualMediaRef(
                        imageId,
                        convo.Id,
                        itemId,
                        att,
                        msg.ModifiedAt ?? msg.Timestamp ?? convo.LastUpdated);
                }
            }
        }
    }

    private sealed record VirtualMediaRef(
        string ImageId,
        string ConvoId,
        string ItemId,
        Attachment Att,
        DateTime Timestamp);

    private sealed record ChatImageRef(
        string ImageId,
        string ConvoId,
        string ItemId,
        int AttIndex,
        Attachment Att,
        DateTime Timestamp);
}
