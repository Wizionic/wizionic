namespace App.Core.Chat;

/// <summary>Capabilities of the active profile/model shown in the composer hub.</summary>
public sealed record ChatComposerCapabilities(
    bool Tools,
    bool Vision,
    bool ImageGenerate,
    bool ImageEdit,
    bool Model3D,
    bool Video,
    bool Audio,
    bool Tts,
    bool Stt,
    bool Omni);

/// <summary>One reusable dialog action in the composer hub.</summary>
public sealed record ChatComposerDialogAction(
    string Id,
    string Label,
    string Icon,
    string Mode,
    bool Enabled,
    string Title);

public sealed record ChatComposerHubState(
    string SummaryTitle,
    IReadOnlyList<string> Modalities,
    IReadOnlyList<ChatComposerDialogAction> Actions);

/// <summary>
/// Pure state builder for the chat composer's single capabilities/creation menu.
/// Keeps the compact toolbar predictable: one icon lists what the active profile
/// supports (also in its hover title) and offers the reusable generation dialogs.
/// </summary>
public static class ChatComposerHub
{
    public const string ModeEditImage = "edit-image";
    public const string ModeGenerateImage = "generate-image";
    public const string ModeImageToVideo = "image-to-video";
    public const string ModeTextToVideo = "text-to-video";
    public const string ModeImageTo3D = "image-to-3d";
    public const string ModeTextToSpeech = "text-to-speech";
    public const string ModeGenerateMusic = "generate-music";
    public const string ModeGenerateSfx = "generate-sfx";

    public static ChatComposerHubState Build(
        ChatComposerCapabilities capabilities,
        bool hasPendingImage,
        bool canGenerateImage,
        bool canEditImage,
        bool has3DModel,
        bool hasVideoModel,
        bool hasImageToVideoModel)
    {
        var modalities = new List<string>();
        if (capabilities.Omni)
            modalities.Add("Omni server tools");
        else if (capabilities.Tools)
            modalities.Add("Tools");
        if (capabilities.Vision)
            modalities.Add("Vision");
        if (capabilities.ImageGenerate)
            modalities.Add("Image generation");
        if (capabilities.ImageEdit)
            modalities.Add("Image edit");
        if (capabilities.Model3D)
            modalities.Add("3D");
        if (capabilities.Video)
            modalities.Add("Video");
        if (capabilities.Audio)
            modalities.Add("Music & SFX");
        if (capabilities.Tts)
            modalities.Add("Voiceover (TTS)");
        if (capabilities.Stt)
            modalities.Add("Speech-to-text");

        var summary = modalities.Count == 0
            ? "Profile supports: chat"
            : "Profile supports: " + string.Join(" · ", modalities);

        var imageAction = hasPendingImage
            ? new ChatComposerDialogAction(
                "image",
                "Advanced image…",
                "bi-image",
                ModeEditImage,
                canEditImage,
                canEditImage
                    ? "Open the image panel with the attached image as the source"
                    : "No image-edit model is configured for this profile.")
            : new ChatComposerDialogAction(
                "image",
                "Advanced image…",
                "bi-image",
                ModeGenerateImage,
                canGenerateImage,
                canGenerateImage
                    ? "Open the advanced image generation panel"
                    : "No image-generation model is configured for this profile.");

        var videoAction = hasPendingImage
            ? new ChatComposerDialogAction(
                "video",
                "Generate video…",
                "bi-camera-video",
                ModeImageToVideo,
                hasVideoModel && hasImageToVideoModel,
                hasVideoModel && hasImageToVideoModel
                    ? "Generate a video from the attached image"
                    : "No image-to-video model is configured. Add a Lemonade or cloud video model and select it in the profile Video slot.")
            : new ChatComposerDialogAction(
                "video",
                "Generate video…",
                "bi-camera-video",
                ModeTextToVideo,
                hasVideoModel,
                hasVideoModel
                    ? "Generate a video from a text prompt"
                    : "No video model is configured. Add a Lemonade or cloud video model and select it in the profile Video slot.");

        var threeDAction = new ChatComposerDialogAction(
            "3d",
            "Make 3D…",
            "bi-box",
            ModeImageTo3D,
            hasPendingImage && has3DModel,
            !hasPendingImage
                ? "Attach an image to make a 3D model"
                : has3DModel
                    ? "Make a 3D model from the attached image"
                    : "No Lemonade 3D model is installed. Install one on the Lemonade page and refresh models.");

        var ttsAction = new ChatComposerDialogAction(
            "tts",
            "Text to speech…",
            "bi-mic",
            ModeTextToSpeech,
            capabilities.Tts,
            capabilities.Tts
                ? "Generate a voiceover from text using the active profile's voice"
                : "No text-to-speech model is configured for this profile.");

        var musicAction = new ChatComposerDialogAction(
            "music",
            "Generate music…",
            "bi-music-note-beamed",
            ModeGenerateMusic,
            capabilities.Audio,
            capabilities.Audio
                ? "Generate a music track locally with Lemonade"
                : "No Lemonade audio-generation model is installed. Install one on the Lemonade page and refresh models.");

        var sfxAction = new ChatComposerDialogAction(
            "sfx",
            "Generate sound effect…",
            "bi-soundwave",
            ModeGenerateSfx,
            capabilities.Audio,
            capabilities.Audio
                ? "Generate a short sound effect locally with Lemonade"
                : "No Lemonade audio-generation model is installed. Install one on the Lemonade page and refresh models.");

        return new ChatComposerHubState(
            summary,
            modalities,
            [imageAction, videoAction, threeDAction, ttsAction, musicAction, sfxAction]);
    }
}
