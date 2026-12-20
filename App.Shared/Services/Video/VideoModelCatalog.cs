using App.Core.Cloud;
using App.Core.Lemonade;
using App.Core.Storage;
using App.Core.Video;

namespace App.Shared.Services.Video;

/// <summary>
/// Combines installed Lemonade video models with added cloud video models into
/// one catalog. Profile Video slot values keep their catalog ids
/// (<c>lemonade/{model}</c> or <c>cloud/{provider}/{model}</c>).
/// </summary>
public sealed class VideoModelCatalog : IVideoModelCatalog
{
    private readonly IKeyStore _keyStore;

    public VideoModelCatalog(IKeyStore keyStore)
    {
        _keyStore = keyStore ?? throw new ArgumentNullException(nameof(keyStore));
    }

    public IReadOnlyList<VideoModelOption> Models => Build();

    public IReadOnlyList<VideoModelOption> ImageToVideoModels =>
        Build().Where(m => m.SupportsImageToVideo).ToList();

    public bool HasModels => Models.Count > 0;

    public bool HasImageToVideoModels => Models.Any(m => m.SupportsImageToVideo);

    public VideoModelOption? DefaultModel
    {
        get
        {
            var models = Models;
            if (models.Count == 0)
                return null;

            var pinned = ProfileModel;
            if (pinned != null
                && models.Any(m => m.CatalogId.Equals(pinned.CatalogId, StringComparison.OrdinalIgnoreCase)))
            {
                return pinned;
            }

            return models[0];
        }
    }

    public VideoModelOption? ProfileModel
    {
        get
        {
            var slot = ModelProfileId.ResolveVideoModelId(_keyStore);
            return FindModel(slot);
        }
    }

    public VideoModelOption? FindModel(string? catalogIdOrModel)
    {
        if (string.IsNullOrWhiteSpace(catalogIdOrModel))
            return null;

        var key = catalogIdOrModel.Trim();
        var models = Models;

        var exact = models.FirstOrDefault(m =>
            m.CatalogId.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (exact != null)
            return exact;

        if (ModelProfileId.TryCloudProvider(key, out var providerId, out var cloudName)
            && !string.IsNullOrWhiteSpace(cloudName))
        {
            var cloud = models.FirstOrDefault(m =>
                m.Source == VideoModelSource.Cloud
                && string.Equals(m.ProviderId, providerId, StringComparison.OrdinalIgnoreCase)
                && m.ModelName.Equals(cloudName, StringComparison.OrdinalIgnoreCase));
            if (cloud != null)
                return cloud;
        }

        var bare = CloudVideoModelKind.BareName(key);
        if (ModelProfileId.IsLemonadeCatalog(key))
        {
            return models.FirstOrDefault(m =>
                m.Source == VideoModelSource.Lemonade
                && m.ModelName.Equals(bare, StringComparison.OrdinalIgnoreCase));
        }

        // Bare model names are accepted by the tool. Prefer a unique match.
        var matches = models.Where(m =>
            m.ModelName.Equals(key, StringComparison.OrdinalIgnoreCase)
            || m.ModelName.Equals(bare, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 1)
            return matches[0];

        return matches.FirstOrDefault(m => m.Source == VideoModelSource.Lemonade)
               ?? matches.FirstOrDefault();
    }

    public string? GetModelLabel(string? catalogIdOrModel)
    {
        var model = FindModel(catalogIdOrModel);
        return model?.DisplayLabel
               ?? (string.IsNullOrWhiteSpace(catalogIdOrModel) ? null : catalogIdOrModel.Trim());
    }

    private List<VideoModelOption> Build()
    {
        var list = new List<VideoModelOption>();

        foreach (var settings in _keyStore.LemonadeModelSettingsList)
        {
            if (!LemonadeVideoModelKind.IsVideoModel(settings))
                continue;

            var label = string.IsNullOrWhiteSpace(settings.Label) ? settings.Name : settings.Label;
            var supportsImage = settings.SupportsImageToVideo
                                || settings.Name.Contains("i2v", StringComparison.OrdinalIgnoreCase)
                                || settings.Name.Contains("image-to-video", StringComparison.OrdinalIgnoreCase);
            list.Add(new VideoModelOption(
                CatalogId: "lemonade/" + settings.Name,
                ModelName: settings.Name,
                Label: label,
                ProviderLabel: "Lemonade",
                Source: VideoModelSource.Lemonade,
                ProviderId: null,
                SupportsImageToVideo: supportsImage));
        }

        foreach (var provider in _keyStore.CloudProviders)
        {
            if (string.IsNullOrWhiteSpace(provider.ApiKey))
                continue;

            var providerLabel = string.IsNullOrWhiteSpace(provider.DisplayName)
                ? provider.Id
                : provider.DisplayName;

            foreach (var model in provider.Models)
            {
                if (!model.IsAdded || !model.IsVideo)
                    continue;

                var label = string.IsNullOrWhiteSpace(model.Label) ? model.Name : model.Label;
                list.Add(new VideoModelOption(
                    CatalogId: CloudModelId.Format(provider.Id, model.Name),
                    ModelName: model.Name,
                    Label: label,
                    ProviderLabel: providerLabel,
                    Source: VideoModelSource.Cloud,
                    ProviderId: provider.Id,
                    SupportsImageToVideo: CloudVideoModelKind.SupportsImageToVideo(model.Name)));
            }
        }

        return list;
    }
}
