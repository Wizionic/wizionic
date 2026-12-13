namespace App.Core.Backup;

/// <summary>Skills: one SKILL.md file per record plus an index.</summary>
public sealed class SkillsBackupFile
{
    public string Schema { get; set; } = BackupSchema.Skills;
    public List<SkillBackupEntry> Skills { get; set; } = [];
}

public sealed class SkillBackupEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string EditPolicy { get; set; } = "";
    public int LiveRevision { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public string File { get; set; } = "";
}
