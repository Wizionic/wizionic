namespace App.Core.Cloud;

/// <summary>
/// Client for cloud video jobs using the OpenAI-style <c>/videos</c> API
/// (submit, poll, download content, best-effort cancel).
/// </summary>
public interface ICloudVideoService
{
    Task<CloudVideoStartResult> StartAsync(
        CloudVideoStartRequest request,
        CancellationToken ct = default);

    Task<CloudVideoStatus> GetStatusAsync(
        string providerId,
        string id,
        CancellationToken ct = default);

    /// <summary>Poll a cloud job to completion and return the encoded clip.</summary>
    Task<CloudVideoResult> WaitAsync(
        string providerId,
        string id,
        IProgress<string>? progress = null,
        CancellationToken ct = default);

    /// <summary>Best-effort cancellation; providers without a cancel route may ignore it.</summary>
    Task CancelAsync(
        string providerId,
        string id,
        CancellationToken ct = default);
}

public sealed record CloudVideoStartRequest(
    string ProviderId,
    string Model,
    string Prompt,
    int Seconds,
    string? Size = null,
    byte[]? ImageBytes = null,
    string? ImageContentType = null);

public sealed record CloudVideoStartResult(
    bool Success,
    string? Id = null,
    string? Status = null,
    string? Model = null,
    string? Error = null)
{
    public static CloudVideoStartResult Fail(string error) => new(false, Error: error);
}

public sealed record CloudVideoStatus(
    string Id,
    string Status,
    string? Model = null,
    double? Progress = null,
    string? VideoUrl = null,
    string? Error = null,
    bool Retryable = false,
    double? Duration = null)
{
    public bool IsTerminal =>
        Status is "completed" or "failed" or "canceled";

    public bool IsFailure =>
        Status is "failed" or "canceled";
}

public sealed record CloudVideoResult(
    bool Success,
    byte[]? Bytes = null,
    string? ContentType = null,
    string? Extension = null,
    string? Model = null,
    double? Duration = null,
    string? Error = null)
{
    public static CloudVideoResult Fail(string error) => new(false, Error: error);
}
