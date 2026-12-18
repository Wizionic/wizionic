namespace App.Core.Storage;

/// <summary>
/// Virtual "My Media" library: image attachments across chat conversations (pointers into chat storage).
/// </summary>
public interface IChatMediaLibrary
{
    /// <summary>Thumbs/meta for the grid — may include full base64 as ThumbnailBase64 when no separate thumb.</summary>
    Task<List<GalleryImage>> LoadThumbsAsync(CancellationToken ct = default);

    /// <summary>Full image for lightbox / download / move. Id from <see cref="LoadThumbsAsync"/>.</summary>
    Task<GalleryImage?> LoadImageAsync(string imageId, CancellationToken ct = default);

    /// <summary>Remove the attachment from its source chat message (pointer disappears from My Media).</summary>
    Task DeletePointerAsync(string imageId, CancellationToken ct = default);

    /// <summary>
    /// Copy image bytes into a real gallery album. Chat attachment is left in place
    /// (My Media still lists it until the chat image is deleted).
    /// Returns the new gallery image id.
    /// </summary>
    Task<string> CopyToAlbumAsync(string imageId, string targetAlbumId, CancellationToken ct = default);

    /// <summary>Count of chat images (for album list date/activity; optional).</summary>
    Task<int> CountImagesAsync(CancellationToken ct = default);

    /// <summary>
    /// Virtual grid rows for generated video/audio/3D chat attachments. Items have no
    /// DataBase64; load bytes with <see cref="LoadVirtualMediaAsync"/>.
    /// </summary>
    Task<List<GalleryImage>> LoadVirtualMediaThumbsAsync(string kind, CancellationToken ct = default);

    /// <summary>Full virtual media item (video/audio/3D) from a virtual id.</summary>
    Task<GalleryImage?> LoadVirtualMediaAsync(string imageId, CancellationToken ct = default);

    /// <summary>Remove a virtual item's attachment from its source chat message.</summary>
    Task DeleteVirtualMediaAsync(string imageId, CancellationToken ct = default);

    /// <summary>
    /// Rename a virtual item by id: either a My Media chat image (<c>chat|...</c>) or
    /// a generated video/audio/3D attachment (<c>chat-media|...</c>). Updates the source
    /// message attachment name and returns false when the item is missing.
    /// </summary>
    Task<bool> RenameMediaAsync(string imageId, string newName, CancellationToken ct = default);

    /// <summary>Persist a poster/thumbnail on the source chat attachment (legacy backfill).</summary>
    Task SetVirtualMediaThumbnailAsync(string imageId, string thumbnailBase64, CancellationToken ct = default);

    /// <summary>
    /// Legacy media items were auto-saved physically with GalleryAlbumId/GalleryImageId on
    /// their chat attachment. Copy physical thumbnails onto those attachments and return
    /// the physical (albumId, imageId) pairs that can now be removed from the auto album.
    /// </summary>
    Task<IReadOnlyList<(string AlbumId, string ImageId)>> PrepareLegacyVirtualMediaAsync(
        string kind, string albumId, CancellationToken ct = default);
}
