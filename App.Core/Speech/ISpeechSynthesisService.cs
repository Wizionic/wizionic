namespace App.Core.Speech;

/// <summary>
/// Resolves the active model profile's TTS provider/model/voice and synthesizes
/// speech through Lemonade or a configured cloud provider. Shared by Read Aloud
/// and the <c>text_to_speech</c> chat tool so both use the same voice.
/// </summary>
public interface ISpeechSynthesisService
{
    /// <summary>True when Lemonade or any configured cloud provider can synthesize speech.</summary>
    bool IsTtsAvailable { get; }

    /// <summary>
    /// Resolve the TTS selection for the given picker/catalog model id. Pass null to
    /// use the user's last selected chat model/profile.
    /// </summary>
    SpeechSynthesisSelection? ResolveSelection(string? pickerOrCatalogId = null);

    Task<SpeechSynthesisResult> SynthesizeAsync(
        SpeechSynthesisRequest request,
        CancellationToken ct = default);
}

public static class SpeechProviderKinds
{
    public const string Lemonade = "Lemonade";
    public const string Cloud = "Cloud";
}

public sealed record SpeechSynthesisSelection(
    string Provider,
    string? CloudProviderId,
    string? Model,
    string? Voice,
    string Label);

public sealed record SpeechSynthesisRequest(
    string Input,
    string? PickerOrCatalogId = null,
    SpeechSynthesisSelection? Selection = null,
    double Speed = 1.0,
    string ResponseFormat = "mp3");

public sealed record SpeechSynthesisResult(
    bool Success,
    byte[]? AudioBytes = null,
    string? ContentType = null,
    string? Provider = null,
    string? Model = null,
    string? Voice = null,
    string? Error = null)
{
    public static SpeechSynthesisResult Fail(string error) => new(false, Error: error);

    public string? ToBase64() =>
        AudioBytes is { Length: > 0 } ? Convert.ToBase64String(AudioBytes) : null;
}
