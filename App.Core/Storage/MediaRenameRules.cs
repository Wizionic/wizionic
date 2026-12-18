namespace App.Core.Storage;

/// <summary>
/// Shared validation/normalization for renaming Creations and project-conflict media items.
/// </summary>
public static class MediaRenameRules
{
    public const int MaxLength = 240;

    /// <summary>
    /// Trims the proposed name, keeps the current extension when the user omitted one,
    /// and caps the final name at <see cref="MaxLength"/> characters without dropping the extension.
    /// Returns null when the name is empty.
    /// </summary>
    public static string? Normalize(string? proposed, string? currentName)
    {
        if (string.IsNullOrWhiteSpace(proposed))
            return null;

        var name = proposed.Trim();
        var currentExtension = ExtensionOrEmpty(currentName);
        if (currentExtension.Length > 0 && ExtensionOrEmpty(name).Length == 0)
            name += currentExtension;

        if (name.Length > MaxLength)
        {
            var extension = ExtensionOrEmpty(name);
            if (extension.Length >= MaxLength)
                return name[..MaxLength];
            name = name[..(MaxLength - extension.Length)].TrimEnd() + extension;
        }

        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    private static string ExtensionOrEmpty(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "";
        try
        {
            return Path.GetExtension(name.Trim()) ?? "";
        }
        catch
        {
            return "";
        }
    }
}
