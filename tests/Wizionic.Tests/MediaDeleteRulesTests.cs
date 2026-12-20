using App.Core.Storage;

namespace Wizionic.Tests;

public class MediaDeleteRulesTests
{
    [Fact]
    public void Physical_links_match_only_the_same_album_and_image()
    {
        var link = new ProjectMediaLink("album-1", "image-1", "clip.mp4", "video/mp4");

        Assert.True(MediaDeleteRules.MatchesProjectLink(false, "album-1", "image-1", link));
        Assert.False(MediaDeleteRules.MatchesProjectLink(false, "album-2", "image-1", link));
        Assert.False(MediaDeleteRules.MatchesProjectLink(false, "album-1", "image-2", link));
    }

    [Fact]
    public void Chat_backed_links_match_by_image_id_across_albums()
    {
        var link = new ProjectMediaLink("album-1", "chat|convo|item|0", "picture.png", "image/png");

        Assert.True(MediaDeleteRules.MatchesProjectLink(true, null, "chat|convo|item|0", link));
        Assert.True(MediaDeleteRules.MatchesProjectLink(true, "other", "CHAT|convo|item|0", link));
        Assert.False(MediaDeleteRules.MatchesProjectLink(true, "album-1", "image-1", link));
    }

    [Fact]
    public void Counts_each_project_once_even_when_it_has_several_links()
    {
        var ids = new[]
        {
            "proj:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa:m:11111111111111111111111111111111",
            "proj:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa:m:22222222222222222222222222222222",
            "proj:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb:m:33333333333333333333333333333333"
        };

        Assert.Equal(2, MediaDeleteRules.CountProjects(ids));
        Assert.Equal(
            new[]
            {
                "proj:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                "proj:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
            },
            MediaDeleteRules.ProjectsForLinks(ids));
    }

    [Fact]
    public void Confirmation_warns_about_linked_projects_and_uses_the_right_source()
    {
        Assert.Equal("Delete file", MediaDeleteRules.ConfirmTitle(false));
        Assert.Equal("Delete from chat", MediaDeleteRules.ConfirmTitle(true));

        Assert.Equal(
            "Delete “clip.mp4” from Creations? It will also be removed from any project that links to it.",
            MediaDeleteRules.ConfirmationMessage("clip.mp4", false, false));
        Assert.Equal(
            "Remove “picture.png” from its chat message? It will disappear from My Media. It will also be removed from any project that links to it.",
            MediaDeleteRules.ConfirmationMessage("picture.png", true, true));
        Assert.Equal(
            "Remove “voice.wav” from its chat message? It will disappear from Creations. It will also be removed from any project that links to it.",
            MediaDeleteRules.ConfirmationMessage("voice.wav", true, false));
    }

    [Fact]
    public void Result_message_reports_removed_projects()
    {
        Assert.Equal(
            "Deleted “clip.mp4” from Creations. Removed it from 1 project.",
            MediaDeleteRules.DeletedMessage("clip.mp4", false, false, 1));
        Assert.Equal(
            "Removed “voice.wav” from its chat message. Removed it from 3 projects.",
            MediaDeleteRules.DeletedMessage("voice.wav", true, false, 3));
    }
}
