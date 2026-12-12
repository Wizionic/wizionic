namespace App.Core.Backup;

/// <summary>Index for the Creations section; album metadata + media file references.</summary>
public sealed class CreationsBackupFile
{
    public string Schema { get; set; } = BackupSchema.Creations;
    public List<AlbumBackup> Albums { get; set; } = [];
}

public sealed class AlbumBackup
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTimeOffset LastUpdatedUtc { get; set; }
    public bool IsPasswordProtected { get; set; }
    public long ProtectionChangedTicks { get; set; }
    public int SortOrder { get; set; }
    public List<AlbumImageBackup> Images { get; set; } = [];
}

public sealed class AlbumImageBackup
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string ContentType { get; set; } = "application/octet-stream";
    public long Size { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public DateTime? Timestamp { get; set; }
    public DateTime? ModifiedAt { get; set; }

    /// <summary>Relative to the creations section folder, e.g. media/&lt;albumId&gt;/&lt;imageId&gt;.png.</summary>
    public string File { get; set; } = "";
}
