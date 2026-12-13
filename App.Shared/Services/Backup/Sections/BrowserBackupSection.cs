using System.Text;
using App.Core.Backup;
using App.Core.Browser;

namespace App.Shared.Services.Backup.Sections;

/// <summary>Desktop browser: bookmark folders, bookmarks, and pinned sidebar apps.</summary>
public sealed class BrowserBackupSection : IBackupSectionHandler
{
    private readonly IBrowserStore _browser;
    private readonly IBrowserSidebarStore _sidebar;

    public BrowserBackupSection(IBrowserStore browser, IBrowserSidebarStore sidebar)
    {
        _browser = browser;
        _sidebar = sidebar;
    }

    public BackupSection Section => BackupSection.Browser;
    public string Id => "browser";
    public bool IsSupported => true;

    public Task<IReadOnlyList<BackupItemInfo>> ListItemsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<BackupItemInfo>>([]);

    public Task<IReadOnlyList<BackupItemInfo>> ListBackupItemsAsync(
        BackupSectionContext context,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<BackupItemInfo>>([]);

    public async Task<BackupSectionExport> ExportAsync(BackupSectionContext context, CancellationToken ct = default)
    {
        await _browser.LoadAsync(ct);
        await _sidebar.LoadAsync(ct);

        var file = new BrowserBackupFile
        {
            Folders = _browser.GetFolders().ToList(),
            Bookmarks = _browser.GetBookmarks().ToList(),
            SidebarApps = _sidebar.GetPinnedApps().Where(a => !a.IsBuiltIn).ToList()
        };

        await context.WriteTextAsync("browser.json", BackupJson.Serialize(file), ct);
        await context.WriteTextAsync("index.html", BuildIndex(file), ct);
        return new BackupSectionExport(file.Folders.Count + file.Bookmarks.Count + file.SidebarApps.Count);
    }

    public async Task<RestoreCounts> PreviewRestoreAsync(
        BackupSectionContext context,
        RestoreOptions options,
        CancellationToken ct = default)
    {
        var file = await ReadBrowserFileAsync(context, ct);
        await _browser.LoadAsync(ct);
        await _sidebar.LoadAsync(ct);

        var liveFolders = _browser.GetFolders().Select(f => f.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var liveBookmarks = _browser.GetBookmarks().Select(b => b.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var liveApps = _sidebar.GetPinnedApps().Where(a => !a.IsBuiltIn).Select(a => a.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var deletedFolders = (await _browser.LoadFolderManifestEntriesAsync(ct: ct))
            .Where(e => e.IsDeleted).Select(e => e.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var deletedBookmarks = (await _browser.LoadBookmarkManifestEntriesAsync(ct: ct))
            .Where(e => e.IsDeleted).Select(e => e.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var deletedApps = (await _sidebar.LoadSidebarAppManifestEntriesAsync(ct: ct))
            .Where(e => e.IsDeleted).Select(e => e.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var newCount = 0;
        var existing = 0;
        var deleted = 0;
        Count(file.Folders.Select(f => f.Id), liveFolders, deletedFolders);
        Count(file.Bookmarks.Select(b => b.Id), liveBookmarks, deletedBookmarks);
        Count(file.SidebarApps.Select(a => a.Id), liveApps, deletedApps);
        return new RestoreCounts(newCount, existing, deleted, 0,
            file.Folders.Count + file.Bookmarks.Count + file.SidebarApps.Count);

        void Count(IEnumerable<string> ids, HashSet<string> live, HashSet<string> tombstoned)
        {
            foreach (var id in ids)
            {
                if (live.Contains(id))
                    existing++;
                else if (tombstoned.Contains(id))
                    deleted++;
                else
                    newCount++;
            }
        }
    }

    public async Task<RestoreSectionResult> RestoreAsync(
        BackupSectionContext context,
        RestoreOptions options,
        CancellationToken ct = default)
    {
        var file = await ReadBrowserFileAsync(context, ct);
        await _browser.LoadAsync(ct);
        await _sidebar.LoadAsync(ct);

        var liveFolders = _browser.GetFolders().ToDictionary(f => f.Id, f => f, StringComparer.OrdinalIgnoreCase);
        var liveBookmarks = _browser.GetBookmarks().ToDictionary(b => b.Id, b => b, StringComparer.OrdinalIgnoreCase);
        var liveApps = _sidebar.GetPinnedApps()
            .Where(a => !a.IsBuiltIn)
            .ToDictionary(a => a.Id, a => a, StringComparer.OrdinalIgnoreCase);
        var deletedFolders = (await _browser.LoadFolderManifestEntriesAsync(ct: ct))
            .Where(e => e.IsDeleted).Select(e => e.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var deletedBookmarks = (await _browser.LoadBookmarkManifestEntriesAsync(ct: ct))
            .Where(e => e.IsDeleted).Select(e => e.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var deletedApps = (await _sidebar.LoadSidebarAppManifestEntriesAsync(ct: ct))
            .Where(e => e.IsDeleted).Select(e => e.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var folderMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var bookmarkMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var appMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in file.Folders)
            folderMap[folder.Id] = IsBuiltInFolder(folder.Id) || !options.RestoreAsCopy
                ? folder.Id
                : "restored-" + Guid.NewGuid().ToString("N");
        foreach (var bookmark in file.Bookmarks)
            bookmarkMap[bookmark.Id] = options.RestoreAsCopy
                ? "restored-" + Guid.NewGuid().ToString("N")
                : bookmark.Id;
        foreach (var app in file.SidebarApps)
            appMap[app.Id] = options.RestoreAsCopy
                ? "restored-" + Guid.NewGuid().ToString("N")
                : app.Id;

        var imported = 0;
        var skipped = 0;
        var failed = 0;
        string? error = null;
        var now = DateTime.UtcNow;
        var appliedFolders = new List<(BrowserBookmarkFolder Folder, int Index)>();
        var appliedBookmarks = new List<(BrowserBookmark Bookmark, int Index)>();
        var appliedApps = new List<(SidebarApp App, int Index)>();

        for (var i = 0; i < file.Folders.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var folder = file.Folders[i];
            try
            {
                var exists = liveFolders.ContainsKey(folder.Id);
                if (exists && options.Mode == RestoreMode.Merge && !options.RestoreAsCopy)
                {
                    skipped++;
                    continue;
                }
                if (deletedFolders.Contains(folder.Id) && !options.RestoreDeleted)
                {
                    skipped++;
                    continue;
                }

                var id = folderMap[folder.Id];
                var parent = folder.ParentFolderId is not null &&
                             folderMap.TryGetValue(folder.ParentFolderId, out var mappedParent)
                    ? mappedParent
                    : folder.ParentFolderId;
                var applied = folder with
                {
                    Id = id,
                    Name = options.RestoreAsCopy && !IsBuiltInFolder(folder.Id)
                        ? CopyTitle(folder.Name)
                        : folder.Name,
                    ParentFolderId = parent,
                    UpdatedAtUtc = now
                };
                await _browser.ApplyFolderPayloadAsync(applied, ct);
                appliedFolders.Add((applied, i));
                imported++;
            }
            catch (Exception ex)
            {
                failed++;
                error = AppendError(error, $"{folder.Name}: {ex.Message}");
            }
        }

        var availableFolders = liveFolders.Keys
            .Concat(appliedFolders.Select(x => x.Folder.Id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < file.Bookmarks.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var bookmark = file.Bookmarks[i];
            try
            {
                if (!string.IsNullOrWhiteSpace(bookmark.FolderId) &&
                    !IsBuiltInFolder(bookmark.FolderId) &&
                    !availableFolders.Contains(bookmark.FolderId))
                {
                    skipped++;
                    continue;
                }

                var exists = liveBookmarks.ContainsKey(bookmark.Id);
                if (exists && options.Mode == RestoreMode.Merge && !options.RestoreAsCopy)
                {
                    skipped++;
                    continue;
                }
                if (deletedBookmarks.Contains(bookmark.Id) && !options.RestoreDeleted)
                {
                    skipped++;
                    continue;
                }

                var folderId = folderMap.TryGetValue(bookmark.FolderId, out var mappedFolder)
                    ? mappedFolder
                    : bookmark.FolderId;
                var applied = bookmark with
                {
                    Id = bookmarkMap[bookmark.Id],
                    FolderId = folderId,
                    Title = options.RestoreAsCopy ? CopyTitle(bookmark.Title) : bookmark.Title,
                    UpdatedAtUtc = now
                };
                await _browser.ApplyBookmarkPayloadAsync(applied, ct);
                appliedBookmarks.Add((applied, i));
                imported++;
            }
            catch (Exception ex)
            {
                failed++;
                error = AppendError(error, $"{bookmark.Title}: {ex.Message}");
            }
        }

        for (var i = 0; i < file.SidebarApps.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var app = file.SidebarApps[i];
            if (app.IsBuiltIn)
                continue;
            try
            {
                var exists = liveApps.ContainsKey(app.Id);
                if (exists && options.Mode == RestoreMode.Merge && !options.RestoreAsCopy)
                {
                    skipped++;
                    continue;
                }
                if (deletedApps.Contains(app.Id) && !options.RestoreDeleted)
                {
                    skipped++;
                    continue;
                }

                var applied = app with
                {
                    Id = appMap[app.Id],
                    Name = options.RestoreAsCopy ? CopyTitle(app.Name) : app.Name,
                    UpdatedAtUtc = now
                };
                await _sidebar.ApplySidebarAppPayloadAsync(applied, ct);
                appliedApps.Add((applied, i));
                imported++;
            }
            catch (Exception ex)
            {
                failed++;
                error = AppendError(error, $"{app.Name}: {ex.Message}");
            }
        }

        try
        {
            if (appliedFolders.Count > 0)
                await _browser.ReorderFoldersAsync(appliedFolders.OrderBy(x => x.Index).Select(x => x.Folder.Id).ToList(), ct);
            foreach (var group in appliedBookmarks.GroupBy(x => x.Bookmark.FolderId))
                await _browser.ReorderBookmarksAsync(group.Key, group.OrderBy(x => x.Index).Select(x => x.Bookmark.Id).ToList(), ct);
            if (appliedApps.Count > 0)
                await _sidebar.ReorderAppsAsync(appliedApps.OrderBy(x => x.Index).Select(x => x.App.Id).ToList(), ct);
        }
        catch
        {
            // Ordering is cosmetic; the data is already restored.
        }

        return new RestoreSectionResult(Id, imported, skipped, failed, error);
    }

    private static async Task<BrowserBackupFile> ReadBrowserFileAsync(
        BackupSectionContext context,
        CancellationToken ct)
    {
        var json = await context.ReadTextAsync("browser.json", ct);
        var file = BackupJson.Deserialize<BrowserBackupFile>(json)
                   ?? throw new InvalidDataException("browser/browser.json is missing or invalid.");
        if (!string.IsNullOrWhiteSpace(file.Schema) &&
            !file.Schema.StartsWith("wizionic.backup.browser/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unsupported browser backup schema: " + file.Schema);
        file.Folders ??= [];
        file.Bookmarks ??= [];
        file.SidebarApps ??= [];
        return file;
    }

    private static bool IsBuiltInFolder(string id) =>
        id is BrowserBookmarkFolders.DefaultFolderId or BrowserBookmarkFolders.BookmarksBarFolderId;

    private static string BuildIndex(BrowserBackupFile file)
    {
        var body = new StringBuilder();
        body.Append("<h2>Bookmark folders</h2><ul class=\"toc\">");
        foreach (var folder in file.Folders.OrderBy(f => f.SortOrder))
        {
            body.Append("<li>").Append(BackupHtml.Encode(folder.Name)).Append(" <span class=\"muted\">(")
                .Append(file.Bookmarks.Count(b => b.FolderId == folder.Id)).AppendLine(")</span>");
            foreach (var bookmark in file.Bookmarks.Where(b => b.FolderId == folder.Id).OrderBy(b => b.SortOrder))
            {
                body.Append("  <div><a href=\"").Append(BackupHtml.Encode(bookmark.Url)).Append("\" target=\"_blank\" rel=\"noopener\">")
                    .Append(BackupHtml.Encode(bookmark.Title)).Append("</a> <span class=\"muted\">")
                    .Append(BackupHtml.Encode(bookmark.Url)).AppendLine("</span></div>");
            }
            body.AppendLine("</li>");
        }
        body.AppendLine("</ul>");

        var orphans = file.Bookmarks.Where(b => file.Folders.All(f => f.Id != b.FolderId)).ToList();
        if (orphans.Count > 0)
        {
            body.AppendLine("<h2>Other bookmarks</h2><ul class=\"toc\">");
            foreach (var bookmark in orphans)
            {
                body.Append("<li><a href=\"").Append(BackupHtml.Encode(bookmark.Url)).Append("\" target=\"_blank\" rel=\"noopener\">")
                    .Append(BackupHtml.Encode(bookmark.Title)).AppendLine("</a></li>");
            }
            body.AppendLine("</ul>");
        }

        body.AppendLine("<h2>Sidebar apps</h2><ul class=\"toc\">");
        foreach (var app in file.SidebarApps.OrderBy(a => a.SortOrder))
        {
            body.Append("<li><a href=\"").Append(BackupHtml.Encode(app.StartUrl)).Append("\" target=\"_blank\" rel=\"noopener\">")
                .Append(BackupHtml.Encode(app.Name)).AppendLine("</a></li>");
        }
        body.AppendLine("</ul>");

        return BackupHtml.Page("Browser", body.ToString(),
            $"{file.Folders.Count} folders · {file.Bookmarks.Count} bookmarks · {file.SidebarApps.Count} apps");
    }

    private static string CopyTitle(string? title)
    {
        var name = string.IsNullOrWhiteSpace(title) ? "Restored" : title.Trim();
        return $"{name} (restored {DateTime.Now:yyyy-MM-dd})";
    }

    private static string? AppendError(string? current, string next) =>
        string.IsNullOrWhiteSpace(current) ? next : current + "; " + next;
}
