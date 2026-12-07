using App.Core.Lemonade;
using App.Core.Storage;

namespace App.Shared.Services.Lemonade;

/// <summary>
/// Saves generated video clips as encrypted Gallery items in the dedicated
/// "Videos" album, reusing Gallery storage, quota, sync, and move/delete flows.
/// </summary>
public sealed class LemonadeVideoCreationStore : ILemonadeVideoCreationStore
{
    private readonly IGalleryStore _gallery;
    private readonly IGallerySyncBridge _syncBridge;

    public LemonadeVideoCreationStore(IGalleryStore gallery, IGallerySyncBridge syncBridge)
    {
        _gallery = gallery ?? throw new ArgumentNullException(nameof(gallery));
        _syncBridge = syncBridge ?? throw new ArgumentNullException(nameof(syncBridge));
    }

    public async Task<LemonadeVideoCreationResult> SaveAsync(
        LemonadeVideoCreationRequest request,
        CancellationToken ct = default)
    {
        if (request.VideoBytes is not { Length: > 0 })
            return LemonadeVideoCreationResult.Fail("The video has no data to save.");

        try
        {
            var albumId = LemonadeVideoCreationDefaults.AlbumId;
            var index = await _gallery.LoadIndexAsync(ct);
            var album = index.FirstOrDefault(a =>
                string.Equals(a.Id, albumId, StringComparison.OrdinalIgnoreCase));

            if (album is null)
            {
                try
                {
                    await _gallery.CreateAlbumAsync(albumId, LemonadeVideoCreationDefaults.AlbumTitle, ct);
                }
                catch
                {
                    // A concurrent save may have created it; Upsert below decides.
                }
            }

            var title = string.IsNullOrWhiteSpace(album?.Title)
                ? LemonadeVideoCreationDefaults.AlbumTitle
                : album!.Title;

            var now = DateTime.UtcNow;
            var imageId = Guid.NewGuid().ToString("N");
            var name = string.IsNullOrWhiteSpace(request.FileName)
                ? $"lemonade-video-{now:yyyyMMdd-HHmmss}.webm"
                : request.FileName;
            var contentType = string.IsNullOrWhiteSpace(request.ContentType)
                ? "video/webm"
                : request.ContentType;

            var image = new GalleryImage(
                Id: imageId,
                Name: name,
                ContentType: contentType,
                DataBase64: Convert.ToBase64String(request.VideoBytes),
                Size: request.VideoBytes.LongLength,
                ThumbnailBase64: string.IsNullOrWhiteSpace(request.ThumbnailBase64)
                    ? null
                    : request.ThumbnailBase64,
                Timestamp: now,
                ModifiedAt: now);

            await _gallery.UpsertImageAsync(albumId, image, ct);

            _syncBridge.ScheduleAutoSyncAlbumImageAfterLocalSave(albumId, imageId);
            _syncBridge.ScheduleAutoSyncAlbumMetaAfterLocalSave(albumId, title);

            return LemonadeVideoCreationResult.Ok(albumId, imageId);
        }
        catch (Exception ex)
        {
            return LemonadeVideoCreationResult.Fail(ex.Message);
        }
    }
}
