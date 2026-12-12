using App.Core.Storage;

namespace App.Core.Backup;

/// <summary>Canonical, lossless calendar section file.</summary>
public sealed class CalendarBackupFile
{
    public string Schema { get; set; } = BackupSchema.Calendar;
    public List<LocalCalendar> Calendars { get; set; } = [];
    public List<CalendarEvent> Events { get; set; } = [];

    /// <summary>Subscribed feeds are restored by URL; their cached events are not copied.</summary>
    public int SkippedSubscribedEventCount { get; set; }
}
