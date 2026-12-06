using App.Core.Sync;

namespace App.Core.Chat;

public static class ChatModelMapper
{
    public static ChatModelInfo ToChatModelInfo(SyncModelInfo model) =>
        new(
            Id: model.Id,
            Label: model.Label,
            Icon: model.Icon,
            ProviderId: model.ProviderId,
            ProviderName: model.ProviderName,
            SupportsTools: model.SupportsTools,
            SupportsVision: model.SupportsVision,
            IsOllamaBackend: model.IsOllamaBackend,
            ContextSize: model.ContextSize,
            VisionProxyModelId: model.VisionProxyModelId,
            IsRouterOnly: model.IsRouterOnly);

    public static List<ChatModelInfo> ToChatModelInfoList(IEnumerable<SyncModelInfo> models) =>
        models.Select(ToChatModelInfo).ToList();
}