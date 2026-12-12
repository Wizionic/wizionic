namespace App.Core.Backup;

/// <summary>Schema ids written into every backup file. Bump only for a breaking change.</summary>
public static class BackupSchema
{
    public const string Backup = "wizionic.backup/v1";
    public const string Notes = "wizionic.backup.notes/v1";
    public const string Calendar = "wizionic.backup.calendar/v1";
    public const string Chats = "wizionic.backup.chats/v1";
    public const string Creations = "wizionic.backup.creations/v1";
    public const string Projects = "wizionic.backup.projects/v1";
    public const string Skills = "wizionic.backup.skills/v1";
    public const string Workflows = "wizionic.backup.workflows/v1";
    public const string Settings = "wizionic.backup.settings/v1";
    public const string Browser = "wizionic.backup.browser/v1";
}
