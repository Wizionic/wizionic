using System.Text;
using App.Core.Backup;
using App.Core.Storage;
using App.Core.Sync;

namespace App.Shared.Services.Backup.Sections;

/// <summary>
/// Settings: safe, non-secret categories only. Provider keys, Home Assistant tokens,
/// MCP/OAuth tokens, and Lemonade keys are deliberately never included.
/// </summary>
public sealed class SettingsBackupSection : IBackupSectionHandler
{
    private static readonly string[] SafeCategories =
    [
        SettingsSyncCategory.Profile,
        SettingsSyncCategory.Memories,
        SettingsSyncCategory.SystemPrompt,
        SettingsSyncCategory.Appearance,
        SettingsSyncCategory.ModelProfiles,
        SettingsSyncCategory.LocalAi
    ];

    private readonly ISettingsSyncStore _settings;

    public SettingsBackupSection(ISettingsSyncStore settings)
    {
        _settings = settings;
    }

    public BackupSection Section => BackupSection.Settings;
    public string Id => "settings";
    public bool IsSupported => true;

    public Task<IReadOnlyList<BackupItemInfo>> ListItemsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<BackupItemInfo>>(
            SafeCategories.Select(c => new BackupItemInfo(c, SettingsSyncCategory.DisplayName(c))).ToList());

    public async Task<IReadOnlyList<BackupItemInfo>> ListBackupItemsAsync(
        BackupSectionContext context,
        CancellationToken ct = default)
    {
        var file = await ReadSettingsFileAsync(context, ct);
        return file.Categories
            .Select(c => new BackupItemInfo(c.Category, c.DisplayName))
            .ToList();
    }

    public async Task<BackupSectionExport> ExportAsync(BackupSectionContext context, CancellationToken ct = default)
    {
        var file = new SettingsBackupFile();
        foreach (var category in SafeCategories)
        {
            ct.ThrowIfCancellationRequested();
            if (!context.IsItemSelected(category))
                continue;

            try
            {
                var payload = await _settings.ExportAsync(category, ct);
                if (payload is null || string.IsNullOrWhiteSpace(payload.DataJson))
                    continue;

                var relative = $"{category}.json";
                await context.WriteTextAsync(relative, payload.DataJson, ct);
                file.Categories.Add(new SettingCategoryBackup
                {
                    Category = category,
                    DisplayName = SettingsSyncCategory.DisplayName(category),
                    UpdatedTicks = payload.UpdatedTicks,
                    File = relative
                });
            }
            catch (Exception ex)
            {
                // One unreadable category should not lose the rest.
                Console.WriteLine($"[Backup] settings {category} export failed: {ex.Message}");
            }
        }

        await context.WriteTextAsync("settings.json", BackupJson.Serialize(file), ct);
        await context.WriteTextAsync("index.html", BuildIndex(file), ct);
        return new BackupSectionExport(file.Categories.Count);
    }

    public async Task<RestoreCounts> PreviewRestoreAsync(
        BackupSectionContext context,
        RestoreOptions options,
        CancellationToken ct = default)
    {
        var file = await ReadSettingsFileAsync(context, ct);
        var selected = file.Categories.Where(c => context.IsItemSelected(c.Category)).ToList();
        return new RestoreCounts(0, selected.Count, 0, 0, selected.Count);
    }

    public async Task<RestoreSectionResult> RestoreAsync(
        BackupSectionContext context,
        RestoreOptions options,
        CancellationToken ct = default)
    {
        var file = await ReadSettingsFileAsync(context, ct);
        var imported = 0;
        var skipped = 0;
        var failed = 0;
        string? error = null;

        foreach (var category in file.Categories)
        {
            ct.ThrowIfCancellationRequested();
            if (!context.IsItemSelected(category.Category))
                continue;

            try
            {
                var data = await context.ReadTextAsync(category.File, ct);
                if (string.IsNullOrWhiteSpace(data))
                {
                    skipped++;
                    continue;
                }

                await _settings.ApplyAsync(new SettingsSyncPayload(
                    category.Category,
                    DateTime.UtcNow.Ticks,
                    data), ct);
                imported++;
            }
            catch (Exception ex)
            {
                failed++;
                error = AppendError(error, $"{category.Category}: {ex.Message}");
            }
        }

        return new RestoreSectionResult(Id, imported, skipped, failed, error);
    }

    private static async Task<SettingsBackupFile> ReadSettingsFileAsync(
        BackupSectionContext context,
        CancellationToken ct)
    {
        var json = await context.ReadTextAsync("settings.json", ct);
        var file = BackupJson.Deserialize<SettingsBackupFile>(json)
                   ?? throw new InvalidDataException("settings/settings.json is missing or invalid.");
        if (!string.IsNullOrWhiteSpace(file.Schema) &&
            !file.Schema.StartsWith("wizionic.backup.settings/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unsupported settings backup schema: " + file.Schema);
        file.Categories ??= [];
        return file;
    }

    private static string BuildIndex(SettingsBackupFile file)
    {
        var body = new StringBuilder();
        body.AppendLine("<p class=\"muted\">Only non-secret settings are included. API keys, OAuth/MCP tokens, and Home Assistant tokens are never written to a backup.</p>");
        if (file.Categories.Count == 0)
        {
            body.AppendLine("<p class=\"muted\">No settings were included in this backup.</p>");
            return BackupHtml.Page("Settings", body.ToString(), "0 categories");
        }

        body.AppendLine("<ul class=\"toc\">");
        foreach (var category in file.Categories.OrderBy(c => c.DisplayName, StringComparer.OrdinalIgnoreCase))
        {
            body.Append("<li><a href=\"").Append(BackupHtml.Encode(category.File)).Append("\">")
                .Append(BackupHtml.Encode(category.DisplayName)).AppendLine("</a></li>");
        }
        body.AppendLine("</ul>");
        return BackupHtml.Page("Settings", body.ToString(),
            $"{file.Categories.Count} settings categor{(file.Categories.Count == 1 ? "y" : "ies")}");
    }

    private static string? AppendError(string? current, string next) =>
        string.IsNullOrWhiteSpace(current) ? next : current + "; " + next;
}
