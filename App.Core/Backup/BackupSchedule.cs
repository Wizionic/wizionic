namespace App.Core.Backup;

/// <summary>
/// Due/next-run math for the device-local backup schedule. All comparisons are
/// against the machine's local wall clock; the app runs only while the process is alive.
/// </summary>
public static class BackupSchedule
{
    public static bool IsDue(BackupSettings settings, BackupStatus status, DateTimeOffset now)
    {
        if (settings.Schedule == BackupScheduleKind.Manual)
            return false;

        var last = status.LastRunUtc;
        if (settings.Schedule == BackupScheduleKind.OnLaunch)
            return last is null || last.Value.ToLocalTime().Date < now.ToLocalTime().Date;

        var mostRecent = MostRecentOccurrence(settings, now);
        return last is null || last.Value < mostRecent;
    }

    public static DateTimeOffset? NextDue(BackupSettings settings, BackupStatus status, DateTimeOffset now)
    {
        if (settings.Schedule == BackupScheduleKind.Manual)
            return null;

        if (settings.Schedule == BackupScheduleKind.OnLaunch)
        {
            var tomorrow = now.ToLocalTime().Date.AddDays(1);
            return Local(tomorrow, TimeOnly.MinValue);
        }

        var next = NextOccurrence(settings, now);
        return next;
    }

    private static DateTimeOffset MostRecentOccurrence(BackupSettings settings, DateTimeOffset now)
    {
        var time = settings.GetTimeOnly();
        var localNow = now.ToLocalTime();

        if (settings.Schedule == BackupScheduleKind.Daily)
        {
            var today = Local(localNow.Date, time);
            return localNow >= today ? today : today.AddDays(-1);
        }

        var daysBack = ((int)localNow.DayOfWeek - (int)settings.WeeklyDay + 7) % 7;
        var candidate = Local(localNow.Date.AddDays(-daysBack), time);
        if (localNow < candidate)
            candidate = candidate.AddDays(-7);
        return candidate;
    }

    private static DateTimeOffset NextOccurrence(BackupSettings settings, DateTimeOffset now)
    {
        var time = settings.GetTimeOnly();
        var localNow = now.ToLocalTime();

        if (settings.Schedule == BackupScheduleKind.Daily)
        {
            var today = Local(localNow.Date, time);
            return localNow < today ? today : today.AddDays(1);
        }

        var daysAhead = ((int)settings.WeeklyDay - (int)localNow.DayOfWeek + 7) % 7;
        var candidate = Local(localNow.Date.AddDays(daysAhead), time);
        if (localNow >= candidate)
            candidate = candidate.AddDays(7);
        return candidate;
    }

    private static DateTimeOffset Local(DateTime date, TimeOnly time)
    {
        var local = DateTime.SpecifyKind(date.Date + time.ToTimeSpan(), DateTimeKind.Unspecified);
        return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
    }
}
