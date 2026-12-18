using App.Core.Chat;

namespace Wizionic.Tests;

public class ChatComposerHubTests
{
    private static readonly ChatComposerCapabilities RichProfile = new(
        Tools: true,
        Vision: true,
        ImageGenerate: true,
        ImageEdit: true,
        Model3D: true,
        Video: true,
        Audio: true,
        Tts: true,
        Stt: true,
        Omni: false);

    [Fact]
    public void Hub_lists_profile_modalities_in_the_tooltip_and_chips()
    {
        var state = ChatComposerHub.Build(RichProfile, hasPendingImage: false,
            canGenerateImage: true, canEditImage: true, has3DModel: true,
            hasVideoModel: true, hasImageToVideoModel: true);

        Assert.Contains("Tools", state.Modalities);
        Assert.Contains("Vision", state.Modalities);
        Assert.Contains("Image generation", state.Modalities);
        Assert.Contains("Image edit", state.Modalities);
        Assert.Contains("3D", state.Modalities);
        Assert.Contains("Video", state.Modalities);
        Assert.Contains("Music & SFX", state.Modalities);
        Assert.Contains("Voiceover (TTS)", state.Modalities);
        Assert.Contains("Speech-to-text", state.Modalities);
        Assert.Contains("Profile supports:", state.SummaryTitle);
        Assert.Contains("Image edit", state.SummaryTitle);
    }

    [Fact]
    public void Empty_composer_opens_generate_image_and_text_to_video_and_disables_3d()
    {
        var state = ChatComposerHub.Build(RichProfile, hasPendingImage: false,
            canGenerateImage: true, canEditImage: true, has3DModel: true,
            hasVideoModel: true, hasImageToVideoModel: true);

        var image = state.Actions.Single(a => a.Id == "image");
        var video = state.Actions.Single(a => a.Id == "video");
        var threeD = state.Actions.Single(a => a.Id == "3d");

        Assert.True(image.Enabled);
        Assert.Equal(ChatComposerHub.ModeGenerateImage, image.Mode);
        Assert.True(video.Enabled);
        Assert.Equal(ChatComposerHub.ModeTextToVideo, video.Mode);
        Assert.False(threeD.Enabled);
        Assert.Equal(ChatComposerHub.ModeImageTo3D, threeD.Mode);
        Assert.Contains("Attach an image", threeD.Title);
    }

    [Fact]
    public void Pending_image_switches_the_source_image_dialogs()
    {
        var state = ChatComposerHub.Build(RichProfile, hasPendingImage: true,
            canGenerateImage: true, canEditImage: true, has3DModel: true,
            hasVideoModel: true, hasImageToVideoModel: true);

        var image = state.Actions.Single(a => a.Id == "image");
        var video = state.Actions.Single(a => a.Id == "video");
        var threeD = state.Actions.Single(a => a.Id == "3d");

        Assert.True(image.Enabled);
        Assert.Equal(ChatComposerHub.ModeEditImage, image.Mode);
        Assert.True(video.Enabled);
        Assert.Equal(ChatComposerHub.ModeImageToVideo, video.Mode);
        Assert.True(threeD.Enabled);
        Assert.Equal(ChatComposerHub.ModeImageTo3D, threeD.Mode);
    }

    [Fact]
    public void Audio_and_text_to_speech_actions_follow_profile_capabilities()
    {
        var state = ChatComposerHub.Build(RichProfile, hasPendingImage: false,
            canGenerateImage: true, canEditImage: true, has3DModel: true,
            hasVideoModel: true, hasImageToVideoModel: true);

        var tts = state.Actions.Single(a => a.Id == "tts");
        var music = state.Actions.Single(a => a.Id == "music");
        var sfx = state.Actions.Single(a => a.Id == "sfx");
        Assert.True(tts.Enabled);
        Assert.Equal(ChatComposerHub.ModeTextToSpeech, tts.Mode);
        Assert.True(music.Enabled);
        Assert.Equal(ChatComposerHub.ModeGenerateMusic, music.Mode);
        Assert.True(sfx.Enabled);
        Assert.Equal(ChatComposerHub.ModeGenerateSfx, sfx.Mode);

        var none = ChatComposerHub.Build(RichProfile with { Tts = false, Audio = false },
            hasPendingImage: false,
            canGenerateImage: true, canEditImage: true, has3DModel: true,
            hasVideoModel: true, hasImageToVideoModel: true);
        Assert.False(none.Actions.Single(a => a.Id == "tts").Enabled);
        Assert.Contains("No text-to-speech model", none.Actions.Single(a => a.Id == "tts").Title);
        Assert.False(none.Actions.Single(a => a.Id == "music").Enabled);
        Assert.False(none.Actions.Single(a => a.Id == "sfx").Enabled);
        Assert.Contains("No Lemonade audio-generation model", none.Actions.Single(a => a.Id == "music").Title);
    }

    [Fact]
    public void Missing_models_disable_the_dependent_actions_with_explanations()
    {
        var state = ChatComposerHub.Build(new ChatComposerCapabilities(
                Tools: true, Vision: false, ImageGenerate: true, ImageEdit: false,
                Model3D: false, Video: false, Audio: false, Tts: false, Stt: false, Omni: false),
            hasPendingImage: true,
            canGenerateImage: true, canEditImage: false, has3DModel: false,
            hasVideoModel: false, hasImageToVideoModel: false);

        Assert.All(state.Actions, action => Assert.False(action.Enabled));
        Assert.Contains("No image-edit model", state.Actions[0].Title);
        Assert.Contains("No image-to-video model", state.Actions[1].Title);
        Assert.Contains("No Lemonade 3D model", state.Actions[2].Title);
        Assert.Contains("No text-to-speech model", state.Actions[3].Title);
        Assert.Contains("No Lemonade audio-generation model", state.Actions[4].Title);
        Assert.Contains("No Lemonade audio-generation model", state.Actions[5].Title);
    }

    [Fact]
    public void Omni_profile_reports_server_tools_instead_of_client_tools()
    {
        var state = ChatComposerHub.Build(RichProfile with { Omni = true }, hasPendingImage: false,
            canGenerateImage: false, canEditImage: false, has3DModel: false,
            hasVideoModel: false, hasImageToVideoModel: false);

        Assert.Contains("Omni server tools", state.Modalities);
        Assert.DoesNotContain("Tools", state.Modalities);
    }
}
