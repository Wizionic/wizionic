namespace App.Core.Backup;

/// <summary>Settings: safe, non-secret categories only. API keys and OAuth/MCP tokens are deliberately excluded.</summary>
public sealed class SettingsBackupFile
{
    public string Schema { get; set; } = BackupSchema.Settings;
    public List<SettingCategoryBackup> Categories { get; set; } = [];
}

public sealed class SettingCategoryBackup
{
    public string Category { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public long UpdatedTicks { get; set; }
    public string File { get; set; } = "";
}
