namespace App.Core.Storage;

/// <summary>
/// Navigation labels for the virtual media views of the Creations albums.
/// </summary>
public static class ChatVirtualMediaKinds
{
    public const string Video = "video";
    public const string Audio = "audio";
    public const string Model = "model";

    public static bool IsKnown(string? kind) =>
        kind is Video or Audio or Model;

    public static bool Matches(string kind, string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
            return false;
        return kind switch
        {
            Video => contentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase),
            Audio => contentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase),
            Model => contentType.StartsWith("model/", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }
}

/// <summary>
/// IDs for media attachments projected into the Videos / Audio / 3D Models views.
/// Format: <c>chat-media|{kind}|{convoId}|{messageItemId}|{attachmentOrdinal}</c>.
/// </summary>
public static class ChatVirtualMedia
{
    public const string Prefix = "chat-media|";

    public static string BuildId(string kind, string convoId, string itemId, int ordinal) =>
        $"{Prefix}{kind}|{convoId}|{itemId}|{ordinal}";

    public static bool IsId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && id.StartsWith(Prefix, StringComparison.Ordinal);

    public static bool TryParseId(string? id, out string kind, out string convoId, out string itemId, out int ordinal)
    {
        kind = "";
        convoId = "";
        itemId = "";
        ordinal = -1;
        if (string.IsNullOrWhiteSpace(id) || !id.StartsWith(Prefix, StringComparison.Ordinal))
            return false;

        var parts = id[Prefix.Length..].Split('|');
        if (parts.Length != 4 || !ChatVirtualMediaKinds.IsKnown(parts[0]))
            return false;
        if (!int.TryParse(parts[3], out ordinal) || ordinal < 0)
            return false;
        kind = parts[0];
        convoId = parts[1];
        itemId = parts[2];
        return !string.IsNullOrWhiteSpace(convoId) && !string.IsNullOrWhiteSpace(itemId);
    }
}
