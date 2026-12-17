using App.Core.Cloud;
using App.Core.Lemonade;
using App.Core.Speech;
using App.Core.Storage;

namespace App.Shared.Services.Speech;

/// <summary>
/// Single source of truth for speech output: resolves the active model profile's
/// TTS provider/model/voice and synthesizes text through Lemonade or a cloud
/// speech provider. Chat Read Aloud and the text-to-speech tool both use this.
/// </summary>
public sealed class SpeechSynthesisService : ISpeechSynthesisService
{
    private readonly IKeyStore _keys;
    private readonly ILemonadeSpeechService _lemonade;
    private readonly ICloudSpeechService _cloud;

    public SpeechSynthesisService(
        IKeyStore keys,
        ILemonadeSpeechService lemonade,
        ICloudSpeechService cloud)
    {
        _keys = keys ?? throw new ArgumentNullException(nameof(keys));
        _lemonade = lemonade ?? throw new ArgumentNullException(nameof(lemonade));
        _cloud = cloud ?? throw new ArgumentNullException(nameof(cloud));
    }

    public bool IsTtsAvailable =>
        _lemonade.IsTtsAvailable ||
        _keys.CloudProviders.Any(p => _cloud.IsTtsAvailable(p.Id));

    public SpeechSynthesisSelection? ResolveSelection(string? pickerOrCatalogId = null)
    {
        // Keep the resolved picker (including the last selected model) so raw-model fallback
        // works when callers such as the chat tool pass no explicit picker.
        var picker = pickerOrCatalogId is null
            ? _keys.LastSelectedModel
            : pickerOrCatalogId.Trim();
        if (string.IsNullOrWhiteSpace(picker))
            picker = null;

        var profileVoice = ModelProfileId.ResolveVoice(_keys, picker)?.Trim();
        if (string.IsNullOrWhiteSpace(profileVoice))
            profileVoice = null;

        var slot = ModelProfileId.ResolveTtsModelId(_keys, picker);
        if (TryCloudSelection(slot, profileVoice, out var cloud))
            return cloud;
        if (TryLemonadeSelection(slot, profileVoice, out var lemonade))
            return lemonade;

        // A raw model in the picker can still synthesize if it carries the TTS role.
        var chatModel = ModelProfileId.ResolveChatModelId(_keys, picker) ?? picker;
        if (TryCloudSelection(chatModel, profileVoice, out cloud))
            return cloud;
        if (TryLemonadeSelection(chatModel, profileVoice, out lemonade))
            return lemonade;

        return null;
    }

    public async Task<SpeechSynthesisResult> SynthesizeAsync(
        SpeechSynthesisRequest request,
        CancellationToken ct = default)
    {
        if (request is null)
            return SpeechSynthesisResult.Fail("No speech request.");
        if (string.IsNullOrWhiteSpace(request.Input))
            return SpeechSynthesisResult.Fail("No text to speak.");

        var selection = request.Selection ?? ResolveSelection(request.PickerOrCatalogId);
        if (selection is null)
        {
            return SpeechSynthesisResult.Fail(
                "No text-to-speech model is selected. Pick a Text-to-speech provider under Model profiles " +
                "(or install a Lemonade TTS model), then try again.");
        }

        var format = string.IsNullOrWhiteSpace(request.ResponseFormat)
            ? "mp3"
            : request.ResponseFormat.Trim().ToLowerInvariant();
        var speed = request.Speed <= 0 ? 1.0 : request.Speed;

        if (string.Equals(selection.Provider, SpeechProviderKinds.Cloud, StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(selection.CloudProviderId))
                return SpeechSynthesisResult.Fail("The selected cloud text-to-speech provider is not configured.");

            var cloud = await _cloud.SpeakAsync(new CloudSpeechRequest(
                ProviderId: selection.CloudProviderId,
                Input: request.Input.Trim(),
                Model: selection.Model,
                Voice: selection.Voice,
                Speed: speed,
                ResponseFormat: format), ct);
            if (!cloud.Success || cloud.AudioBytes is not { Length: > 0 })
                return SpeechSynthesisResult.Fail(cloud.Error ?? "Text-to-speech failed.");

            return new SpeechSynthesisResult(
                true,
                AudioBytes: cloud.AudioBytes,
                ContentType: AudioFileFormats.NormalizeContentType(cloud.ContentType, format),
                Provider: selection.Provider,
                Model: cloud.Model ?? selection.Model,
                Voice: selection.Voice);
        }

        var local = await _lemonade.SpeakAsync(new LemonadeSpeechRequest(
            Input: request.Input.Trim(),
            Model: selection.Model,
            Voice: selection.Voice,
            Speed: speed,
            ResponseFormat: format), ct);
        if (!local.Success || local.AudioBytes is not { Length: > 0 })
            return SpeechSynthesisResult.Fail(local.Error ?? "Text-to-speech failed.");

        return new SpeechSynthesisResult(
            true,
            AudioBytes: local.AudioBytes,
            ContentType: AudioFileFormats.NormalizeContentType(local.ContentType, format),
            Provider: selection.Provider,
            Model: local.Model ?? selection.Model,
            Voice: selection.Voice);
    }

    private bool TryCloudSelection(
        string? slot,
        string? profileVoice,
        out SpeechSynthesisSelection selection)
    {
        selection = null!;
        if (!ModelProfileId.TryCloudProvider(slot, out var providerId, out var modelName))
            return false;
        if (!_cloud.IsTtsAvailable(providerId, modelName))
            return false;

        var model = string.IsNullOrWhiteSpace(modelName)
            ? _cloud.DefaultTtsModel(providerId)
            : modelName;
        var provider = _keys.GetCloudProvider(providerId);

        // Provider-level OpenAI-compatible speech slots may omit an explicit model and
        // let the endpoint use its OpenAI speech default. Resolve that same fallback voice.
        var effectiveModel = model;
        if (string.IsNullOrWhiteSpace(effectiveModel)
            && provider?.HasOpenAiAudio == true
            && provider.HasXaiTts != true)
            effectiveModel = "gpt-4o-mini-tts";

        var voice = SpeechVoiceCatalog.ResolveCloudVoice(
            profileVoice,
            _cloud.DefaultVoice(providerId),
            effectiveModel);
        var providerName = provider?.DisplayName;
        if (string.IsNullOrWhiteSpace(providerName))
            providerName = providerId;

        selection = new SpeechSynthesisSelection(
            SpeechProviderKinds.Cloud,
            providerId,
            model,
            voice,
            $"{providerName} · {model ?? "TTS"} · {voice ?? "provider default voice"}");
        return true;
    }

    private bool TryLemonadeSelection(
        string? slot,
        string? profileVoice,
        out SpeechSynthesisSelection selection)
    {
        selection = null!;
        if (!ModelProfileId.IsLemonadeCatalog(slot) || !LemonadeSupportsTts(slot))
            return false;

        var parts = slot!.Split('/', 2);
        var model = parts.Length == 2 ? parts[1].Trim() : null;
        if (string.IsNullOrWhiteSpace(model))
            model = _lemonade.DefaultTtsModel;
        if (string.IsNullOrWhiteSpace(model))
            return false;

        var voice = profileVoice ?? _lemonade.DefaultVoice ?? SpeechVoiceCatalog.KokoroDefaultVoice;
        selection = new SpeechSynthesisSelection(
            SpeechProviderKinds.Lemonade,
            null,
            model,
            voice,
            $"Lemonade · {model} · {voice ?? "provider default voice"}");
        return true;
    }

    private bool LemonadeSupportsTts(string? catalogId) =>
        ModelProfileId.IsLemonadeCatalog(catalogId)
        && _keys.GetLemonadeModelSettings(catalogId!.Split('/', 2)[1])?.IsTts == true;
}
