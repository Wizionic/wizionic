using App.Core.Cloud;
using App.Core.Storage;
using App.Core.Tools;

namespace App.Core.Lemonade;

/// <summary>
/// After a Lemonade catalog refresh, fill blank Lemonade profile slots and routing
/// so Chat / mic / Speak / Imagine work without a trip to Settings.
/// </summary>
public static class LemonadeWorkspaceSync
{
    public const string ProfileId = "lemonade";

    public static ModelProfile FillProfile(ModelProfile? existing, IReadOnlyList<LemonadeModelSettings> models)
    {
        var p = existing?.Clone() ?? new ModelProfile();
        if (string.IsNullOrWhiteSpace(p.Id))
            p.Id = ProfileId;
        if (string.IsNullOrWhiteSpace(p.Name))
            p.Name = "Lemonade";

        p.ChatModelId = Keep(p.ChatModelId) ?? Qualify(PickChat(models));
        p.RoutingModelId = Keep(p.RoutingModelId) ?? PickRouting(models);
        p.ImageModelId = Keep(p.ImageModelId) ?? Qualify(Pick(models, m => m.IsImage));
        p.EditModelId = Keep(p.EditModelId) ?? Qualify(Pick(models, m => m.IsEdit));
        p.Model3DId = KeepValid(p.Model3DId, models, m => m.Is3D)
                      ?? Qualify(Pick(models, m => m.Is3D));
        p.MusicModelId = KeepValid(p.MusicModelId, models,
                             m => m.IsAudioGeneration && LemonadeAudioModelKind.IsMusic(m))
                         ?? Qualify(Pick(models, m => m.IsAudioGeneration && LemonadeAudioModelKind.IsMusic(m)));
        p.SfxModelId = KeepValid(p.SfxModelId, models,
                             m => m.IsAudioGeneration && LemonadeAudioModelKind.IsSfx(m))
                         ?? Qualify(Pick(models, m => m.IsAudioGeneration && LemonadeAudioModelKind.IsSfx(m)));
        p.VideoModelId = KeepCloudOrValid(p.VideoModelId, models, LemonadeVideoModelKind.IsVideoModel)
                         ?? Qualify(Pick(models, m => LemonadeVideoModelKind.IsVideoModel(m)));
        p.TtsModelId = Keep(p.TtsModelId) ?? Qualify(Pick(models, m => m.IsTts));
        p.SttModelId = Keep(p.SttModelId) ?? Qualify(Pick(models, m => m.IsTranscription));
        if (string.IsNullOrWhiteSpace(p.Voice) && !string.IsNullOrWhiteSpace(p.TtsModelId))
            p.Voice = "shimmer";
        return p;
    }

    public static string? PickRouting(IReadOnlyList<LemonadeModelSettings> models)
    {
        var hit = models.FirstOrDefault(m => WizionicRouterModel.Matches(m.Name));
        return hit == null ? null : Qualify(hit.Name);
    }

    public static bool ShouldSelectLemonadeProfile(string? lastSelectedModel)
    {
        if (string.IsNullOrWhiteSpace(lastSelectedModel))
            return true;
        if (ModelProfileId.TryParsePicker(lastSelectedModel, out _))
            return false;
        return lastSelectedModel.StartsWith("lemonade/", StringComparison.OrdinalIgnoreCase);
    }

    public static ToolRoutingMode ModeAfterAutoRouting(ToolRoutingMode current, bool filledRoutingModel) =>
        filledRoutingModel && current == ToolRoutingMode.Rules
            ? ToolRoutingMode.Hybrid
            : current;

    private static string? PickChat(IReadOnlyList<LemonadeModelSettings> models)
    {
        var chats = models.Where(m => m.IsChatEligible).ToList();
        if (chats.Count == 0)
            return null;
        var lfm = chats.FirstOrDefault(m =>
            m.Name.Contains("LFM2.5", StringComparison.OrdinalIgnoreCase)
            && m.Name.Contains("1.2B", StringComparison.OrdinalIgnoreCase));
        if (lfm != null)
            return lfm.Name;
        var notRouter = chats.FirstOrDefault(m => !WizionicRouterModel.Matches(m.Name));
        return (notRouter ?? chats[0]).Name;
    }

    private static string? Pick(IReadOnlyList<LemonadeModelSettings> models, Func<LemonadeModelSettings, bool> pred) =>
        models.FirstOrDefault(pred)?.Name;

    private static string? Qualify(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : "lemonade/" + name.Trim();

    private static string? Keep(string? current) =>
        string.IsNullOrWhiteSpace(current) ? null : current.Trim();

    private static string? KeepCloudOrValid(
        string? current,
        IReadOnlyList<LemonadeModelSettings> models,
        Func<LemonadeModelSettings, bool> predicate)
    {
        var value = Keep(current);
        if (value is null)
            return null;
        if (CloudModelId.TryParse(value, out _, out _))
            return value;
        return KeepValid(value, models, predicate);
    }

    private static string? KeepValid(
        string? current,
        IReadOnlyList<LemonadeModelSettings> models,
        Func<LemonadeModelSettings, bool> predicate)
    {
        var value = Keep(current);
        if (value is null)
            return null;

        var bare = value.StartsWith("lemonade/", StringComparison.OrdinalIgnoreCase)
            ? value.Split('/', 2)[1].Trim()
            : value;

        return models.Any(m => m.Name.Equals(bare, StringComparison.OrdinalIgnoreCase) && predicate(m))
            ? value
            : null;
    }
}
