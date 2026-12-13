namespace App.Core.Backup;

/// <summary>One independently backup/restore-able data area.</summary>
public enum BackupSection
{
    Notes = 0,
    Calendar = 1,
    Chats = 2,
    Creations = 3,
    Projects = 4,
    Skills = 5,
    Workflows = 6,
    Settings = 7,
    Browser = 8
}

/// <summary>Stable ids used in manifests and tool arguments.</summary>
public static class BackupSections
{
    public static string Id(BackupSection section) => section switch
    {
        BackupSection.Notes => "notes",
        BackupSection.Calendar => "calendar",
        BackupSection.Chats => "chats",
        BackupSection.Creations => "creations",
        BackupSection.Projects => "projects",
        BackupSection.Skills => "skills",
        BackupSection.Workflows => "workflows",
        BackupSection.Settings => "settings",
        BackupSection.Browser => "browser",
        _ => section.ToString().ToLowerInvariant()
    };

    public static string Title(BackupSection section) => section switch
    {
        BackupSection.Notes => "Notes",
        BackupSection.Calendar => "Calendar",
        BackupSection.Chats => "Chats",
        BackupSection.Creations => "Creations",
        BackupSection.Projects => "Projects",
        BackupSection.Skills => "Skills",
        BackupSection.Workflows => "Workflows",
        BackupSection.Settings => "Settings",
        BackupSection.Browser => "Browser",
        _ => section.ToString()
    };

    public static bool TryParse(string? value, out BackupSection section)
    {
        section = default;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var token = value.Trim();
        foreach (var candidate in Enum.GetValues<BackupSection>())
        {
            if (token.Equals(candidate.ToString(), StringComparison.OrdinalIgnoreCase) ||
                token.Equals(Id(candidate), StringComparison.OrdinalIgnoreCase))
            {
                section = candidate;
                return true;
            }
        }

        return false;
    }

    public static IReadOnlyList<BackupSection> ParseList(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return [];

        var list = new List<BackupSection>();
        foreach (var raw in value.Split(new[] { ',', ';', ' ', '\t', '\r', '\n' },
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (TryParse(raw, out var section) && !list.Contains(section))
                list.Add(section);
        }

        return list;
    }

    /// <summary>Sections implemented by this release.</summary>
    public static IReadOnlyList<BackupSection> Implemented { get; } =
    [
        BackupSection.Notes,
        BackupSection.Calendar,
        BackupSection.Chats,
        BackupSection.Creations,
        BackupSection.Projects,
        BackupSection.Skills,
        BackupSection.Workflows,
        BackupSection.Settings,
        BackupSection.Browser
    ];
}
