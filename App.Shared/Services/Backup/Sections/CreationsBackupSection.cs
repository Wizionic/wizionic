using System.Text;
using App.Core.Backup;
using App.Core.Storage;

namespace App.Shared.Services.Backup.Sections;

/// <summary>Creations: album metadata and original media bytes, with a readable HTML gallery.</summary>
public sealed class CreationsBackupSection : IBackupSectionHandler
{
    private readonly IGalleryStore _store;
    private readonly IGallerySyncBridge? _sync;

    public CreationsBackupSection(IGalleryStore store, IGallerySyncBridge? sync = null)
    {
        _store = store;
        _sync = sync;
    }

    public BackupSection Section => BackupSection.Creations;
    public string Id => "creations";
    public bool IsSupported => true;

    public async Task<IReadOnlyList<BackupItemInfo>> ListItemsAsync(CancellationToken ct = default)
    {
        var albums = await _store.LoadIndexAsync(ct);
        return albums
            .Where(a => !GalleryConstants.IsMyMediaAlbum(a.Id))
            .Select(a => new BackupItemInfo(a.Id, a.Title, a.IsPasswordProtected ? "password-protected" : null))
            .ToList();
    }

    public async Task<IReadOnlyList<BackupItemInfo>> ListBackupItemsAsync(
        BackupSectionContext context,
        CancellationToken ct = default)
    {
        var file = await ReadCreationsFileAsync(context, ct);
        return file.Albums
            .Where(a => !GalleryConstants.IsMyMediaAlbum(a.Id))
            .Select(a => new BackupItemInfo(a.Id, a.Title, null, a.Images.Count))
            .ToList();
    }

    public async Task<BackupSectionExport> ExportAsync(BackupSectionContext context, CancellationToken ct = default)
    {
        var albums = (await _store.LoadIndexAsync(ct))
            .Where(a => !GalleryConstants.IsMyMediaAlbum(a.Id))
            .ToList();

        var file = new CreationsBackupFile();
        var itemErrors = new List<string>();
        var skippedProtected = 0;

        for (var i = 0; i < albums.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var album = albums[i];
            context.Report("album", i, albums.Count);

            if (!context.IsItemSelected(album.Id))
                continue;

            if (album.IsPasswordProtected && !context.Settings.IncludeProtected)
            {
                skippedProtected++;
                continue;
            }

            var backup = new AlbumBackup
            {
                Id = album.Id,
                Title = album.Title,
                LastUpdatedUtc = album.LastUpdated,
                IsPasswordProtected = album.IsPasswordProtected,
                ProtectionChangedTicks = album.ProtectionChangedTicks,
                SortOrder = album.SortOrder
            };

            List<GalleryImage> metas;
            try
            {
                metas = (await _store.LoadAlbumThumbsAsync(album.Id, ct))
                    .Where(m => m.DeletedAt is null)
                    .ToList();
            }
            catch (Exception ex)
            {
                itemErrors.Add($"{album.Title}: {ex.Message}");
                metas = [];
            }

            foreach (var meta in metas)
            {
                ct.ThrowIfCancellationRequested();
                GalleryImage? image;
                try { image = await _store.LoadImageAsync(album.Id, meta.Id, ct); }
                catch { image = null; }
                if (image is null || image.DeletedAt is not null ||
                    !TryDecodeBase64(image.DataBase64, out var bytes))
                    continue;

                var extension = BackupPaths.ExtensionForContentType(image.ContentType, image.Name);
                var relative = $"media/{BackupPaths.SafeFileSegment(album.Id)}/{BackupPaths.SafeFileSegment(image.Id)}{extension}";
                await context.WriteBytesAsync(relative, bytes, ct, allowReuse: true);

                backup.Images.Add(new AlbumImageBackup
                {
                    Id = image.Id,
                    Name = image.Name,
                    ContentType = image.ContentType,
                    Size = bytes.LongLength,
                    Width = image.Width,
                    Height = image.Height,
                    Timestamp = image.Timestamp,
                    ModifiedAt = image.ModifiedAt,
                    File = relative
                });
            }

            file.Albums.Add(backup);
        }

        await context.WriteTextAsync("albums.json", BackupJson.Serialize(file), ct);
        await context.WriteTextAsync("index.html", BuildIndex(file), ct);

        context.Report("done", 1, 1);
        var notes = new List<string>();
        if (skippedProtected > 0)
            notes.Add($"Skipped {skippedProtected} password-protected album(s).");
        else if (file.Albums.Any(a => a.IsPasswordProtected))
            notes.Add("Includes password-protected album(s) as plaintext.");
        if (itemErrors.Count > 0)
            notes.Add("Could not read: " + string.Join("; ", itemErrors));
        var count = file.Albums.Count + file.Albums.Sum(a => a.Images.Count);
        return new BackupSectionExport(count, notes.Count == 0 ? null : string.Join(" ", notes));
    }

    public async Task<RestoreCounts> PreviewRestoreAsync(
        BackupSectionContext context,
        RestoreOptions options,
        CancellationToken ct = default)
    {
        var file = await ReadCreationsFileAsync(context, ct);
        var localAlbums = (await _store.LoadManifestEntriesAsync(ct: ct))
            .ToDictionary(e => e.Id, e => e, StringComparer.OrdinalIgnoreCase);
        var localImages = (await _store.LoadImageManifestEntriesAsync(ct))
            .ToDictionary(e => e.Id, e => e, StringComparer.OrdinalIgnoreCase);

        var added = 0;
        var existing = 0;
        var deleted = 0;
        var missingImages = 0;

        foreach (var album in file.Albums.Where(a => !GalleryConstants.IsMyMediaAlbum(a.Id)))
        {
            if (!context.IsItemSelected(album.Id))
                continue;

            if (localAlbums.TryGetValue(album.Id, out var local))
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

            foreach (var image in album.Images)
            {
                var key = album.Id + "/" + image.Id;
                if (!localImages.TryGetValue(key, out var localImage) || localImage.IsDeleted)
                    missingImages++;
            }
        }

        return new RestoreCounts(added, existing, deleted, missingImages, file.Albums.Count);
    }

    public async Task<RestoreSectionResult> RestoreAsync(
        BackupSectionContext context,
        RestoreOptions options,
        CancellationToken ct = default)
    {
        var file = await ReadCreationsFileAsync(context, ct);
        var localAlbums = (await _store.LoadManifestEntriesAsync(ct: ct))
            .ToDictionary(e => e.Id, e => e, StringComparer.OrdinalIgnoreCase);
        var localImages = (await _store.LoadImageManifestEntriesAsync(ct))
            .ToDictionary(e => e.Id, e => e, StringComparer.OrdinalIgnoreCase);

        var imported = 0;
        var skipped = 0;
        var failed = 0;
        string? error = null;

        foreach (var album in file.Albums.Where(a => !GalleryConstants.IsMyMediaAlbum(a.Id)))
        {
            ct.ThrowIfCancellationRequested();
            if (!context.IsItemSelected(album.Id))
                continue;

            try
            {
                localAlbums.TryGetValue(album.Id, out var local);
                var isDeleted = local?.IsDeleted == true;
                var isExisting = local is not null && !isDeleted;
                if (isDeleted && !options.RestoreDeleted)
                {
                    skipped += album.Images.Count;
                    continue;
                }

                var asCopy = options.RestoreAsCopy && (isExisting || isDeleted);
                var id = asCopy ? "restored-" + Guid.NewGuid().ToString("N") : album.Id;
                var title = asCopy ? CopyTitle(album.Title) : album.Title;
                var overwrite = options.Mode == RestoreMode.Replace ||
                                asCopy ||
                                !isExisting ||
                                (isDeleted && options.RestoreDeleted);

                if (overwrite)
                {
                    await _store.CreateAlbumAsync(id, title, ct);
                    await _store.UpdateAlbumMetaAsync(id, title, ct);
                    await _store.SetPasswordProtectedAsync(
                        id,
                        album.IsPasswordProtected,
                        album.ProtectionChangedTicks > 0 ? album.ProtectionChangedTicks : null,
                        ct);
                    _sync?.ScheduleAutoSyncAlbumMetaAfterLocalSave(id, title);
                }

                foreach (var image in album.Images)
                {
                    var key = album.Id + "/" + image.Id;
                    localImages.TryGetValue(key, out var localImage);
                    var imageDeleted = localImage?.IsDeleted == true;
                    var imageExists = localImage is not null && !imageDeleted;
                    if (imageExists && options.Mode == RestoreMode.Merge && !asCopy)
                    {
                        skipped++;
                        continue;
                    }

                    byte[] bytes;
                    try { bytes = await context.ReadBytesAsync(image.File, ct); }
                    catch { continue; }
                    if (bytes.Length == 0)
                        continue;

                    await _store.UpsertImageFromRawBytesAsync(
                        id,
                        image.Id,
                        image.Name,
                        image.ContentType,
                        bytes,
                        ct);
                    imported++;
                    _sync?.ScheduleAutoSyncAlbumImageAfterLocalSave(id, image.Id);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                failed++;
                error = AppendError(error, $"{album.Title}: {ex.Message}");
            }
        }

        return new RestoreSectionResult(Id, imported, skipped, failed, error);
    }

    private static async Task<CreationsBackupFile> ReadCreationsFileAsync(
        BackupSectionContext context,
        CancellationToken ct)
    {
        var json = await context.ReadTextAsync("albums.json", ct);
        var file = BackupJson.Deserialize<CreationsBackupFile>(json)
                   ?? throw new InvalidDataException("creations/albums.json is missing or invalid.");
        if (!string.IsNullOrWhiteSpace(file.Schema) &&
            !file.Schema.StartsWith("wizionic.backup.creations/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unsupported creations backup schema: " + file.Schema);
        file.Albums ??= [];
        foreach (var album in file.Albums)
            album.Images ??= [];
        return file;
    }

    private static string BuildIndex(CreationsBackupFile file)
    {
        var body = new StringBuilder();
        if (file.Albums.Count == 0)
        {
            body.AppendLine("<p class=\"muted\">No Creations albums were included in this backup.</p>");
            return BackupHtml.Page("Creations", body.ToString(), "0 albums");
        }

        body.AppendLine("<h2>Albums</h2><ul class=\"toc\">");
        foreach (var album in file.Albums)
        {
            body.Append("<li><a href=\"#album-").Append(BackupHtml.Encode(album.Id)).Append("\">")
                .Append(BackupHtml.Encode(album.Title)).Append("</a> <span class=\"muted\">(")
                .Append(album.Images.Count).AppendLine(" items)</span></li>");
        }
        body.AppendLine("</ul>");

        foreach (var album in file.Albums)
        {
            body.Append("<h2 id=\"album-").Append(BackupHtml.Encode(album.Id)).Append("\">")
                .Append(BackupHtml.Encode(album.Title)).AppendLine("</h2>");
            body.Append("<p class=\"meta\">")
                .Append(BackupHtml.Encode(album.LastUpdatedUtc.ToLocalTime().ToString("MMM d, yyyy HH:mm")));
            if (album.IsPasswordProtected)
                body.Append(" · password-protected album");
            body.AppendLine("</p>");

            if (album.Images.Count == 0)
            {
                body.AppendLine("<p class=\"muted\">No items in this album.</p>");
                continue;
            }

            body.AppendLine("<div>");
            foreach (var image in album.Images)
            {
                var filePath = BackupHtml.Encode(image.File);
                if (image.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                {
                    body.Append("<a href=\"").Append(filePath).Append("\"><img src=\"").Append(filePath)
                        .Append("\" alt=\"").Append(BackupHtml.Encode(image.Name))
                        .Append("\" style=\"max-width:220px;max-height:180px;border-radius:6px;margin:4px;\"></a>");
                }
                else if (image.ContentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
                {
                    body.Append("<video controls preload=\"none\" src=\"").Append(filePath)
                        .Append("\" style=\"max-width:320px;max-height:220px;margin:4px;\"></video>");
                }
                else if (image.ContentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
                {
                    body.Append("<audio controls preload=\"none\" src=\"").Append(filePath)
                        .Append("\" style=\"margin:4px;\"></audio>");
                }
                else
                {
                    body.Append("<a href=\"").Append(filePath).Append("\" style=\"display:inline-block;margin:4px;\">")
                        .Append(BackupHtml.Encode(image.Name)).Append("</a>");
                }
            }
            body.AppendLine("</div>");
        }

        var count = file.Albums.Sum(a => a.Images.Count);
        return BackupHtml.Page("Creations", body.ToString(),
            $"{file.Albums.Count} album{(file.Albums.Count == 1 ? "" : "s")} · {count} items");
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
        var name = string.IsNullOrWhiteSpace(title) ? "Album" : title.Trim();
        return $"{name} (restored {DateTime.Now:yyyy-MM-dd})";
    }

    private static string? AppendError(string? current, string next) =>
        string.IsNullOrWhiteSpace(current) ? next : current + "; " + next;
}
