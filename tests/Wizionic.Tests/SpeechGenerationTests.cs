using App.Core.Skills;
using App.Core.Speech;
using App.Core.Tools;
using App.Shared.Services.Tools;

namespace Wizionic.Tests;

public class SpeechGenerationTests
{
    [Theory]
    [InlineData("Can you use a professional sounding woman's voice and generate an audio file that says \"Hello from Wizionic\"")]
    [InlineData("Can you use a woman's voice and generate an audio file that says \"This demo covers image generation, 3D generation, video generation, and music generation.\"")]
    [InlineData("Generate a voiceover for the intro using af_sky")]
    [InlineData("Use text to speech to read this script into an mp3")]
    [InlineData("Create a narration clip for my video")]
    [InlineData("TTS this paragraph")]
    public void Voiceover_requests_route_to_speech(string message)
    {
        Assert.True(ContextualRequestRouter.MessageSuggestsSpeechTools(message));
        Assert.False(ContextualRequestRouter.MessageSuggestsAudioTools(message));
    }

    [Theory]
    [InlineData("make a 30-second synthwave theme")]
    [InlineData("generate a sound effect of glass shattering")]
    [InlineData("play music on the kitchen speaker")]
    [InlineData("turn on the kitchen light")]
    [InlineData("generate an image of a singer")]
    public void Music_sfx_and_other_requests_are_not_speech(string message) =>
        Assert.False(ContextualRequestRouter.MessageSuggestsSpeechTools(message));

    [Fact]
    public void Music_still_routes_to_audio_generation()
    {
        Assert.True(ContextualRequestRouter.MessageSuggestsAudioTools("make a synthwave song"));
        Assert.True(ContextualRequestRouter.MessageSuggestsAudioTools("generate a sound effect of glass shattering"));
    }

    [Theory]
    [InlineData("audio/wav", "audio/wav", "wav")]
    [InlineData("audio/x-wav; charset=binary", "audio/wav", "wav")]
    [InlineData("audio/mpeg", "audio/mpeg", "mp3")]
    [InlineData("audio/mp3", "audio/mpeg", "mp3")]
    [InlineData("audio/ogg", "audio/ogg", "ogg")]
    [InlineData("audio/mp4", "audio/mp4", "m4a")]
    public void Audio_content_type_and_extension_are_normalized(string raw, string expectedType, string expectedExt)
    {
        Assert.Equal(expectedType, AudioFileFormats.NormalizeContentType(raw, "mp3"));
        Assert.Equal(expectedExt, AudioFileFormats.ExtensionForContentType(raw, "mp3"));
    }

    [Fact]
    public void Audio_format_falls_back_when_header_is_missing()
    {
        Assert.Equal("audio/wav", AudioFileFormats.NormalizeContentType(null, "wav"));
        Assert.Equal("wav", AudioFileFormats.ExtensionForContentType(null, "wav"));
        Assert.Equal("audio/mpeg", AudioFileFormats.NormalizeContentType("application/octet-stream", "mp3"));
    }

    [Fact]
    public void Voiceover_file_name_is_safe_and_matches_format()
    {
        var when = new DateTime(2026, 12, 16, 16, 21, 0, DateTimeKind.Utc);

        Assert.Equal(
            "voiceover-af_sky-kokoro-v1-20261216-162100.wav",
            AudioFileFormats.BuildVoiceoverFileName("af_sky", "kokoro-v1", "audio/wav", when));
        Assert.Equal(
            "voiceover-eve-tts-20261216-162100.mp3",
            AudioFileFormats.BuildVoiceoverFileName("eve", null, "audio/mpeg", when));
        Assert.Equal(
            "voiceover-default-tts-20261216-162100.wav",
            AudioFileFormats.BuildVoiceoverFileName("...", null, null, when));
        Assert.Equal(
            "voiceover-bad-voice-tts-20261216-162100.mp3",
            AudioFileFormats.BuildVoiceoverFileName("../bad voice", null, "audio/mpeg", when));
    }

    [Fact]
    public void OpenAi_voice_catalog_matches_the_selected_model()
    {
        var mini = SpeechVoiceCatalog.ForCloud("gpt-4o-mini-tts", null, null);
        Assert.True(mini.UsesFixedList);
        Assert.Equal("alloy", mini.DefaultVoice);
        Assert.Contains(mini.Voices, v => v.Id == "coral");
        Assert.Contains(mini.Voices, v => v.Id == "marin");
        Assert.Contains(mini.Voices, v => v.Id == "cedar");

        var legacy = SpeechVoiceCatalog.ForCloud("tts-1-hd", null, null);
        Assert.Contains(legacy.Voices, v => v.Id == "shimmer");
        Assert.DoesNotContain(legacy.Voices, v => v.Id == "ballad");
        Assert.DoesNotContain(legacy.Voices, v => v.Id == "marin");
    }

    [Fact]
    public void Cloud_voice_catalog_merges_discovered_voices_and_unknown_models_allow_custom()
    {
        var merged = SpeechVoiceCatalog.ForCloud(
            "gpt-4o-mini-tts",
            "eve",
            new[] { ("eve", "Eve"), ("custom_clone", "My voice") });
        Assert.Equal("eve", merged.DefaultVoice);
        Assert.Equal("eve", merged.Voices[0].Id);
        Assert.Equal("Provider voices", merged.Voices[0].Group);
        Assert.Contains(merged.Voices, v => v.Id == "custom_clone");
        Assert.Contains(merged.Voices, v => v.Id == "coral");

        var unknown = SpeechVoiceCatalog.ForCloud("mystery-tts", null, null);
        Assert.False(unknown.UsesFixedList);
        Assert.Empty(unknown.Voices);
        Assert.Null(unknown.DefaultVoice);
        Assert.False(string.IsNullOrWhiteSpace(unknown.Hint));
    }

    [Fact]
    public void Kokoro_catalog_has_native_voices_and_other_lemonade_models_stay_free_text()
    {
        var kokoro = SpeechVoiceCatalog.ForLemonade("kokoro-v1", "af_sky");
        Assert.True(kokoro.UsesFixedList);
        Assert.Equal("af_sky", kokoro.DefaultVoice);
        Assert.Contains(kokoro.Voices, v => v.Id == "af_sky");
        Assert.Contains(kokoro.Voices, v => v.Id == "bf_emma");
        Assert.Contains(kokoro.Voices, v => v.Id == "shimmer");

        var other = SpeechVoiceCatalog.ForLemonade("OpenMOSS-TTS", null);
        Assert.False(other.UsesFixedList);
        Assert.Empty(other.Voices);
        Assert.Equal("shimmer", other.DefaultVoice);
        Assert.Contains("free-text", other.Hint);
    }

    [Fact]
    public void Voiceover_tool_text_reports_the_real_filename_not_an_artifact_id()
    {
        var text = AudioFileFormats.BuildVoiceoverResultText(
            "Comet · gpt-4o-mini-tts · coral",
            "voiceover-coral-gpt-4o-mini-tts-20261217-010328.wav",
            "Saved to Creations → Audio.");

        Assert.Contains("File name: voiceover-coral-gpt-4o-mini-tts-20261217-010328.wav", text);
        Assert.Contains("Saved to Creations → Audio.", text);
        Assert.DoesNotContain("artifact_id", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("art_", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Speech_tool_tokens_resolve_to_the_speech_module_and_catalog_has_it()
    {
        var resolved = SkillToolResolver.Resolve("Speech text_to_speech lemonade_text_to_speech");

        Assert.Contains("Speech", resolved.Modules);
        Assert.DoesNotContain("Lemonade", resolved.Modules);
        Assert.Equal("Speech", BuiltinToolCatalog.Find(BuiltinToolCatalog.Speech)?.Module);
        Assert.Contains("text_to_speech", BuiltinToolCatalog.ForModule("Speech").SelectMany(d => d.Functions));
    }
}
