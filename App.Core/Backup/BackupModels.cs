using System.Text;
using System.Text.Json.Serialization;

namespace App.Core.Backup;

public sealed record BackupRequest(
    IReadOnlyList<BackupSection> Sections,
    string? Label = null,
    IReadOnlyDictionary<string, IReadOnlySet<string>>? ItemIds = null);

public sealed record BackupItemInfo(string Id, string Title, string? Subtitle = null, int Count = 0);

public sealed record BackupProgress(string SectionId, string Stage, int Completed, int Total, long Bytes = 0);

public sealed record BackupSectionSummary(string Id, int Items, int Files, long Bytes, string? Notes = null);

public sealed record BackupRunSummary(
    string FolderPath,
    DateTimeOffset CreatedUtc,
    DateTimeOffset? CompletedUtc,
    string Status,
    int ItemCount,
    long TotalBytes,
    IReadOnlyList<BackupSectionSummary> Sections,
    string? Error = null)
{
    public string RunId => System.IO.Path.GetFileName(FolderPath);
}

/// <summary>Persisted last-run state plus transient scheduler flags.</summary>
public sealed class BackupStatus
{
    public DateTimeOffset? LastRunUtc { get; set; }
    public string? LastRunPath { get; set; }
    public string? LastStatus { get; set; }
    public string? LastError { get; set; }
    public int LastItemCount { get; set; }
    public long LastBytes { get; set; }

    [JsonIgnore]
    public bool IsRunning { get; set; }

    [JsonIgnore]
    public DateTimeOffset? NextDueUtc { get; set; }
}

public enum RestoreMode
{
    /// <summary>Add missing items, restore deleted ones, keep current data.</summary>
    Merge = 0,

    /// <summary>Overwrite items with the same ids from the backup.</summary>
    Replace = 1
}

public sealed record RestoreOptions(
    IReadOnlyList<BackupSection> Sections,
    RestoreMode Mode = RestoreMode.Merge,
    bool RestoreDeleted = true,
    bool RestoreAsCopy = false,
    IReadOnlyDictionary<string, IReadOnlySet<string>>? ItemIds = null);

public sealed record RestoreCounts(int New, int Existing, int Deleted, int Missing, int Total);

public sealed record RestorePreview(
    BackupRunSummary Run,
    IReadOnlyDictionary<string, RestoreCounts> Sections,
    IReadOnlyList<string> Warnings);

public sealed record RestoreSectionResult(string Section, int Imported, int Skipped, int Failed, string? Error = null);

public sealed record RestoreMapping(string Section, string OldId, string NewId);

public sealed record RestoreResult(
    bool Success,
    IReadOnlyList<RestoreSectionResult> Sections,
    IReadOnlyList<string> Errors,
    IReadOnlyList<RestoreMapping> Mappings)
{
    /// <summary>Human-readable summary for the restore dialog. Deliberately omits id mappings.</summary>
    public string BuildReportText()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Wizionic restore report");
        sb.AppendLine("Time: " + DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        sb.AppendLine("Result: " + (Success ? "success" : "completed with errors"));
        foreach (var section in Sections)
        {
            var title = BackupSections.TryParse(section.Section, out var parsed)
                ? BackupSections.Title(parsed)
                : section.Section;
            sb.Append(title).Append(": ")
                .Append(section.Imported).Append(" imported, ")
                .Append(section.Skipped).Append(" skipped, ")
                .Append(section.Failed).AppendLine(" failed");
            if (!string.IsNullOrWhiteSpace(section.Error))
                sb.AppendLine("  " + section.Error);
        }
        foreach (var error in Errors)
            sb.AppendLine("Error: " + error);
        return sb.ToString().TrimEnd();
    }
}

public sealed record BackupInspection(
    BackupManifest Manifest,
    string FolderPath,
    IReadOnlyList<string> Warnings);

public sealed record BackupVerificationResult(
    bool Success,
    int FilesChecked,
    int MissingFiles,
    int MismatchedFiles,
    long Bytes,
    IReadOnlyList<string> Errors);
