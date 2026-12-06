using App.Core.Storage;

namespace App.Core.Lemonade;

/// <summary>
/// Guards against treating a custom chat GGUF as a video model. Lemonade video
/// models are modality-only; a model with a chat label or the llamacpp recipe
/// must not appear in the Video slot or the video tool.
/// </summary>
public static class LemonadeVideoModelKind
{
    public static bool IsVideoModel(LemonadeModelSettings model)
    {
        if (!model.IsVideo)
            return false;

        if (model.SupportsChat == true)
            return false;

        if (model.Labels.Any(l => l.Equals("chat", StringComparison.OrdinalIgnoreCase)))
            return false;

        return !(model.Recipe ?? "").Contains("llamacpp", StringComparison.OrdinalIgnoreCase);
    }
}
