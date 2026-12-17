namespace App.Core.Speech;

/// <summary>One selectable voice in a profile's Voice picker.</summary>
public sealed record SpeechVoiceOption(string Id, string Label, string Group = "");

/// <summary>
/// Voice choices for a TTS provider/model, plus the voice that will actually be used
/// when the profile's Voice field is left empty.
/// </summary>
public sealed record SpeechVoiceCatalogResult(
    IReadOnlyList<SpeechVoiceOption> Voices,
    string? DefaultVoice,
    bool UsesFixedList,
    string? Hint);

/// <summary>
/// Curated voice lists for providers that do not expose a standard voice-list API
/// (Lemonade Kokoro and OpenAI-compatible speech models), merged with voices discovered
/// from a cloud provider's <c>/tts/voices</c> endpoint.
/// </summary>
public static class SpeechVoiceCatalog
{
    public const string OpenAiDefaultVoice = "alloy";
    public const string KokoroDefaultVoice = "shimmer";

    private static readonly SpeechVoiceOption[] OpenAiLegacyVoices =
    [
        new("alloy", "alloy — neutral, balanced", "OpenAI voices"),
        new("ash", "ash — soft, conversational", "OpenAI voices"),
        new("coral", "coral — warm, friendly", "OpenAI voices"),
        new("echo", "echo — clear, steady", "OpenAI voices"),
        new("fable", "fable — expressive storyteller", "OpenAI voices"),
        new("onyx", "onyx — deep, authoritative", "OpenAI voices"),
        new("nova", "nova — bright, energetic", "OpenAI voices"),
        new("sage", "sage — measured, thoughtful", "OpenAI voices"),
        new("shimmer", "shimmer — light, gentle", "OpenAI voices")
    ];

    private static readonly SpeechVoiceOption[] OpenAiNewerVoices =
    [
        new("ballad", "ballad — smooth, melodic", "OpenAI voices"),
        new("verse", "verse — lively, expressive", "OpenAI voices"),
        new("marin", "marin — natural, polished (recommended)", "OpenAI voices"),
        new("cedar", "cedar — grounded, warm (recommended)", "OpenAI voices")
    ];

    private static readonly SpeechVoiceOption[] KokoroVoices =
    [
        new("af_alloy", "af_alloy — American female · Alloy", "American female"),
        new("af_aoede", "af_aoede — American female · Aoede", "American female"),
        new("af_bella", "af_bella — American female · Bella", "American female"),
        new("af_jessica", "af_jessica — American female · Jessica", "American female"),
        new("af_kore", "af_kore — American female · Kore", "American female"),
        new("af_nicole", "af_nicole — American female · Nicole", "American female"),
        new("af_nova", "af_nova — American female · Nova", "American female"),
        new("af_river", "af_river — American female · River", "American female"),
        new("af_sarah", "af_sarah — American female · Sarah", "American female"),
        new("af_sky", "af_sky — American female · Sky", "American female"),
        new("am_adam", "am_adam — American male · Adam", "American male"),
        new("am_echo", "am_echo — American male · Echo", "American male"),
        new("am_eric", "am_eric — American male · Eric", "American male"),
        new("am_fenrir", "am_fenrir — American male · Fenrir", "American male"),
        new("am_liam", "am_liam — American male · Liam", "American male"),
        new("am_michael", "am_michael — American male · Michael", "American male"),
        new("am_onyx", "am_onyx — American male · Onyx", "American male"),
        new("am_puck", "am_puck — American male · Puck", "American male"),
        new("bf_alice", "bf_alice — British female · Alice", "British female"),
        new("bf_emma", "bf_emma — British female · Emma", "British female"),
        new("bf_isabella", "bf_isabella — British female · Isabella", "British female"),
        new("bf_lily", "bf_lily — British female · Lily", "British female"),
        new("bm_daniel", "bm_daniel — British male · Daniel", "British male"),
        new("bm_fable", "bm_fable — British male · Fable", "British male"),
        new("bm_george", "bm_george — British male · George", "British male"),
        new("bm_lewis", "bm_lewis — British male · Lewis", "British male"),
        new("alloy", "alloy — OpenAI alias", "OpenAI-style aliases"),
        new("ash", "ash — OpenAI alias", "OpenAI-style aliases"),
        new("coral", "coral — OpenAI alias", "OpenAI-style aliases"),
        new("echo", "echo — OpenAI alias", "OpenAI-style aliases"),
        new("fable", "fable — OpenAI alias", "OpenAI-style aliases"),
        new("onyx", "onyx — OpenAI alias", "OpenAI-style aliases"),
        new("nova", "nova — OpenAI alias", "OpenAI-style aliases"),
        new("sage", "sage — OpenAI alias", "OpenAI-style aliases"),
        new("shimmer", "shimmer — OpenAI alias", "OpenAI-style aliases")
    ];

    public static bool IsKokoroModel(string? modelName) =>
        !string.IsNullOrWhiteSpace(modelName)
        && modelName.Contains("kokoro", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True for OpenAI speech model families whose built-in voice set is known
    /// (<c>gpt-4o-mini-tts</c> and snapshots, <c>tts-1</c> / <c>tts-1-hd</c>).
    /// </summary>
    public static bool IsOpenAiSpeechModel(string? modelName)
    {
        var tail = ModelTail(modelName);
        return tail == "gpt-4o-mini-tts"
               || tail.StartsWith("gpt-4o-mini-tts-", StringComparison.Ordinal)
               || tail == "tts-1"
               || tail.StartsWith("tts-1-", StringComparison.Ordinal);
    }

    public static bool SupportsNewerOpenAiVoices(string? modelName)
    {
        var tail = ModelTail(modelName);
        return tail == "gpt-4o-mini-tts"
               || tail.StartsWith("gpt-4o-mini-tts-", StringComparison.Ordinal);
    }

    public static IReadOnlyList<SpeechVoiceOption> OpenAiVoices(string? modelName)
    {
        if (!IsOpenAiSpeechModel(modelName))
            return Array.Empty<SpeechVoiceOption>();
        if (!SupportsNewerOpenAiVoices(modelName))
            return OpenAiLegacyVoices;
        return OpenAiLegacyVoices.Concat(OpenAiNewerVoices).ToList();
    }

    /// <summary>
    /// Voice that will be sent when the profile's Voice is empty: the profile voice is
    /// handled by the caller; this resolves provider default, then the known model fallback.
    /// </summary>
    public static string? ResolveCloudVoice(string? selectedVoice, string? providerDefaultVoice, string? modelName)
    {
        if (!string.IsNullOrWhiteSpace(selectedVoice))
            return selectedVoice.Trim();
        if (!string.IsNullOrWhiteSpace(providerDefaultVoice))
            return providerDefaultVoice.Trim();
        return IsOpenAiSpeechModel(modelName) ? OpenAiDefaultVoice : null;
    }

    public static SpeechVoiceCatalogResult ForLemonade(string? modelName, string? configuredDefaultVoice)
    {
        var providerDefault = string.IsNullOrWhiteSpace(configuredDefaultVoice)
            ? KokoroDefaultVoice
            : configuredDefaultVoice.Trim();

        if (IsKokoroModel(modelName))
        {
            return new SpeechVoiceCatalogResult(
                KokoroVoices,
                providerDefault,
                UsesFixedList: true,
                "Kokoro voices accepted by Lemonade. Choose Custom voice for another Kokoro voice ID.");
        }

        return new SpeechVoiceCatalogResult(
            Array.Empty<SpeechVoiceOption>(),
            providerDefault,
            UsesFixedList: false,
            "This Lemonade TTS model accepts a free-text voice or style instruction (for example a voice clone or design prompt), or a custom voice ID.");
    }

    public static SpeechVoiceCatalogResult ForCloud(
        string? modelName,
        string? providerDefaultVoice,
        IEnumerable<(string Id, string Name)>? discoveredVoices)
    {
        var voices = new List<SpeechVoiceOption>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (id, name) in discoveredVoices ?? Enumerable.Empty<(string, string)>())
        {
            if (string.IsNullOrWhiteSpace(id))
                continue;
            var voiceId = id.Trim();
            if (!seen.Add(voiceId))
                continue;
            var display = string.IsNullOrWhiteSpace(name) || name.Trim().Equals(voiceId, StringComparison.OrdinalIgnoreCase)
                ? voiceId
                : $"{name.Trim()} ({voiceId})";
            voices.Add(new SpeechVoiceOption(voiceId, display, "Provider voices"));
        }

        var defaultVoice = ResolveCloudVoice(null, providerDefaultVoice, modelName);
        var isOpenAi = IsOpenAiSpeechModel(modelName);
        if (isOpenAi)
        {
            foreach (var voice in OpenAiVoices(modelName))
            {
                if (seen.Add(voice.Id))
                    voices.Add(voice);
            }
        }

        if (voices.Count == 0)
        {
            return new SpeechVoiceCatalogResult(
                voices,
                defaultVoice,
                UsesFixedList: false,
                "No published voice list is available for this TTS model. Enter a voice ID your provider accepts, or choose Custom voice.");
        }

        var hint = isOpenAi && voices.Any(v => v.Group == "OpenAI voices")
            ? $"Built-in OpenAI voices for {ModelTail(modelName)}; provider-discovered voices are listed first. Custom voice accepts any ID your provider supports."
            : "Voices reported by this provider. Custom voice accepts any ID your provider supports.";

        return new SpeechVoiceCatalogResult(
            voices,
            defaultVoice,
            UsesFixedList: true,
            hint);
    }

    private static string ModelTail(string? modelName)
    {
        var m = (modelName ?? "").Trim().ToLowerInvariant();
        var slash = m.LastIndexOf('/');
        return slash >= 0 ? m[(slash + 1)..] : m;
    }
}
