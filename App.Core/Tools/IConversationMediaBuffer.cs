namespace App.Core.Tools;

/// <summary>
/// Per-conversation ring of AI-generated images for tool follow-ups
/// (e.g. save_to_gallery without re-passing multi-MB base64).
/// </summary>
public interface IConversationMediaBuffer
{
    /// <summary>Store image; returns a short id (e.g. img_a3f2) for tools / model reference.</summary>
    string AddImage(
        string conversationId,
        string base64,
        string contentType,
        string? name = null,
        string? source = null,
        string? galleryAlbumId = null,
        string? galleryImageId = null);

    bool TryGetImage(string conversationId, string generationId, out BufferedImage? image);

    /// <summary>Attach the Creations album/image id after a tool saves the image.</summary>
    bool SetImageGalleryLink(string conversationId, string generationId, string albumId, string imageId);

    /// <summary>Most recent image for this conversation.</summary>
    bool TryGetLatestImage(string conversationId, out BufferedImage? image);

    /// <summary>Newest first, capped — no base64 (for list / disambiguation).</summary>
    IReadOnlyList<BufferedImageSummary> ListRecent(string conversationId, int max = 8);

    /// <summary>Store a generated document (e.g. PDF); returns a short id (e.g. doc_a3f2).</summary>
    string AddDocument(
        string conversationId,
        string base64,
        string contentType,
        string? name = null,
        string? source = null);

    bool TryGetDocument(string conversationId, string documentId, out BufferedDocument? document);

    /// <summary>Newest first, capped — no base64.</summary>
    IReadOnlyList<BufferedDocumentSummary> ListRecentDocuments(string conversationId, int max = 8);

    /// <summary>
    /// Store a generated artifact (3D mesh, audio clip, video) so it can be attached
    /// to the chat turn without passing multi-MB base64 through the model.
    /// Returns a short id (e.g. art_a3f2).
    /// </summary>
    string AddArtifact(
        string conversationId,
        string base64,
        string contentType,
        string? name = null,
        string? source = null,
        string? galleryAlbumId = null,
        string? galleryImageId = null,
        string? thumbnailBase64 = null);

    bool TryGetArtifact(string conversationId, string artifactId, out BufferedArtifact? artifact);

    /// <summary>Newest first, capped — no base64.</summary>
    IReadOnlyList<BufferedArtifactSummary> ListRecentArtifacts(string conversationId, int max = 8);

    void ClearConversation(string conversationId);
}

public sealed record BufferedImage(
    string GenerationId,
    string Base64,
    string ContentType,
    string? Name,
    string? Source,
    DateTime CreatedUtc,
    string? GalleryAlbumId = null,
    string? GalleryImageId = null);

public sealed record BufferedImageSummary(
    string GenerationId,
    string? Name,
    string ContentType,
    string? Source,
    DateTime CreatedUtc,
    long ApproxBytes);

public sealed record BufferedDocument(
    string DocumentId,
    string Base64,
    string ContentType,
    string? Name,
    string? Source,
    DateTime CreatedUtc);

public sealed record BufferedDocumentSummary(
    string DocumentId,
    string? Name,
    string ContentType,
    string? Source,
    DateTime CreatedUtc,
    long ApproxBytes);

public sealed record BufferedArtifact(
    string ArtifactId,
    string Base64,
    string ContentType,
    string? Name,
    string? Source,
    DateTime CreatedUtc,
    string? GalleryAlbumId = null,
    string? GalleryImageId = null,
    string? ThumbnailBase64 = null);

public sealed record BufferedArtifactSummary(
    string ArtifactId,
    string? Name,
    string ContentType,
    string? Source,
    DateTime CreatedUtc,
    long ApproxBytes);
