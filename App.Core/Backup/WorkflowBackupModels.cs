namespace App.Core.Backup;

/// <summary>Workflows: one YAML file per record plus an index.</summary>
public sealed class WorkflowsBackupFile
{
    public string Schema { get; set; } = BackupSchema.Workflows;
    public List<WorkflowBackupEntry> Workflows { get; set; } = [];
}

public sealed class WorkflowBackupEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public DateTimeOffset? LastRunAtUtc { get; set; }
    public string? LastRunStatus { get; set; }
    public string File { get; set; } = "";
}
