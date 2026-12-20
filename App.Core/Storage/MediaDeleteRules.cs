namespace App.Core.Storage;

/// <summary>
/// Pure rules for deleting a Creations item everywhere: which project links point at it
/// and the wording shown in the confirmation and result messages.
/// </summary>
public static class MediaDeleteRules
{
    public static bool MatchesProjectLink(
        bool chatBackedSource,
        string? sourceAlbumId,
        string sourceImageId,
        ProjectMediaLink? link)
    {
        if (link is null || string.IsNullOrWhiteSpace(sourceImageId))
            return false;

        if (!string.Equals(link.ImageId, sourceImageId, StringComparison.OrdinalIgnoreCase))
            return false;

        return chatBackedSource
            || string.Equals(link.AlbumId, sourceAlbumId ?? "", StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<string> ProjectsForLinks(IEnumerable<string> projectLinkIds) =>
        projectLinkIds
            .Select(ProjectStore.OwningProject)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static int CountProjects(IEnumerable<string> projectLinkIds) =>
        ProjectsForLinks(projectLinkIds).Count;

    public static string ConfirmTitle(bool chatBacked) =>
        chatBacked ? "Delete from chat" : "Delete file";

    public static string ConfirmationMessage(
        string? name,
        bool chatBacked,
        bool chatImagePointer)
    {
        var title = DisplayName(name);
        var message = chatBacked
            ? $"Remove “{title}” from its chat message? It will disappear from {(chatImagePointer ? "My Media" : "Creations")}."
            : $"Delete “{title}” from Creations?";
        return message + " It will also be removed from any project that links to it.";
    }

    public static string DeletedMessage(
        string? name,
        bool chatBacked,
        bool chatImagePointer,
        int removedProjectCount)
    {
        var title = DisplayName(name);
        var message = chatBacked
            ? $"Removed “{title}” from its chat message."
            : $"Deleted “{title}” from Creations.";
        if (removedProjectCount == 1)
            message += " Removed it from 1 project.";
        else if (removedProjectCount > 1)
            message += $" Removed it from {removedProjectCount} projects.";
        return message;
    }

    private static string DisplayName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? "this file" : name.Trim();
}
