namespace App.Core.Storage;

/// <summary>
/// Per-model Lemonade settings persisted in local storage (browser or SQLite).
/// Labels/recipe come from Lemonade <c>GET /v1/models</c> and drive modality UI.
/// Capabilities live on the model; model profiles only override which model is used
/// for a role.
/// </summary>
public sealed class LemonadeModelSettings
{
    public string Name { get; set; } = "";
    public string Label { get; set; } = "";

    /// <summary>
    /// Explicit chat capability. <c>null</c> means "infer from the old modality flags"
    /// for data saved before capabilities were stored per model.
    /// </summary>
    public bool? SupportsChat { get; set; }

    public bool SupportsTools { get; set; } = true;
    public bool SupportsVision { get; set; }
    public int ContextSize { get; set; }

    /// <summary>Canonical models.dev id when the Lemonade model was matched.</summary>
    public string? ModelsDevId { get; set; }
    public int MaxOutputTokens { get; set; }
    public bool SupportsReasoning { get; set; }
    public string? KnowledgeCutoff { get; set; }
    public string? ReleaseDate { get; set; }

    /// <summary>Deployment: text-to-image generation.</summary>
    public bool IsImage { get; set; }

    /// <summary>Deployment: image editing.</summary>
    public bool IsEdit { get; set; }

    /// <summary>Deployment: text-to-speech.</summary>
    public bool IsTts { get; set; }

    /// <summary>Deployment: speech-to-text transcription.</summary>
    public bool IsTranscription { get; set; }

    /// <summary>Deployment: text-to-audio generation (music / sound effects).</summary>
    public bool IsAudioGeneration { get; set; }

    /// <summary>Deployment: image-to-3D mesh generation.</summary>
    public bool Is3D { get; set; }

    /// <summary>Deployment: video generation (asynchronous job).</summary>
    public bool IsVideo { get; set; }

    /// <summary>Lemonade <c>image-to-video</c> capability (start image).</summary>
    public bool SupportsImageToVideo { get; set; }

    /// <summary>Deployment: embeddings (not a chat model).</summary>
    public bool IsEmbeddings { get; set; }

    /// <summary>Deployment: reranking (not a chat model).</summary>
    public bool IsReranking { get; set; }

    /// <summary>Omni collection (<c>recipe: collection.omni</c>) — chat with server-side multimodal tools.</summary>
    public bool IsOmniCollection { get; set; }

    public string? Recipe { get; set; }
    public List<string> Labels { get; set; } = new();
    public double? SizeGb { get; set; }

    /// <summary>From Lemonade <c>image_defaults.steps</c>.</summary>
    public int? DefaultSteps { get; set; }

    /// <summary>From Lemonade <c>image_defaults.cfg_scale</c>.</summary>
    public double? DefaultCfgScale { get; set; }

    /// <summary>From Lemonade <c>image_defaults.width</c>.</summary>
    public int? DefaultWidth { get; set; }

    /// <summary>From Lemonade <c>image_defaults.height</c>.</summary>
    public int? DefaultHeight { get; set; }

    /// <summary>
    /// Concrete endpoint model for this model's image capability. <c>null</c> means
    /// the model itself (standalone image model). Omni collections point at the
    /// image component.
    /// </summary>
    public string? ImageTargetModel { get; set; }

    /// <summary>Concrete endpoint model for this model's image-edit capability.</summary>
    public string? EditTargetModel { get; set; }

    /// <summary>Concrete endpoint model for this model's text-to-speech capability.</summary>
    public string? TtsTargetModel { get; set; }

    /// <summary>Concrete endpoint model for this model's speech-to-text capability.</summary>
    public string? SttTargetModel { get; set; }

    /// <summary>Omni bundle components (empty for ordinary models).</summary>
    public List<LemonadeComponentInfo> Components { get; set; } = new();

    public bool UserOverrideChat { get; set; }
    public bool UserOverrideTools { get; set; }
    public bool UserOverrideVision { get; set; }
    public bool UserOverrideContext { get; set; }

    /// <summary>
    /// True when this model should appear in the chat model picker.
    /// Multi-modal models (Omni) can be chat models and TTS/STT at the same time.
    /// </summary>
    public bool IsChatEligible =>
        SupportsChat ??
        (IsOmniCollection || !(IsImage || IsEdit || IsTts || IsTranscription
            || IsAudioGeneration || Is3D || IsVideo || IsEmbeddings || IsReranking));

    public LemonadeModelSettings Clone() => new()
    {
        Name = Name,
        Label = Label,
        SupportsChat = SupportsChat,
        SupportsTools = SupportsTools,
        SupportsVision = SupportsVision,
        ContextSize = ContextSize,
        ModelsDevId = ModelsDevId,
        MaxOutputTokens = MaxOutputTokens,
        SupportsReasoning = SupportsReasoning,
        KnowledgeCutoff = KnowledgeCutoff,
        ReleaseDate = ReleaseDate,
        IsImage = IsImage,
        IsEdit = IsEdit,
        IsTts = IsTts,
        IsTranscription = IsTranscription,
        IsAudioGeneration = IsAudioGeneration,
        Is3D = Is3D,
        IsVideo = IsVideo,
        SupportsImageToVideo = SupportsImageToVideo,
        IsEmbeddings = IsEmbeddings,
        IsReranking = IsReranking,
        IsOmniCollection = IsOmniCollection,
        Recipe = Recipe,
        Labels = Labels?.ToList() ?? new List<string>(),
        SizeGb = SizeGb,
        DefaultSteps = DefaultSteps,
        DefaultCfgScale = DefaultCfgScale,
        DefaultWidth = DefaultWidth,
        DefaultHeight = DefaultHeight,
        ImageTargetModel = ImageTargetModel,
        EditTargetModel = EditTargetModel,
        TtsTargetModel = TtsTargetModel,
        SttTargetModel = SttTargetModel,
        Components = Components?.Select(c => c.Clone()).ToList() ?? new List<LemonadeComponentInfo>(),
        UserOverrideChat = UserOverrideChat,
        UserOverrideTools = UserOverrideTools,
        UserOverrideVision = UserOverrideVision,
        UserOverrideContext = UserOverrideContext
    };
}

/// <summary>
/// Lemonade server configuration stored only on the client (browser / MAUI).
/// Independent of <see cref="OllamaConfig"/>.
/// </summary>
public record LemonadeConfig(
    string BaseUrl = "http://localhost:13305",
    string? ApiKey = null,
    List<string>? Models = null,
    Dictionary<string, LemonadeModelSettings>? ModelSettings = null,
    string? DefaultImageModel = null,
    string? DefaultEditModel = null,
    string? DefaultTtsModel = null,
    string? DefaultSttModel = null,
    string? DefaultVoice = null);
