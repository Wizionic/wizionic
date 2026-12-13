using App.Core.Storage;

namespace App.Core.Backup;

/// <summary>Index for the chats section; each conversation has its own JSON file.</summary>
public sealed class ChatsBackupFile
{
    public string Schema { get; set; } = BackupSchema.Chats;
    public List<ChatBackupIndexEntry> Conversations { get; set; } = [];
    public int SkippedProtected { get; set; }
}

public sealed class ChatBackupIndexEntry
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTimeOffset LastUpdatedUtc { get; set; }
    public bool IsPasswordProtected { get; set; }
    public long ProtectionChangedTicks { get; set; }
    public bool IsPinned { get; set; }
    public long PinnedChangedTicks { get; set; }
    public int SortOrder { get; set; }
    public int MessageCount { get; set; }

    /// <summary>Relative to the chats section folder, e.g. conversations/&lt;slug&gt;/chat.json.</summary>
    public string File { get; set; } = "";
}

public sealed class ChatBackupConversation
{
    public string Schema { get; set; } = BackupSchema.Chats;
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTimeOffset LastUpdatedUtc { get; set; }
    public bool IsPasswordProtected { get; set; }
    public long ProtectionChangedTicks { get; set; }
    public bool IsPinned { get; set; }
    public long PinnedChangedTicks { get; set; }
    public int SortOrder { get; set; }
    public List<ChatMessage> Messages { get; set; } = [];

    /// <summary>Attachment bytes live in separate files; these entries put them back on restore.</summary>
    public List<ChatBackupAttachmentFile> AttachmentFiles { get; set; } = [];
}

public sealed class ChatBackupAttachmentFile
{
    public int MessageIndex { get; set; }
    public int AttachmentIndex { get; set; }
    public string File { get; set; } = "";
}
