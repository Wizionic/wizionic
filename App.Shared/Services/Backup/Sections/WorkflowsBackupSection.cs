using System.Text;
using App.Core.Backup;
using App.Core.Workflows;

namespace App.Shared.Services.Backup.Sections;

/// <summary>Workflows: portable YAML definitions with their enabled state.</summary>
public sealed class WorkflowsBackupSection : IBackupSectionHandler
{
    private readonly IWorkflowStore _store;

    public WorkflowsBackupSection(IWorkflowStore store)
    {
        _store = store;
    }

    public BackupSection Section => BackupSection.Workflows;
    public string Id => "workflows";
    public bool IsSupported => true;

    public async Task<IReadOnlyList<BackupItemInfo>> ListItemsAsync(CancellationToken ct = default)
    {
        await _store.LoadAsync(ct);
        return _store.List()
            .Select(w => new BackupItemInfo(w.Id, w.Name, w.Enabled ? null : "disabled"))
            .ToList();
    }

    public async Task<IReadOnlyList<BackupItemInfo>> ListBackupItemsAsync(
        BackupSectionContext context,
        CancellationToken ct = default)
    {
        var file = await ReadWorkflowsFileAsync(context, ct);
        return file.Workflows
            .Select(w => new BackupItemInfo(w.Id, w.Name, w.Enabled ? null : "disabled"))
            .ToList();
    }

    public async Task<BackupSectionExport> ExportAsync(BackupSectionContext context, CancellationToken ct = default)
    {
        await _store.LoadAsync(ct);
        var file = new WorkflowsBackupFile();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var workflow in _store.List())
        {
            ct.ThrowIfCancellationRequested();
            if (!context.IsItemSelected(workflow.Id))
                continue;

            var baseName = BackupPaths.SafeFileSegment(workflow.Name);
            var name = BackupPaths.UniqueName(baseName, n => names.Contains(n));
            names.Add(name);
            var relative = $"{name}.yaml";
            await context.WriteTextAsync(relative, workflow.Yaml ?? "", ct);
            file.Workflows.Add(new WorkflowBackupEntry
            {
                Id = workflow.Id,
                Name = workflow.Name,
                Enabled = workflow.Enabled,
                UpdatedAtUtc = workflow.UpdatedAtUtc,
                LastRunAtUtc = workflow.LastRunAtUtc,
                LastRunStatus = workflow.LastRunStatus,
                File = relative
            });
        }

        await context.WriteTextAsync("workflows.json", BackupJson.Serialize(file), ct);
        await context.WriteTextAsync("index.html", BuildIndex(file), ct);
        return new BackupSectionExport(file.Workflows.Count);
    }

    public async Task<RestoreCounts> PreviewRestoreAsync(
        BackupSectionContext context,
        RestoreOptions options,
        CancellationToken ct = default)
    {
        var file = await ReadWorkflowsFileAsync(context, ct);
        await _store.LoadAsync(ct);
        var local = _store.List().Select(w => w.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selected = file.Workflows.Where(w => context.IsItemSelected(w.Id)).ToList();
        var added = selected.Count(w => !local.Contains(w.Id));
        var existing = selected.Count - added;
        return new RestoreCounts(added, existing, 0, 0, selected.Count);
    }

    public async Task<RestoreSectionResult> RestoreAsync(
        BackupSectionContext context,
        RestoreOptions options,
        CancellationToken ct = default)
    {
        var file = await ReadWorkflowsFileAsync(context, ct);
        await _store.LoadAsync(ct);
        var local = _store.List().ToDictionary(w => w.Id, w => w, StringComparer.OrdinalIgnoreCase);
        var imported = 0;
        var skipped = 0;
        var failed = 0;
        string? error = null;

        foreach (var workflow in file.Workflows)
        {
            ct.ThrowIfCancellationRequested();
            if (!context.IsItemSelected(workflow.Id))
                continue;

            try
            {
                local.TryGetValue(workflow.Id, out var existing);
                if (existing is not null && options.Mode == RestoreMode.Merge && !options.RestoreAsCopy)
                {
                    skipped++;
                    continue;
                }

                var yaml = await context.ReadTextAsync(workflow.File, ct);
                if (string.IsNullOrWhiteSpace(yaml))
                {
                    skipped++;
                    continue;
                }

                var id = existing is not null && options.RestoreAsCopy
                    ? "restored-" + Guid.NewGuid().ToString("N")
                    : workflow.Id;
                var name = existing is not null && options.RestoreAsCopy
                    ? $"{workflow.Name} (restored {DateTime.Now:yyyy-MM-dd})"
                    : workflow.Name;

                await _store.UpsertAsync(new WorkflowRecord
                {
                    Id = id,
                    Name = name,
                    Yaml = yaml,
                    Enabled = workflow.Enabled,
                    UpdatedAtUtc = workflow.UpdatedAtUtc,
                    LastRunAtUtc = workflow.LastRunAtUtc,
                    LastRunStatus = workflow.LastRunStatus
                }, ct);
                imported++;
            }
            catch (Exception ex)
            {
                failed++;
                error = AppendError(error, $"{workflow.Name}: {ex.Message}");
            }
        }

        return new RestoreSectionResult(Id, imported, skipped, failed, error);
    }

    private static async Task<WorkflowsBackupFile> ReadWorkflowsFileAsync(
        BackupSectionContext context,
        CancellationToken ct)
    {
        var json = await context.ReadTextAsync("workflows.json", ct);
        var file = BackupJson.Deserialize<WorkflowsBackupFile>(json)
                   ?? throw new InvalidDataException("workflows/workflows.json is missing or invalid.");
        if (!string.IsNullOrWhiteSpace(file.Schema) &&
            !file.Schema.StartsWith("wizionic.backup.workflows/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unsupported workflows backup schema: " + file.Schema);
        file.Workflows ??= [];
        return file;
    }

    private static string BuildIndex(WorkflowsBackupFile file)
    {
        var body = new StringBuilder();
        if (file.Workflows.Count == 0)
        {
            body.AppendLine("<p class=\"muted\">No workflows were included in this backup.</p>");
            return BackupHtml.Page("Workflows", body.ToString(), "0 workflows");
        }

        body.AppendLine("<ul class=\"toc\">");
        foreach (var workflow in file.Workflows.OrderBy(w => w.Name, StringComparer.OrdinalIgnoreCase))
        {
            body.Append("<li><a href=\"").Append(BackupHtml.Encode(workflow.File)).Append("\">")
                .Append(BackupHtml.Encode(workflow.Name)).Append("</a>");
            if (!workflow.Enabled)
                body.Append(" <span class=\"muted\">(disabled)</span>");
            body.AppendLine("</li>");
        }
        body.AppendLine("</ul>");
        return BackupHtml.Page("Workflows", body.ToString(),
            $"{file.Workflows.Count} workflow{(file.Workflows.Count == 1 ? "" : "s")}");
    }

    private static string? AppendError(string? current, string next) =>
        string.IsNullOrWhiteSpace(current) ? next : current + "; " + next;
}
