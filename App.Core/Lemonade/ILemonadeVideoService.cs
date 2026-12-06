namespace App.Core.Lemonade;

/// <summary>
/// Client for Lemonade video jobs: <c>POST /v1/videos</c>, status, content, and cancel.
/// Generation is asynchronous; callers poll until the job reaches a terminal state.
/// </summary>
public interface ILemonadeVideoService
{
    bool IsAvailable { get; }

    IReadOnlyList<string> ModelNames { get; }

    string? DefaultModel { get; }

    string? GetModelLabel(string model);

    /// <summary>True when the model accepts a start image (<c>image-to-video</c>).</summary>
    bool SupportsImageToVideo(string? model);

    Task<LemonadeVideoStartResult> StartAsync(
        LemonadeVideoRequest request,
        CancellationToken ct = default);

    Task<LemonadeVideoStatus> GetStatusAsync(string id, CancellationToken ct = default);

    /// <summary>Poll a job to completion and return the encoded clip.</summary>
    Task<LemonadeVideoResult> WaitAsync(
        string id,
        IProgress<string>? progress = null,
        CancellationToken ct = default);

    Task CancelAsync(string id, CancellationToken ct = default);
}

public sealed record LemonadeVideoRequest(
    string? Prompt = null,
    string? Model = null,
    string? NegativePrompt = null,
    string? ImageBase64 = null,
    double? Duration = null,
    int? VideoFrames = null,
    int? Fps = null,
    int? Width = null,
    int? Height = null,
    int? Steps = null,
    double? CfgScale = null,
    string? SamplingMethod = null,
    double? FlowShift = null,
    long? Seed = null,
    string? OutputFormat = null);

public sealed record LemonadeVideoStartResult(
    bool Success,
    string? Id = null,
    string? Status = null,
    string? Model = null,
    string? Error = null)
{
    public static LemonadeVideoStartResult Fail(string error) => new(false, Error: error);
}

public sealed record LemonadeVideoStatus(
    string Id,
    string Status,
    string? Model = null,
    string? Error = null,
    string? MimeType = null,
    string? OutputFormat = null,
    int? FrameCount = null,
    double? Fps = null,
    double? Duration = null,
    bool Retryable = false)
{
    public bool IsTerminal => Status is "completed" or "failed" or "canceled";
    public bool IsFailure => Status is "failed" or "canceled";
}

public sealed record LemonadeVideoResult(
    bool Success,
    byte[]? Bytes = null,
    string? ContentType = null,
    string? Extension = null,
    string? Model = null,
    double? Duration = null,
    string? Error = null)
{
    public static LemonadeVideoResult Fail(string error) => new(false, Error: error);

    public string? ToBase64() =>
        Bytes is { Length: > 0 } ? Convert.ToBase64String(Bytes) : null;
}
