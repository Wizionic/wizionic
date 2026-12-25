namespace App.Core.DataCollection;

/// <summary>
/// Client-side contract for opt-in feedback and tool-calling trace submissions.
/// The shared implementation posts through the Wizionic host's authenticated proxy so
/// the collection server's ingest token stays on the server.
/// </summary>
public interface IDataCollectionService
{
    event Action? Changed;

    /// <summary>True when the current Wizionic host has data collection configured.</summary>
    Task<bool> IsAvailableAsync(CancellationToken ct = default);

    Task<DataCollectionSettings> GetSettingsAsync(CancellationToken ct = default);

    /// <summary>Turn tool-calling trace sharing on (recording consent time) or off.</summary>
    Task SetTrainingConsentAsync(bool enabled, CancellationToken ct = default);

    Task<bool> IsTrainingConsentActiveAsync(CancellationToken ct = default);

    Task<IReadOnlyList<DataCollectionReceipt>> GetReceiptsAsync(CancellationToken ct = default);

    Task<DataCollectionResult> SubmitFeedbackAsync(
        FeedbackReport report,
        IReadOnlyList<DataCollectionAttachment>? attachments = null,
        CancellationToken ct = default);

    Task<DataCollectionResult> SubmitTrainingAsync(DataCollectionTrainingTrace trace, CancellationToken ct = default);

    /// <summary>Delete a previously submitted item from the collection server using its receipt token.</summary>
    Task<(bool Success, string? Error)> DeleteSubmissionAsync(
        DataCollectionReceipt receipt,
        CancellationToken ct = default);
}
