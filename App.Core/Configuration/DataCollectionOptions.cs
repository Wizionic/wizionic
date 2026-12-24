namespace App.Core.Configuration;

/// <summary>
/// Server-side connection to the separate data-collection service. The ingest token is
/// only configured on the Wizionic host (DataCollection__IngestToken env var) and is
/// forwarded by the authenticated /api/data-collection proxy; clients never see it.
/// </summary>
public sealed class DataCollectionOptions
{
    public const string SectionName = "DataCollection";

    public string BaseUrl { get; set; } = "https://data.wizionic.com";

    public string IngestToken { get; set; } = "";

    public bool IsConfigured
    {
        get
        {
            var raw = (BaseUrl ?? "").Trim().TrimEnd('/') + "/";
            return Uri.TryCreate(raw, UriKind.Absolute, out var uri)
                   && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
                   && !string.IsNullOrWhiteSpace(IngestToken);
        }
    }

    public Uri BaseUri => new((BaseUrl ?? "").Trim().TrimEnd('/') + "/");
}
