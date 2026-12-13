namespace App.Core.Backup;

/// <summary>How automatic backups are scheduled. <see cref="Manual"/> means no automatic runs.</summary>
public enum BackupScheduleKind
{
    Manual = 0,
    OnLaunch = 1,
    Daily = 2,
    Weekly = 3
}

/// <summary>Device-local backup configuration. Never synced.</summary>
public sealed class BackupSettings
{
    /// <summary>Folder the user picked. Backup runs are created inside it.</summary>
    public string? DestinationRoot { get; set; }

    public BackupScheduleKind Schedule { get; set; } = BackupScheduleKind.Manual;

    /// <summary>Local wall-clock time, HH:mm. Used by Daily and Weekly.</summary>
    public string TimeOfDay { get; set; } = "02:00";

    public DayOfWeek WeeklyDay { get; set; } = DayOfWeek.Sunday;

    /// <summary>Successful run folders to keep. Clamped to 1..365.</summary>
    public int KeepRuns { get; set; } = 7;

    /// <summary>Include password-protected notebooks, chats, and Creations albums. The backup itself is plaintext.</summary>
    public bool IncludeProtected { get; set; } = true;

    /// <summary>Sections selected for the next manual/scheduled run.</summary>
    public List<BackupSection> Sections { get; set; } = [BackupSection.Notes, BackupSection.Calendar];

    /// <summary>Optional per-section item ids. Empty/missing means all items in that section.</summary>
    public Dictionary<string, List<string>> ItemIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<BackupSection> EffectiveSections =>
        Sections is { Count: > 0 } ? Sections : [BackupSection.Notes, BackupSection.Calendar];

    public (int Hour, int Minute) GetTimeOfDay()
    {
        if (TimeOnly.TryParse(TimeOfDay, out var time))
            return (time.Hour, time.Minute);
        return (2, 0);
    }

    public TimeOnly GetTimeOnly() => new(GetTimeOfDay().Hour, GetTimeOfDay().Minute);

    public int GetKeepRuns() => Math.Clamp(KeepRuns, 1, 365);

    public BackupSettings Clone() => new()
    {
        DestinationRoot = DestinationRoot,
        Schedule = Schedule,
        TimeOfDay = TimeOfDay,
        WeeklyDay = WeeklyDay,
        KeepRuns = KeepRuns,
        IncludeProtected = IncludeProtected,
        Sections = Sections?.ToList() ?? [],
        ItemIds = ItemIds is null
            ? new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, List<string>>(
                ItemIds.ToDictionary(kv => kv.Key, kv => kv.Value?.ToList() ?? new List<string>(), StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase)
    };
}
