using System.ComponentModel;
using System.Text;
using App.Core.Backup;
using App.Core.Tools;
using App.Shared.Services.Backup;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace App.Shared.Services.Tools;

/// <summary>
/// Native backup capability. Writes only inside the folder the user configured and
/// never restores or deletes data. Restore stays in the Backup page UI.
/// </summary>
public sealed class BackupToolModule : IToolModule
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IBackupFileSystem _files;
    private readonly IToolExecutionTrace _trace;
    private readonly IReadOnlyList<AITool> _tools;

    public BackupToolModule(
        IServiceScopeFactory scopes,
        IBackupFileSystem files,
        IToolExecutionTrace trace)
    {
        _scopes = scopes;
        _files = files;
        _trace = trace;

        _tools =
        [
            AIFunctionFactory.Create(BackupNowAsync, name: "backup_now"),
            AIFunctionFactory.Create(ListBackupsAsync, name: "list_backups"),
            AIFunctionFactory.Create(BackupStatusAsync, name: "backup_status")
        ];
    }

    public string ModuleName => "Backup";
    public bool IsAvailable => _files.IsSupported;

    public IReadOnlyList<AITool> GetTools() => _tools;

    [Description("Create a backup of the user's local data in the folder they configured in Settings → Backup. " +
                 "Use only when the user asks to back up, archive, or save a copy of their notes, calendar, chats, Creations, projects, skills, workflows, settings, or browser data. " +
                 "Never restores or deletes data. Returns the backup folder and item counts.")]
    private async Task<string> BackupNowAsync(
        [Description("Optional comma-separated sections: notes, calendar, chats, creations, projects, skills, workflows, settings, browser. Omit to use the user's saved selection.")]
        string? sections = null,
        [Description("Optional short label for the backup folder, e.g. 'before clean-up'.")]
        string? label = null)
    {
        if (!_files.IsSupported)
            return "Backup is only available in the desktop app.";

        var selected = BackupSections.ParseList(sections);
        try
        {
            using var scope = _scopes.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IBackupService>();
            if (!service.IsSupported)
                return "Backup is only available in the desktop app.";

            var settings = await service.GetSettingsAsync();
            if (string.IsNullOrWhiteSpace(settings.DestinationRoot))
                return "No backup folder is configured. Ask the user to open Settings → Backup and choose a folder.";

            var request = new BackupRequest(
                selected.Count > 0 ? selected : settings.EffectiveSections,
                string.IsNullOrWhiteSpace(label) ? null : label.Trim());

            _trace.Record($"💾 backup_now(sections={string.Join(",", request.Sections.Select(BackupSections.Id))})");
            var summary = await service.CreateBackupAsync(request);

            var text = new StringBuilder();
            text.Append("Backup ").Append(summary.Status).Append(": ").Append(summary.FolderPath);
            text.Append(" (").Append(summary.ItemCount).Append(" items, ")
                .Append(BackupPaths.Bytes(summary.TotalBytes)).Append(')');
            if (!string.IsNullOrWhiteSpace(summary.Error))
                text.Append(". Warning: ").Append(summary.Error);

            _trace.Record($"   ✅ {summary.FolderPath}");
            return text.ToString();
        }
        catch (Exception ex)
        {
            _trace.Record($"   ❌ backup failed: {ex.Message}");
            return "Backup failed: " + ex.Message;
        }
    }

    [Description("List recent backups in the user's configured backup folder. Use when the user asks what backups exist.")]
    private async Task<string> ListBackupsAsync()
    {
        if (!_files.IsSupported)
            return "Backup is only available in the desktop app.";

        try
        {
            using var scope = _scopes.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IBackupService>();
            var backups = await service.ListBackupsAsync();
            if (backups.Count == 0)
                return "No backups found in the configured folder.";

            var sb = new StringBuilder("Recent backups:\n");
            foreach (var run in backups.Take(10))
            {
                sb.Append("- ")
                    .Append(run.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"))
                    .Append(" · ").Append(run.Status)
                    .Append(" · ").Append(run.ItemCount).Append(" items · ")
                    .Append(BackupPaths.Bytes(run.TotalBytes))
                    .Append(" · ").Append(run.FolderPath)
                    .AppendLine();
            }
            return sb.ToString().TrimEnd();
        }
        catch (Exception ex)
        {
            return "Could not list backups: " + ex.Message;
        }
    }

    [Description("Show the backup destination, schedule, last result, and next due time.")]
    private async Task<string> BackupStatusAsync()
    {
        if (!_files.IsSupported)
            return "Backup is only available in the desktop app.";

        try
        {
            using var scope = _scopes.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IBackupService>();
            var settings = await service.GetSettingsAsync();
            var status = await service.GetStatusAsync();

            var sb = new StringBuilder();
            sb.AppendLine("Backup folder: " + (string.IsNullOrWhiteSpace(settings.DestinationRoot)
                ? "not configured"
                : settings.DestinationRoot));
            sb.AppendLine("Sections: " + string.Join(", ", settings.EffectiveSections.Select(BackupSections.Id)));
            sb.AppendLine("Schedule: " + settings.Schedule);
            sb.AppendLine("Last run: " + (status.LastRunUtc is null
                ? "never"
                : status.LastRunUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm") +
                  " · " + (status.LastStatus ?? "unknown")));
            if (!string.IsNullOrWhiteSpace(status.LastError))
                sb.AppendLine("Last error: " + status.LastError);
            sb.AppendLine("Next due: " + (status.NextDueUtc is null
                ? "manual only"
                : status.NextDueUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm")));
            return sb.ToString().TrimEnd();
        }
        catch (Exception ex)
        {
            return "Could not read backup status: " + ex.Message;
        }
    }
}
