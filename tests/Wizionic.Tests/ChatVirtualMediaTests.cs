using App.Core.Storage;

namespace Wizionic.Tests;

public class ChatVirtualMediaTests
{
    [Theory]
    [InlineData(ChatVirtualMediaKinds.Video)]
    [InlineData(ChatVirtualMediaKinds.Audio)]
    [InlineData(ChatVirtualMediaKinds.Model)]
    public void Virtual_media_ids_round_trip(string kind)
    {
        var id = ChatVirtualMedia.BuildId(kind, "convo-1", "msg-2", 3);

        Assert.True(ChatVirtualMedia.IsId(id));
        Assert.True(ChatVirtualMedia.TryParseId(id, out var parsedKind, out var convo, out var msg, out var ordinal));
        Assert.Equal(kind, parsedKind);
        Assert.Equal("convo-1", convo);
        Assert.Equal("msg-2", msg);
        Assert.Equal(3, ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-virtual-id")]
    [InlineData("chat-media|unknown|convo|msg|0")]
    [InlineData("chat-media|video|convo|msg|-1")]
    [InlineData("chat-media|video|convo|msg|x")]
    [InlineData("chat|convo|msg|0")]
    public void Invalid_ids_are_rejected(string id)
    {
        Assert.False(ChatVirtualMedia.TryParseId(id, out _, out _, out _, out _));
    }

    [Theory]
    [InlineData(ChatVirtualMediaKinds.Video, "video/mp4", true)]
    [InlineData(ChatVirtualMediaKinds.Video, "audio/mpeg", false)]
    [InlineData(ChatVirtualMediaKinds.Audio, "audio/wav", true)]
    [InlineData(ChatVirtualMediaKinds.Audio, "video/webm", false)]
    [InlineData(ChatVirtualMediaKinds.Model, "model/gltf-binary", true)]
    [InlineData(ChatVirtualMediaKinds.Model, "image/png", false)]
    public void Kinds_match_attachment_content_types(string kind, string contentType, bool expected) =>
        Assert.Equal(expected, ChatVirtualMediaKinds.Matches(kind, contentType));
}
