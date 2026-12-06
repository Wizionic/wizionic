using App.Core.Lemonade;
using App.Core.Storage;

namespace App.Shared.Services.Lemonade;

/// <summary>
/// Saves generated WAV clips as encrypted Gallery items in the dedicated
/// "Audio" album, reusing Gallery storage, quota, sync, and move/delete flows.
/// </summary>
public sealed class LemonadeAudioCreationStore : ILemonadeAudioCreationStore
{
    private const string AudioContentType = "audio/wav";

    private readonly IGalleryStore _gallery;
    private readonly IGallerySyncBridge _syncBridge;

    public LemonadeAudioCreationStore(IGalleryStore gallery, IGallerySyncBridge syncBridge)
    {
        _gallery = gallery ?? throw new ArgumentNullException(nameof(gallery));
        _syncBridge = syncBridge ?? throw new ArgumentNullException(nameof(syncBridge));
    }

    public async Task<LemonadeAudioCreationResult> SaveAsync(
        LemonadeAudioCreationRequest request,
        CancellationToken ct = default)
    {
        if (request.AudioBytes is not { Length: > 0 })
            return LemonadeAudioCreationResult.Fail("The audio clip has no data to save.");

        try
        {
            var albumId = LemonadeAudioCreationDefaults.AlbumId;
            var index = await _gallery.LoadIndexAsync(ct);
            var album = index.FirstOrDefault(a =>
                string.Equals(a.Id, albumId, StringComparison.OrdinalIgnoreCase));

            if (album is null)
            {
                try
                {
                    await _gallery.CreateAlbumAsync(albumId, LemonadeAudioCreationDefaults.AlbumTitle, ct);
                }
                catch
                {
                    // A concurrent save may have created it; Upsert below decides.
                }
            }

            var title = string.IsNullOrWhiteSpace(album?.Title)
                ? LemonadeAudioCreationDefaults.AlbumTitle
                : album!.Title;

            var now = DateTime.UtcNow;
            var imageId = Guid.NewGuid().ToString("N");
            var name = string.IsNullOrWhiteSpace(request.FileName)
                ? $"lemonade-audio-{now:yyyyMMdd-HHmmss}.wav"
                : request.FileName;

            var image = new GalleryImage(
                Id: imageId,
                Name: name,
                ContentType: AudioContentType,
                DataBase64: Convert.ToBase64String(request.AudioBytes),
                Size: request.AudioBytes.LongLength,
                Timestamp: now,
                ModifiedAt: now);

            await _gallery.UpsertImageAsync(albumId, image, ct);

            _syncBridge.ScheduleAutoSyncAlbumImageAfterLocalSave(albumId, imageId);
            _syncBridge.ScheduleAutoSyncAlbumMetaAfterLocalSave(albumId, title);

            return LemonadeAudioCreationResult.Ok(albumId, imageId);
        }
        catch (Exception ex)
        {
            return LemonadeAudioCreationResult.Fail(ex.Message);
        }
    }
}
