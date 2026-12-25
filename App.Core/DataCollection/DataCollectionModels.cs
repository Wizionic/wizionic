namespace App.Core.DataCollection;

/// <summary>Limits and versions shared by the feedback / tool-trace client integration.</summary>
public static class DataCollectionDefaults
{
    /// <summary>Consent policy version sent with every opted-in submission.</summary>
    public const string ConsentPolicyVersion = "2026-12-24";

    public const string TrainingSchemaVersion = "v1";

    public const int MinInstallIdLength = 8;
    public const int MaxInstallIdLength = 128;
    public const int MaxTitleLength = 200;
    public const int MaxBodyLength = 20_000;
    public const int MaxContactEmailLength = 320;
    public const int MaxLocaleLength = 32;
    public const int MaxAppVersionLength = 64;
    public const int MaxPlatformLength = 64;
    public const int MaxModelLength = 128;
    public const int MaxReceipts = 20;

    public const int MaxScreenshots = 4;
    public const int MaxAttachments = 8;
    public const int MaxAttachmentBytes = 5_000_000;
    public const int MaxScreenshotEdge = 1920;
    public const int MaxScreenshotUploadBytes = 4_000_000;
    public const int MaxTranscriptChars = 200_000;
    public const int MaxToolTraceChars = 100_000;

    public const int MaxMessageChars = 8_000;
    public const int MaxToolArgumentsChars = 4_000;
    public const int MaxToolResultChars = 4_000;
    public const int MaxToolDescriptionChars = 500;
    public const int MaxToolSchemaChars = 4_000;
    public const int MaxToolCalls = 32;
    public const int MaxTools = 64;
    public const int MaxTagLength = 64;
    public const int MaxTags = 32;
}

public static class FeedbackKinds
{
    public const string Bug = "bug";
    public const string Feature = "feature";
    public const string Content = "content";

    public static bool IsValid(string? kind) => kind is Bug or Feature or Content;

    public static string Label(string? kind) => kind switch
    {
        Feature => "Feature request",
        Content => "Content report",
        _ => "Bug report"
    };
}

public static class TrainingOutcomes
{
    public const string Success = "success";
    public const string Error = "error";
    public const string Unknown = "unknown";

    public static bool IsValid(string? outcome) => outcome is Success or Error or Unknown;
}

/// <summary>Device-local consent preferences. Not synced across devices.</summary>
public sealed class DataCollectionSettings
{
    public bool TrainingConsentEnabled { get; set; }

    /// <summary>UTC timestamp of the latest opt-in; cleared when the user opts out.</summary>
    public DateTimeOffset? TrainingConsentAtUtc { get; set; }

    public string? TrainingConsentPolicyVersion { get; set; }

    public DataCollectionSettings Clone() => new()
    {
        TrainingConsentEnabled = TrainingConsentEnabled,
        TrainingConsentAtUtc = TrainingConsentAtUtc,
        TrainingConsentPolicyVersion = TrainingConsentPolicyVersion
    };
}

/// <summary>A bug report or feature request prepared for the collection API.</summary>
public sealed record FeedbackReport(
    string Kind,
    string Title,
    string Body,
    string? ContactEmail = null,
    string? AppVersion = null,
    string? Platform = null,
    string? Locale = null,
    IReadOnlyDictionary<string, string>? Metadata = null);

/// <summary>A file attached to a feedback report (screenshot, chat transcript, tool trace).</summary>
public sealed record DataCollectionAttachment(
    string FileName,
    string ContentType,
    byte[] Content);

public sealed record FeedbackContextMessage(
    string Role,
    string Content,
    string? ModelUsed = null,
    DateTimeOffset? Timestamp = null,
    IReadOnlyList<string>? AttachmentSummaries = null,
    string? ToolTrace = null,
    string? StatsLine = null);

/// <summary>Visible chat context attached to a feedback report when the user opts in.</summary>
public sealed record FeedbackChatContext(
    string? ConversationTitle,
    string? ModelId,
    IReadOnlyList<FeedbackContextMessage> Messages);

public sealed record DataCollectionResult(
    bool Success,
    bool Duplicate,
    string? Id,
    string? ReceiptToken,
    DateTimeOffset? CreatedAtUtc,
    string? Error,
    IReadOnlyList<string>? Warnings = null)
{
    public static DataCollectionResult Ok(
        string id,
        bool duplicate,
        string? receiptToken,
        DateTimeOffset? createdAtUtc,
        IReadOnlyList<string>? warnings = null) =>
        new(true, duplicate, id, receiptToken, createdAtUtc, null, warnings);

    public static DataCollectionResult Failed(string error) =>
        new(false, false, null, null, null, error);

    public DataCollectionResult WithWarnings(IReadOnlyList<string>? warnings) =>
        warnings is { Count: > 0 } ? this with { Warnings = warnings } : this;
}

/// <summary>Local receipt for a submission so the user can delete it later.</summary>
public sealed record DataCollectionReceipt(
    string Id,
    string ReceiptToken,
    string Kind,
    string Title,
    DateTimeOffset CreatedAtUtc);

public sealed record DataCollectionTrainingMessage(string Role, string Content);

public sealed record DataCollectionToolDefinition(
    string Name,
    string Description,
    string? ParametersJson = null);

public sealed record DataCollectionToolCall(
    string Name,
    string ArgumentsJson,
    string Result,
    string Status);

/// <summary>One tool-using chat turn prepared for opt-in training-data submission.</summary>
public sealed record DataCollectionTrainingTrace(
    string ModelId,
    string? Provider,
    string? AppVersion,
    string? Platform,
    IReadOnlyList<DataCollectionTrainingMessage> Messages,
    IReadOnlyList<DataCollectionToolDefinition> Tools,
    IReadOnlyList<DataCollectionToolCall> ToolCalls,
    string Outcome,
    string? Source = null);
