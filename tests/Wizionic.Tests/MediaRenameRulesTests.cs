using App.Core.Storage;

namespace Wizionic.Tests;

public class MediaRenameRulesTests
{
    [Fact]
    public void Trims_the_new_name()
    {
        Assert.Equal("Morning narration.wav", MediaRenameRules.Normalize("  Morning narration.wav  ", "voice.wav"));
    }

    [Fact]
    public void Keeps_the_original_extension_when_omitted()
    {
        Assert.Equal("Morning narration.wav", MediaRenameRules.Normalize("Morning narration", "voiceover.wav"));
        Assert.Equal("Scene one.mp4", MediaRenameRules.Normalize("Scene one", "lemonade-video.mp4"));
    }

    [Fact]
    public void Keeps_an_explicit_extension()
    {
        Assert.Equal("Morning narration.mp3", MediaRenameRules.Normalize("Morning narration.mp3", "voiceover.wav"));
        Assert.Equal("Model.glb", MediaRenameRules.Normalize("Model.glb", "lemonade-3d.glb"));
    }

    [Fact]
    public void Empty_names_are_rejected()
    {
        Assert.Null(MediaRenameRules.Normalize("", "voice.wav"));
        Assert.Null(MediaRenameRules.Normalize("   ", "voice.wav"));
        Assert.Null(MediaRenameRules.Normalize(null, "voice.wav"));
    }

    [Fact]
    public void Long_names_keep_the_extension_under_the_limit()
    {
        var longName = new string('a', 300);
        var result = MediaRenameRules.Normalize(longName, "voice.wav");

        Assert.NotNull(result);
        Assert.EndsWith(".wav", result);
        Assert.Equal(MediaRenameRules.MaxLength, result!.Length);
    }

    [Fact]
    public void Album_image_fingerprint_changes_when_only_the_name_changes()
    {
        var first = new GalleryImage(
            "image-1", "first.wav", "audio/wav", "AQID", 3);
        var second = first with { Name = "renamed.wav" };

        Assert.NotEqual(
            SyncFingerprint.ForAlbumImage("album-1", first),
            SyncFingerprint.ForAlbumImage("album-1", second));
    }
}
