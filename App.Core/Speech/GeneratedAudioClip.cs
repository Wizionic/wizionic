namespace App.Core.Speech;

/// <summary>Kinds of direct-generated audio appended to chat by the composer dialogs.</summary>
public static class GeneratedAudioClipKinds
{
    public const string Speech = "speech";
    public const string Music = "music";
    public const string Sfx = "sfx";
}

/// <summary>
/// Finished audio clip from a direct chat dialog (text-to-speech, music, or sound effect).
/// The host appends it to the chat as a virtual Creations → Audio attachment.
/// </summary>
public sealed record GeneratedAudioClip(
    byte[] Bytes,
    string ContentType,
    string FileName,
    string Kind,
    string? Prompt = null,
    string? Model = null,
    string? Provider = null,
    string? Voice = null,
    double DurationSeconds = 0);
