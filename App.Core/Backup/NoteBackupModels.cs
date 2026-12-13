using App.Core.Storage;

namespace App.Core.Backup;

/// <summary>Canonical, lossless notes section file.</summary>
public sealed class NotesBackupFile
{
    public string Schema { get; set; } = BackupSchema.Notes;
    public List<NotebookBackup> Notebooks { get; set; } = [];
    public List<NoteBlobBackup> Blobs { get; set; } = [];
    public List<NoteAudioBackup> Audio { get; set; } = [];
    public int SkippedProtected { get; set; }
}

public sealed class NotebookBackup
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTimeOffset LastUpdatedUtc { get; set; }
    public bool IsPasswordProtected { get; set; }
    public long ProtectionChangedTicks { get; set; }
    public long TitleChangedTicks { get; set; }
    public int SortOrder { get; set; }

    /// <summary>Live entries only; <see cref="ChatMessage.DeletedAt"/> is cleared on import.</summary>
    public List<ChatMessage> Entries { get; set; } = [];

    /// <summary>Earlier versions kept for human recovery. Not imported by restore.</summary>
    public List<EarlierVersionBackup> EarlierVersions { get; set; } = [];
}

public sealed class NoteBlobBackup
{
    public string Hash { get; set; } = "";
    public string ContentType { get; set; } = "application/octet-stream";
    public long Size { get; set; }

    /// <summary>Relative to the notes section folder, e.g. media/images/&lt;hash&gt;.png.</summary>
    public string File { get; set; } = "";
}

public sealed class NoteAudioBackup
{
    public string ClipId { get; set; } = "";
    public string NotebookId { get; set; } = "";
    public string EntryId { get; set; } = "";
    public string ContentType { get; set; } = "audio/webm";
    public long DurationMs { get; set; }
    public long Size { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public string File { get; set; } = "";
    public List<NoteAudioCue>? Cues { get; set; }
}

public sealed class EarlierVersionBackup
{
    public string EntryId { get; set; } = "";
    public DateTime DetectedAtUtc { get; set; }
    public ChatMessage Message { get; set; } = new();
}
