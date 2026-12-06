using App.Core.Lemonade;
using App.Core.Storage;

namespace App.Shared.Services.Lemonade;

/// <summary>
/// Saves generated GLB meshes as encrypted Gallery items in the dedicated
/// "3D Models" album, reusing the Gallery's storage, thumbnails, quota and sync.
/// </summary>
public sealed class Lemonade3DCreationStore : ILemonade3DCreationStore
{
    private const string GltfContentType = "model/gltf-binary";

    private readonly IGalleryStore _gallery;
    private readonly IGallerySyncBridge _syncBridge;

    public Lemonade3DCreationStore(IGalleryStore gallery, IGallerySyncBridge syncBridge)
    {
        _gallery = gallery ?? throw new ArgumentNullException(nameof(gallery));
        _syncBridge = syncBridge ?? throw new ArgumentNullException(nameof(syncBridge));
    }

    public async Task<Lemonade3DCreationResult> SaveAsync(
        Lemonade3DCreationRequest request,
        CancellationToken ct = default)
    {
        if (request.GlbBytes is not { Length: > 0 })
            return Lemonade3DCreationResult.Fail("The 3D model has no data to save.");

        try
        {
            var albumId = Lemonade3DCreationDefaults.AlbumId;
            var index = await _gallery.LoadIndexAsync(ct);
            var album = index.FirstOrDefault(a =>
                string.Equals(a.Id, albumId, StringComparison.OrdinalIgnoreCase));

            if (album is null)
            {
                try
                {
                    await _gallery.CreateAlbumAsync(albumId, Lemonade3DCreationDefaults.AlbumTitle, ct);
                }
                catch
                {
                    // A concurrent save may have created it; Upsert below decides.
                }
            }

            var title = string.IsNullOrWhiteSpace(album?.Title)
                ? Lemonade3DCreationDefaults.AlbumTitle
                : album!.Title;

            var now = DateTime.UtcNow;
            var imageId = Guid.NewGuid().ToString("N");
            var thumbnail = string.IsNullOrWhiteSpace(request.ThumbnailBase64)
                ? request.SourceImageBase64
                : request.ThumbnailBase64;
            var name = string.IsNullOrWhiteSpace(request.FileName)
                ? $"lemonade-3d-{now:yyyyMMdd-HHmmss}.glb"
                : request.FileName;

            var image = new GalleryImage(
                Id: imageId,
                Name: name,
                ContentType: GltfContentType,
                DataBase64: Convert.ToBase64String(request.GlbBytes),
                Size: request.GlbBytes.LongLength,
                ThumbnailBase64: thumbnail,
                Timestamp: now,
                ModifiedAt: now);

            await _gallery.UpsertImageAsync(albumId, image, ct);

            _syncBridge.ScheduleAutoSyncAlbumImageAfterLocalSave(albumId, imageId);
            _syncBridge.ScheduleAutoSyncAlbumMetaAfterLocalSave(albumId, title);

            return Lemonade3DCreationResult.Ok(albumId, imageId);
        }
        catch (Exception ex)
        {
            return Lemonade3DCreationResult.Fail(ex.Message);
        }
    }
}
