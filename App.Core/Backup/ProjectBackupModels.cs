namespace App.Core.Backup;

/// <summary>Projects: encrypted project records exported as raw blocks plus a readable index.</summary>
public sealed class ProjectsBackupFile
{
    public string Schema { get; set; } = BackupSchema.Projects;
    public List<ProjectBlockBackup> Blocks { get; set; } = [];
}

public sealed class ProjectBlockBackup
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public long Bytes { get; set; }

    /// <summary>Relative to the projects section folder.</summary>
    public string File { get; set; } = "";
}
