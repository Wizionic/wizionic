using System.Text;
using System.Text.Json;
using App.Core.Backup;
using App.Core.Storage;

namespace App.Shared.Services.Backup.Sections;

/// <summary>Projects: raw project records restore exactly; HTML shows the record tree.</summary>
public sealed class ProjectsBackupSection : IBackupSectionHandler
{
    private readonly ProjectStore _store;

    public ProjectsBackupSection(ProjectStore store)
    {
        _store = store;
    }

    public BackupSection Section => BackupSection.Projects;
    public string Id => "projects";
    public bool IsSupported => true;

    public async Task<IReadOnlyList<BackupItemInfo>> ListItemsAsync(CancellationToken ct = default)
    {
        var index = await _store.IndexAsync();
        var projects = index
            .Where(d => ProjectStore.IsProject(d.Id) && !ProjectStore.IsCache(d.Id) && !ProjectStore.Deleted(d))
            .ToList();
        var items = new List<BackupItemInfo>();
        foreach (var project in projects)
        {
            var name = project.Name;
            try
            {
                var info = await _store.ReadAsync<ProjectInfo>(project.Id);
                if (!string.IsNullOrWhiteSpace(info?.Name))
                    name = info.Name;
            }
            catch { /* use stored name */ }
            items.Add(new BackupItemInfo(project.Id, name));
        }
        return items;
    }

    public async Task<IReadOnlyList<BackupItemInfo>> ListBackupItemsAsync(
        BackupSectionContext context,
        CancellationToken ct = default)
    {
        var file = await ReadProjectsFileAsync(context, ct);
        var items = new List<BackupItemInfo>();
        foreach (var group in file.Blocks
                     .Where(b => ProjectStore.OwningProject(b.Id) is not null)
                     .GroupBy(b => ProjectStore.OwningProject(b.Id)!))
        {
            var title = group.Key;
            var baseBlock = group.FirstOrDefault(b => ProjectStore.IsProject(b.Id));
            if (baseBlock is not null)
            {
                try
                {
                    var bytes = await context.ReadBytesAsync(baseBlock.File, ct);
                    var info = JsonSerializer.Deserialize<ProjectInfo>(bytes);
                    if (!string.IsNullOrWhiteSpace(info?.Name))
                        title = info.Name;
                }
                catch { /* use id */ }
            }
            items.Add(new BackupItemInfo(group.Key, title, null, group.Count()));
        }
        return items;
    }

    public async Task<BackupSectionExport> ExportAsync(BackupSectionContext context, CancellationToken ct = default)
    {
        var index = await _store.IndexAsync();
        var file = new ProjectsBackupFile();
        var itemErrors = new List<string>();

        foreach (var document in index)
        {
            ct.ThrowIfCancellationRequested();
            if (ProjectStore.IsCache(document.Id) || ProjectStore.Deleted(document))
                continue;

            var owner = ProjectStore.OwningProject(document.Id);
            if (context.SelectedItemIds is { Count: > 0 } selected &&
                !selected.Contains(document.Id) &&
                (owner is null || !selected.Contains(owner)))
                continue;

            try
            {
                var block = await _store.ExportAsync(document);
                if (block is null)
                    continue;

                var relative = $"blocks/{BackupPaths.SafeFileSegment(block.Id)}.bin";
                await context.WriteBytesAsync(relative, block.Bytes, ct, allowReuse: true);
                file.Blocks.Add(new ProjectBlockBackup
                {
                    Id = block.Id,
                    Name = block.Name,
                    Version = block.Version,
                    Bytes = block.Bytes.LongLength,
                    File = relative
                });
            }
            catch (Exception ex)
            {
                itemErrors.Add($"{document.Name}: {ex.Message}");
            }
        }

        await context.WriteTextAsync("blocks.json", BackupJson.Serialize(file), ct);
        await context.WriteTextAsync("index.html", await BuildIndexAsync(file, ct), ct);

        var notes = itemErrors.Count > 0 ? "Could not read: " + string.Join("; ", itemErrors) : null;
        return new BackupSectionExport(file.Blocks.Count, notes);
    }

    public async Task<RestoreCounts> PreviewRestoreAsync(
        BackupSectionContext context,
        RestoreOptions options,
        CancellationToken ct = default)
    {
        var file = await ReadProjectsFileAsync(context, ct);
        var local = (await _store.IndexAsync())
            .Select(d => d.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var added = 0;
        var existing = 0;
        foreach (var block in file.Blocks)
        {
            if (!context.IsItemSelected(block.Id))
            {
                var owner = ProjectStore.OwningProject(block.Id);
                if (owner is null || !context.IsItemSelected(owner))
                    continue;
            }

            if (local.Contains(block.Id))
                existing++;
            else
                added++;
        }

        return new RestoreCounts(added, existing, 0, 0, file.Blocks.Count);
    }

    public async Task<RestoreSectionResult> RestoreAsync(
        BackupSectionContext context,
        RestoreOptions options,
        CancellationToken ct = default)
    {
        var file = await ReadProjectsFileAsync(context, ct);
        var imported = 0;
        var skipped = 0;
        var failed = 0;
        string? error = null;

        foreach (var block in file.Blocks)
        {
            ct.ThrowIfCancellationRequested();
            if (!context.IsItemSelected(block.Id))
            {
                var owner = ProjectStore.OwningProject(block.Id);
                if (owner is null || !context.IsItemSelected(owner))
                    continue;
            }

            try
            {
                byte[] bytes;
                try { bytes = await context.ReadBytesAsync(block.File, ct); }
                catch { skipped++; continue; }
                if (bytes.Length == 0)
                {
                    skipped++;
                    continue;
                }

                var changed = await _store.ApplyAsync(
                    new ProjectBlock(block.Id, block.Name, block.Version, bytes),
                    local: true);
                if (changed)
                    imported++;
                else
                    skipped++;
            }
            catch (Exception ex)
            {
                failed++;
                error = AppendError(error, $"{block.Name}: {ex.Message}");
            }
        }

        return new RestoreSectionResult(Id, imported, skipped, failed, error);
    }

    private static async Task<ProjectsBackupFile> ReadProjectsFileAsync(
        BackupSectionContext context,
        CancellationToken ct)
    {
        var json = await context.ReadTextAsync("blocks.json", ct);
        var file = BackupJson.Deserialize<ProjectsBackupFile>(json)
                   ?? throw new InvalidDataException("projects/blocks.json is missing or invalid.");
        if (!string.IsNullOrWhiteSpace(file.Schema) &&
            !file.Schema.StartsWith("wizionic.backup.projects/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unsupported projects backup schema: " + file.Schema);
        file.Blocks ??= [];
        return file;
    }

    private async Task<string> BuildIndexAsync(ProjectsBackupFile file, CancellationToken ct)
    {
        var body = new StringBuilder();
        body.AppendLine("<p class=\"muted\">Project records are binary-safe and restore exactly. Raw records are linked below for inspection.</p>");

        var groups = file.Blocks
            .GroupBy(b => ProjectStore.OwningProject(b.Id) ?? "other")
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

        foreach (var group in groups)
        {
            var title = group.Key == "other" ? "Memories and other records" : group.Key;
            if (ProjectStore.IsProject(group.Key))
            {
                try
                {
                    var info = await _store.ReadAsync<ProjectInfo>(group.Key);
                    if (!string.IsNullOrWhiteSpace(info?.Name))
                        title = info.Name;
                }
                catch { /* use id */ }
            }

            body.Append("<h2>").Append(BackupHtml.Encode(title)).AppendLine("</h2>");
            body.AppendLine("<table><tr><th>Record</th><th>Type</th><th>Size</th><th>Raw</th></tr>");
            foreach (var block in group.OrderBy(b => b.Id))
            {
                body.Append("<tr><td>").Append(BackupHtml.Encode(block.Name))
                    .Append("</td><td>").Append(BackupHtml.Encode(RecordType(block.Id)))
                    .Append("</td><td>").Append(BackupHtml.Encode(BackupPaths.Bytes(block.Bytes)))
                    .Append("</td><td><a href=\"").Append(BackupHtml.Encode(block.File)).Append("\">raw</a></td></tr>");
            }
            body.AppendLine("</table>");
        }

        if (file.Blocks.Count == 0)
            body.AppendLine("<p class=\"muted\">No project records were included in this backup.</p>");

        return BackupHtml.Page("Projects", body.ToString(),
            $"{file.Blocks.Count} project record{(file.Blocks.Count == 1 ? "" : "s")}");
    }

    private static string RecordType(string id)
    {
        if (ProjectStore.IsProject(id)) return "project";
        if (ProjectStore.IsMemory(id)) return "memory";
        if (id.Contains(":w:", StringComparison.Ordinal)) return "workflow link";
        if (id.Contains(":n:", StringComparison.Ordinal)) return "note link";
        if (id.Contains(":c:", StringComparison.Ordinal)) return "chat link";
        if (id.Contains(":s:", StringComparison.Ordinal)) return "skill link";
        if (id.Contains(":m:", StringComparison.Ordinal)) return "media link";
        if (id.Contains(":f:", StringComparison.Ordinal)) return "file";
        return "record";
    }

    private static string? AppendError(string? current, string next) =>
        string.IsNullOrWhiteSpace(current) ? next : current + "; " + next;
}
