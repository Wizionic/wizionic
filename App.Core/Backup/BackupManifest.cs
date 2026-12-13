namespace App.Core.Backup;

/// <summary>Machine-readable index of one backup run.</summary>
public sealed class BackupManifest
{
    public string Schema { get; set; } = BackupSchema.Backup;
    public string Kind { get; set; } = BackupManifestKinds.Backup;
    public string AppVersion { get; set; } = "";
    public string AccountEmail { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset? CompletedUtc { get; set; }

    /// <summary>complete | partial | failed</summary>
    public string Status { get; set; } = BackupRunStatuses.Partial;

    public string? Label { get; set; }
    public List<BackupManifestSection> Sections { get; set; } = [];
    public List<BackupManifestFile> Files { get; set; } = [];
    public BackupManifestTotals Totals { get; set; } = new();
}

public static class BackupManifestKinds
{
    public const string Backup = "wizionic-backup";
}

public static class BackupRunStatuses
{
    public const string Complete = "complete";
    public const string Partial = "partial";
    public const string Failed = "failed";
}

public sealed class BackupManifestSection
{
    /// <summary>Stable section id, e.g. "notes".</summary>
    public string Id { get; set; } = "";
    public string Schema { get; set; } = "";
    public int Items { get; set; }
    public int Files { get; set; }
    public long Bytes { get; set; }
    public string? Notes { get; set; }
}

public sealed class BackupManifestFile
{
    /// <summary>Relative to the run folder, using forward slashes.</summary>
    public string Path { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Bytes { get; set; }
}

public sealed class BackupManifestTotals
{
    public int Items { get; set; }
    public long Bytes { get; set; }
}
