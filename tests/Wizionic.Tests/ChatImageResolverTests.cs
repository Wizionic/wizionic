using App.Core.Tools;
using App.Shared.Services.Tools;

namespace Wizionic.Tests;

public class ChatImageResolverTests
{
    [Fact]
    public void Explicit_base64_wins_and_strips_data_uri_prefix()
    {
        var media = new FakeMediaBuffer();
        media.AddImage("c1", Convert.ToBase64String(new byte[] { 1, 2, 3 }), "image/png", "upload.png", "user-upload");

        var result = ChatImageResolver.Resolve(media, "c1", "data:image/png;base64,AQID", generationId: "img_missing");

        Assert.Null(result.Error);
        Assert.Equal("AQID", result.Base64);
        Assert.Contains("explicit", result.SourceNote);
    }

    [Fact]
    public void Generation_id_resolves_the_buffered_chat_image()
    {
        var media = new FakeMediaBuffer();
        var uploadId = media.AddImage("c1", "VVBMT0FE", "image/png", "app.png", "user-upload");
        media.AddImage("c1", "T1RIRVI=", "image/png", "other.png", "lemonade_generate");

        var result = ChatImageResolver.Resolve(media, "c1", null, uploadId);

        Assert.Null(result.Error);
        Assert.Equal("VVBMT0FE", result.Base64);
        Assert.Contains(uploadId, result.SourceNote);
        Assert.Contains("app.png", result.SourceNote);
    }

    [Fact]
    public void Missing_generation_id_falls_back_to_the_latest_chat_image()
    {
        var media = new FakeMediaBuffer();
        var latestId = media.AddImage("c1", "TEFURVNU", "image/png", "latest.png", "user-upload");

        var result = ChatImageResolver.Resolve(media, "c1", null, "img_gone");

        Assert.Null(result.Error);
        Assert.Equal("TEFURVNU", result.Base64);
        Assert.Contains("not in this session", result.SourceNote);
        Assert.Contains(latestId, result.SourceNote);
    }

    [Fact]
    public void No_generation_id_uses_the_latest_image_including_uploads()
    {
        var media = new FakeMediaBuffer();
        media.AddImage("c1", "T0xE", "image/png", "old.png", "lemonade_generate");
        media.AddImage("c1", "VVBMT0FE", "image/png", "app.png", "user-upload");

        var result = ChatImageResolver.Resolve(media, "c1", null, null);

        Assert.Null(result.Error);
        Assert.Equal("VVBMT0FE", result.Base64);
        Assert.Contains("latest chat image", result.SourceNote);
        Assert.Contains("app.png", result.SourceNote);
    }

    [Fact]
    public void Empty_chat_returns_an_actionable_error()
    {
        var result = ChatImageResolver.Resolve(new FakeMediaBuffer(), "c1", null, null);

        Assert.Null(result.Base64);
        Assert.Contains("Attach or generate an image", result.Error);
    }

    private sealed class FakeMediaBuffer : IConversationMediaBuffer
    {
        private readonly Dictionary<string, List<BufferedImage>> _byConvo = new();

        public string AddImage(string conversationId, string base64, string contentType, string? name = null,
            string? source = null, string? galleryAlbumId = null, string? galleryImageId = null)
        {
            var list = List(conversationId);
            var id = "img_" + (list.Count + 1);
            list.Add(new BufferedImage(id, base64, contentType, name, source, DateTime.UtcNow, galleryAlbumId, galleryImageId));
            return id;
        }

        public bool TryGetImage(string conversationId, string generationId, out BufferedImage? image)
        {
            image = List(conversationId).LastOrDefault(i => i.GenerationId == generationId);
            return image is not null;
        }

        public bool SetImageGalleryLink(string conversationId, string generationId, string albumId, string imageId) => true;

        public bool TryGetLatestImage(string conversationId, out BufferedImage? image)
        {
            image = List(conversationId).LastOrDefault();
            return image is not null;
        }

        public IReadOnlyList<BufferedImageSummary> ListRecent(string conversationId, int max = 8) =>
            Array.Empty<BufferedImageSummary>();

        public string AddDocument(string conversationId, string base64, string contentType, string? name = null,
            string? source = null) => "doc_1";

        public bool TryGetDocument(string conversationId, string documentId, out BufferedDocument? document)
        {
            document = null;
            return false;
        }

        public IReadOnlyList<BufferedDocumentSummary> ListRecentDocuments(string conversationId, int max = 8) =>
            Array.Empty<BufferedDocumentSummary>();

        public string AddArtifact(string conversationId, string base64, string contentType, string? name = null,
            string? source = null, string? galleryAlbumId = null, string? galleryImageId = null,
            string? thumbnailBase64 = null) => "art_1";

        public bool TryGetArtifact(string conversationId, string artifactId, out BufferedArtifact? artifact)
        {
            artifact = null;
            return false;
        }

        public IReadOnlyList<BufferedArtifactSummary> ListRecentArtifacts(string conversationId, int max = 8) =>
            Array.Empty<BufferedArtifactSummary>();

        public void ClearConversation(string conversationId) => _byConvo.Remove(conversationId);

        private List<BufferedImage> List(string convoId)
        {
            if (!_byConvo.TryGetValue(convoId, out var list))
                _byConvo[convoId] = list = new();
            return list;
        }
    }
}
