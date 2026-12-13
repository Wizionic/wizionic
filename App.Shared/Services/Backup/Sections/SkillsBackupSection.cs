using System.Text;
using App.Core.Backup;
using App.Core.Skills;

namespace App.Shared.Services.Backup.Sections;

/// <summary>Skills: portable SKILL.md files with their enabled/edit state.</summary>
public sealed class SkillsBackupSection : IBackupSectionHandler
{
    private readonly ISkillStore _store;

    public SkillsBackupSection(ISkillStore store)
    {
        _store = store;
    }

    public BackupSection Section => BackupSection.Skills;
    public string Id => "skills";
    public bool IsSupported => true;

    public async Task<IReadOnlyList<BackupItemInfo>> ListItemsAsync(CancellationToken ct = default)
    {
        await _store.LoadAsync(ct);
        return _store.List()
            .Select(s => new BackupItemInfo(s.Id, s.Name, s.Enabled ? null : "disabled"))
            .ToList();
    }

    public async Task<IReadOnlyList<BackupItemInfo>> ListBackupItemsAsync(
        BackupSectionContext context,
        CancellationToken ct = default)
    {
        var file = await ReadSkillsFileAsync(context, ct);
        return file.Skills
            .Select(s => new BackupItemInfo(s.Id, s.Name, s.Enabled ? null : "disabled"))
            .ToList();
    }

    public async Task<BackupSectionExport> ExportAsync(BackupSectionContext context, CancellationToken ct = default)
    {
        await _store.LoadAsync(ct);
        var file = new SkillsBackupFile();
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var skill in _store.List())
        {
            ct.ThrowIfCancellationRequested();
            if (!context.IsItemSelected(skill.Id))
                continue;

            var baseFolder = BackupPaths.SafeFileSegment(skill.Name);
            var folder = BackupPaths.UniqueName(baseFolder, name => folders.Contains(name));
            folders.Add(folder);
            var relative = $"{folder}/SKILL.md";
            await context.WriteTextAsync(relative, skill.Markdown ?? "", ct);
            file.Skills.Add(new SkillBackupEntry
            {
                Id = skill.Id,
                Name = skill.Name,
                Enabled = skill.Enabled,
                EditPolicy = skill.EditPolicy,
                LiveRevision = skill.LiveRevision,
                UpdatedAtUtc = skill.UpdatedAtUtc,
                File = relative
            });
        }

        await context.WriteTextAsync("skills.json", BackupJson.Serialize(file), ct);
        await context.WriteTextAsync("index.html", BuildIndex(file), ct);
        return new BackupSectionExport(file.Skills.Count);
    }

    public async Task<RestoreCounts> PreviewRestoreAsync(
        BackupSectionContext context,
        RestoreOptions options,
        CancellationToken ct = default)
    {
        var file = await ReadSkillsFileAsync(context, ct);
        await _store.LoadAsync(ct);
        var local = _store.List().Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selected = file.Skills.Where(s => context.IsItemSelected(s.Id)).ToList();
        var added = selected.Count(s => !local.Contains(s.Id));
        var existing = selected.Count - added;
        return new RestoreCounts(added, existing, 0, 0, selected.Count);
    }

    public async Task<RestoreSectionResult> RestoreAsync(
        BackupSectionContext context,
        RestoreOptions options,
        CancellationToken ct = default)
    {
        var file = await ReadSkillsFileAsync(context, ct);
        await _store.LoadAsync(ct);
        var local = _store.List().Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var imported = 0;
        var skipped = 0;
        var failed = 0;
        string? error = null;

        foreach (var skill in file.Skills)
        {
            ct.ThrowIfCancellationRequested();
            if (!context.IsItemSelected(skill.Id))
                continue;

            try
            {
                if (local.Contains(skill.Id) && options.Mode == RestoreMode.Merge)
                {
                    skipped++;
                    continue;
                }

                var markdown = await context.ReadTextAsync(skill.File, ct);
                if (string.IsNullOrWhiteSpace(markdown))
                {
                    skipped++;
                    continue;
                }

                await _store.UpsertAsync(new SkillRecord
                {
                    Id = string.IsNullOrWhiteSpace(skill.Id) ? skill.Name : skill.Id,
                    Name = skill.Name,
                    Markdown = markdown,
                    Enabled = skill.Enabled,
                    EditPolicy = skill.EditPolicy,
                    LiveRevision = skill.LiveRevision,
                    UpdatedAtUtc = skill.UpdatedAtUtc
                }, ct);
                imported++;
            }
            catch (Exception ex)
            {
                failed++;
                error = AppendError(error, $"{skill.Name}: {ex.Message}");
            }
        }

        return new RestoreSectionResult(Id, imported, skipped, failed, error);
    }

    private static async Task<SkillsBackupFile> ReadSkillsFileAsync(
        BackupSectionContext context,
        CancellationToken ct)
    {
        var json = await context.ReadTextAsync("skills.json", ct);
        var file = BackupJson.Deserialize<SkillsBackupFile>(json)
                   ?? throw new InvalidDataException("skills/skills.json is missing or invalid.");
        if (!string.IsNullOrWhiteSpace(file.Schema) &&
            !file.Schema.StartsWith("wizionic.backup.skills/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unsupported skills backup schema: " + file.Schema);
        file.Skills ??= [];
        return file;
    }

    private static string BuildIndex(SkillsBackupFile file)
    {
        var body = new StringBuilder();
        if (file.Skills.Count == 0)
        {
            body.AppendLine("<p class=\"muted\">No skills were included in this backup.</p>");
            return BackupHtml.Page("Skills", body.ToString(), "0 skills");
        }

        body.AppendLine("<ul class=\"toc\">");
        foreach (var skill in file.Skills.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            body.Append("<li><a href=\"").Append(BackupHtml.Encode(skill.File)).Append("\">")
                .Append(BackupHtml.Encode(skill.Name)).Append("</a>");
            if (!skill.Enabled)
                body.Append(" <span class=\"muted\">(disabled)</span>");
            if (!string.IsNullOrWhiteSpace(skill.EditPolicy))
                body.Append(" <span class=\"muted\">· ").Append(BackupHtml.Encode(skill.EditPolicy)).Append("</span>");
            body.AppendLine("</li>");
        }
        body.AppendLine("</ul>");
        return BackupHtml.Page("Skills", body.ToString(),
            $"{file.Skills.Count} skill{(file.Skills.Count == 1 ? "" : "s")}");
    }

    private static string? AppendError(string? current, string next) =>
        string.IsNullOrWhiteSpace(current) ? next : current + "; " + next;
}
