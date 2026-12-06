namespace App.Core.Storage;

/// <summary>
/// One component of a Lemonade Omni collection, as reported by <c>GET /v1/models</c>.
/// Used to expose the collection as a multi-modal model while routing each modality
/// to the concrete component endpoint model.
/// </summary>
public sealed class LemonadeComponentInfo
{
    public string Name { get; set; } = "";
    public string? Label { get; set; }
    public string? Recipe { get; set; }
    public List<string> Labels { get; set; } = new();

    public bool SupportsChat { get; set; }
    public bool SupportsVision { get; set; }
    public bool IsImage { get; set; }
    public bool IsEdit { get; set; }
    public bool IsTts { get; set; }
    public bool IsTranscription { get; set; }

    public int? DefaultSteps { get; set; }
    public double? DefaultCfgScale { get; set; }
    public int? DefaultWidth { get; set; }
    public int? DefaultHeight { get; set; }

    public LemonadeComponentInfo Clone() => new()
    {
        Name = Name,
        Label = Label,
        Recipe = Recipe,
        Labels = Labels?.ToList() ?? new List<string>(),
        SupportsChat = SupportsChat,
        SupportsVision = SupportsVision,
        IsImage = IsImage,
        IsEdit = IsEdit,
        IsTts = IsTts,
        IsTranscription = IsTranscription,
        DefaultSteps = DefaultSteps,
        DefaultCfgScale = DefaultCfgScale,
        DefaultWidth = DefaultWidth,
        DefaultHeight = DefaultHeight
    };
}
