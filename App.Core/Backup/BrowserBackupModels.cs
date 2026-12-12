using App.Core.Browser;

namespace App.Core.Backup;

/// <summary>Desktop browser data: bookmark folders, bookmarks, and pinned sidebar apps.</summary>
public sealed class BrowserBackupFile
{
    public string Schema { get; set; } = BackupSchema.Browser;
    public List<BrowserBookmarkFolder> Folders { get; set; } = [];
    public List<BrowserBookmark> Bookmarks { get; set; } = [];
    public List<SidebarApp> SidebarApps { get; set; } = [];
}
