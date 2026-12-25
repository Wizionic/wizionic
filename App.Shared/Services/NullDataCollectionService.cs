using App.Core.DataCollection;

namespace App.Shared.Services;

/// <summary>
/// No-op data collection service for the ASP.NET host / SSR pipeline.
/// Real settings and submissions live in the WASM or MAUI client; the host only
/// exposes the authenticated /api/data-collection proxy endpoints.
/// </summary>
public sealed class NullDataCollectionService : IDataCollectionService
{
    public static readonly NullDataCollectionService Instance = new();

    private NullDataCollectionService() { }

    public event Action? Changed { add { } remove { } }

    public Task<bool> IsAvailableAsync(CancellationToken ct = default) => Task.FromResult(false);

    public Task<DataCollectionSettings> GetSettingsAsync(CancellationToken ct = default) =>
        Task.FromResult(new DataCollectionSettings());

    public Task SetTrainingConsentAsync(bool enabled, CancellationToken ct = default) => Task.CompletedTask;

    public Task<bool> IsTrainingConsentActiveAsync(CancellationToken ct = default) => Task.FromResult(false);

    public Task<IReadOnlyList<DataCollectionReceipt>> GetReceiptsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<DataCollectionReceipt>>(Array.Empty<DataCollectionReceipt>());

    public Task<DataCollectionResult> SubmitFeedbackAsync(
        FeedbackReport report,
        IReadOnlyList<DataCollectionAttachment>? attachments = null,
        CancellationToken ct = default) =>
        Task.FromResult(DataCollectionResult.Failed("Data collection is not available in this environment."));

    public Task<DataCollectionResult> SubmitTrainingAsync(
        DataCollectionTrainingTrace trace,
        CancellationToken ct = default) =>
        Task.FromResult(DataCollectionResult.Failed("Data collection is not available in this environment."));

    public Task<(bool Success, string? Error)> DeleteSubmissionAsync(
        DataCollectionReceipt receipt,
        CancellationToken ct = default) =>
        Task.FromResult((false, (string?)"Data collection is not available in this environment."));
}
