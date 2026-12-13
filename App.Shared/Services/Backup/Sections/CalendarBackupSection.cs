using System.Globalization;
using System.Text;
using App.Core.Backup;
using App.Core.Storage;

namespace App.Shared.Services.Backup.Sections;

/// <summary>Calendar: lossless calendars/events, readable agenda, and importable .ics copies.</summary>
public sealed class CalendarBackupSection : IBackupSectionHandler
{
    private readonly ICalendarStore _store;
    private readonly ICalendarSyncBridge? _sync;

    public CalendarBackupSection(ICalendarStore store, ICalendarSyncBridge? sync = null)
    {
        _store = store;
        _sync = sync;
    }

    public BackupSection Section => BackupSection.Calendar;
    public string Id => "calendar";
    public bool IsSupported => true;

    public async Task<IReadOnlyList<BackupItemInfo>> ListItemsAsync(CancellationToken ct = default)
    {
        var calendars = await _store.LoadCalendarsAsync(ct);
        return calendars
            .Where(c => IsRestorableCalendar(c))
            .Select(c => new BackupItemInfo(c.Id, c.Name, c.IsSubscribed ? "subscribed" : null))
            .ToList();
    }

    public async Task<IReadOnlyList<BackupItemInfo>> ListBackupItemsAsync(
        BackupSectionContext context,
        CancellationToken ct = default)
    {
        var file = await ReadCalendarFileAsync(context, ct);
        return file.Calendars
            .Where(IsRestorableCalendar)
            .Select(c => new BackupItemInfo(c.Id, c.Name, c.IsSubscribed ? "subscribed" : null))
            .ToList();
    }

    public async Task<BackupSectionExport> ExportAsync(BackupSectionContext context, CancellationToken ct = default)
    {
        var calendars = (await _store.LoadCalendarsAsync(ct))
            .Where(c => !c.IsWorkflowCalendar &&
                        !string.Equals(c.Id, CalendarConstants.WorkflowCalendarId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var file = new CalendarBackupFile();
        var icsNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var icsFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var icsErrors = new List<string>();
        var itemErrors = new List<string>();

        for (var i = 0; i < calendars.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var calendar = calendars[i];
            context.Report("calendar", i, calendars.Count);

            if (!context.IsItemSelected(calendar.Id))
                continue;

            List<CalendarEvent> events;
            try
            {
                events = (await _store.LoadEventsForCalendarAsync(calendar.Id, ct))
                    .Where(e => e.DeletedAt is null && string.IsNullOrWhiteSpace(e.WorkflowId))
                    .OrderBy(e => e.StartUtc)
                    .ToList();
            }
            catch (Exception ex)
            {
                itemErrors.Add($"{calendar.Name}: {ex.Message}");
                events = [];
            }

            file.Calendars.Add(calendar);
            if (calendar.IsSubscribed)
                file.SkippedSubscribedEventCount += events.Count;
            else
                file.Events.AddRange(events);

            try
            {
                var ics = CalendarIcs.ExportCalendar(calendar, events);
                var baseName = BackupPaths.SafeFileSegment(calendar.Name);
                var name = BackupPaths.UniqueName(baseName, n => icsNames.Contains(n));
                icsNames.Add(name);
                await context.WriteTextAsync(name + ".ics", ics, ct);
                icsFiles[calendar.Id] = name + ".ics";
            }
            catch (Exception ex)
            {
                icsErrors.Add($"{calendar.Name}: {ex.Message}");
            }
        }

        await context.WriteTextAsync("calendars.json", BackupJson.Serialize(file), ct);
        await context.WriteTextAsync("index.html", BuildIndex(file, icsFiles), ct);

        context.Report("done", 1, 1);
        var notes = new List<string>();
        if (file.SkippedSubscribedEventCount > 0)
            notes.Add($"{file.SkippedSubscribedEventCount} subscribed event(s) are restored by re-fetching the feed.");
        if (icsErrors.Count > 0)
            notes.Add("Some .ics copies could not be written: " + string.Join("; ", icsErrors));
        if (itemErrors.Count > 0)
            notes.Add("Could not read: " + string.Join("; ", itemErrors));

        var count = file.Calendars.Count + file.Events.Count;
        return new BackupSectionExport(count, notes.Count == 0 ? null : string.Join(" ", notes));
    }

    public async Task<RestoreCounts> PreviewRestoreAsync(
        BackupSectionContext context,
        RestoreOptions options,
        CancellationToken ct = default)
    {
        var file = await ReadCalendarFileAsync(context, ct);
        var localCalendars = (await _store.LoadCalendarManifestEntriesAsync(ct: ct))
            .ToDictionary(e => e.Id, e => e, StringComparer.OrdinalIgnoreCase);
        var localEvents = (await _store.LoadEventManifestEntriesAsync(ct: ct))
            .ToDictionary(e => e.Id, e => e, StringComparer.OrdinalIgnoreCase);

        var added = 0;
        var existing = 0;
        var deleted = 0;
        var missingEvents = 0;

        foreach (var calendar in file.Calendars.Where(IsRestorableCalendar))
        {
            if (!context.IsItemSelected(calendar.Id))
                continue;

            if (localCalendars.TryGetValue(calendar.Id, out var local))
            {
                if (local.IsDeleted)
                    deleted++;
                else
                    existing++;
            }
            else
            {
                added++;
            }

            foreach (var evt in file.Events.Where(e => e.CalendarId == calendar.Id))
            {
                if (!localEvents.TryGetValue(evt.Id, out var localEvent) || localEvent.IsDeleted)
                    missingEvents++;
            }
        }

        return new RestoreCounts(added, existing, deleted, missingEvents, file.Calendars.Count);
    }

    public async Task<RestoreSectionResult> RestoreAsync(
        BackupSectionContext context,
        RestoreOptions options,
        CancellationToken ct = default)
    {
        var file = await ReadCalendarFileAsync(context, ct);
        var localCalendars = (await _store.LoadCalendarManifestEntriesAsync(ct: ct))
            .ToDictionary(e => e.Id, e => e, StringComparer.OrdinalIgnoreCase);
        var localEvents = (await _store.LoadEventManifestEntriesAsync(ct: ct))
            .ToDictionary(e => e.Id, e => e, StringComparer.OrdinalIgnoreCase);

        var imported = 0;
        var skipped = 0;
        var failed = 0;
        string? error = null;
        var now = DateTime.UtcNow;

        foreach (var calendar in file.Calendars.Where(IsRestorableCalendar))
        {
            ct.ThrowIfCancellationRequested();
            if (!context.IsItemSelected(calendar.Id))
                continue;

            try
            {
                localCalendars.TryGetValue(calendar.Id, out var local);
                var isDeleted = local?.IsDeleted == true;
                var isExisting = local is not null && !isDeleted;
                var asCopy = options.RestoreAsCopy && (isExisting || isDeleted);

                if (isDeleted && !options.RestoreDeleted)
                {
                    skipped += file.Events.Count(e => e.CalendarId == calendar.Id);
                    continue;
                }

                var id = asCopy ? "restored-" + Guid.NewGuid().ToString("N") : calendar.Id;
                var name = asCopy ? CopyTitle(calendar.Name) : calendar.Name;
                var overwrite = options.Mode == RestoreMode.Replace ||
                                asCopy ||
                                !isExisting ||
                                (isDeleted && options.RestoreDeleted);

                if (overwrite)
                {
                    await _store.CreateCalendarAsync(
                        id,
                        name,
                        calendar.Color,
                        calendar.Description,
                        ct,
                        isWorkflowCalendar: false);

                    await _store.ApplyRemoteCalendarMetaAsync(
                        id,
                        name,
                        calendar.Color,
                        calendar.IsVisible,
                        calendar.Description,
                        now.Ticks,
                        ct,
                        calendar.SubscriptionUrl,
                        calendar.RefreshIntervalMinutes);

                    if (_sync is not null)
                        _sync.ScheduleAutoSyncCalendarAfterLocalSave(id);
                }

                foreach (var evt in file.Events.Where(e => e.CalendarId == calendar.Id))
                {
                    localEvents.TryGetValue(evt.Id, out var localEvent);
                    var eventDeleted = localEvent?.IsDeleted == true;
                    var eventExists = localEvent is not null && !eventDeleted;
                    var eventCopy = options.RestoreAsCopy && (eventExists || eventDeleted);
                    if (eventExists && options.Mode == RestoreMode.Merge && !eventCopy)
                    {
                        skipped++;
                        continue;
                    }

                    var eventId = eventCopy ? Guid.NewGuid().ToString("N") : evt.Id;
                    var stored = evt with
                    {
                        Id = eventId,
                        CalendarId = id,
                        CreatedUtc = evt.CreatedUtc,
                        ModifiedUtc = now,
                        DeletedAt = null
                    };
                    await _store.UpsertEventAsync(stored, ct);
                    imported++;
                    if (_sync is not null)
                        _sync.ScheduleAutoSyncEventAfterLocalSave(id, eventId);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                failed++;
                error = AppendError(error, $"{calendar.Name}: {ex.Message}");
            }
        }

        return new RestoreSectionResult(Id, imported, skipped, failed, error);
    }

    private static async Task<CalendarBackupFile> ReadCalendarFileAsync(BackupSectionContext context, CancellationToken ct)
    {
        var json = await context.ReadTextAsync("calendars.json", ct);
        var file = BackupJson.Deserialize<CalendarBackupFile>(json)
                   ?? throw new InvalidDataException("calendar/calendars.json is missing or invalid.");
        if (!string.IsNullOrWhiteSpace(file.Schema) &&
            !file.Schema.StartsWith("wizionic.backup.calendar/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unsupported calendar backup schema: " + file.Schema);
        file.Calendars ??= [];
        file.Events ??= [];
        return file;
    }

    private static string BuildIndex(CalendarBackupFile file, IReadOnlyDictionary<string, string> icsFiles)
    {
        var body = new StringBuilder();
        if (file.SkippedSubscribedEventCount > 0)
        {
            body.Append("<p class=\"warning\">")
                .Append(file.SkippedSubscribedEventCount)
                .AppendLine(" event(s) from subscribed feeds are not copied; restoring the calendar keeps its feed URL and refetches them.</p>");
        }

        if (file.Calendars.Count == 0)
        {
            body.AppendLine("<p class=\"muted\">No calendars were included in this backup.</p>");
            return BackupHtml.Page("Calendar", body.ToString(), "0 calendars");
        }

        body.AppendLine("<h2>Calendars</h2><ul class=\"toc\">");
        foreach (var calendar in file.Calendars)
        {
            var count = file.Events.Count(e => e.CalendarId == calendar.Id);
            body.Append("<li><span style=\"color:").Append(BackupHtml.Encode(calendar.Color))
                .Append("\">&#9679;</span> ").Append(BackupHtml.Encode(calendar.Name))
                .Append(" <span class=\"muted\">(").Append(count).Append(" events");
            if (calendar.IsSubscribed)
                body.Append(", subscribed feed");
            body.Append(")</span>");
            if (icsFiles.TryGetValue(calendar.Id, out var ics))
                body.Append(" · <a href=\"").Append(BackupHtml.Encode(ics)).Append("\">.ics</a>");
            body.AppendLine("</li>");
        }
        body.AppendLine("</ul>");

        var upcoming = file.Events
            .Where(e => !e.DeletedAt.HasValue)
            .OrderBy(e => e.StartUtc)
            .ToList();
        var grouped = upcoming.GroupBy(e => e.StartUtc.ToLocalTime().Date);
        foreach (var day in grouped)
        {
            body.Append("<h2>").Append(BackupHtml.Encode(day.Key.ToString("dddd, MMMM d, yyyy", CultureInfo.InvariantCulture)))
                .AppendLine("</h2>");
            body.AppendLine("<table><tr><th>Time</th><th>Event</th><th>Calendar</th><th>Details</th></tr>");
            foreach (var evt in day)
            {
                var calendar = file.Calendars.FirstOrDefault(c => c.Id == evt.CalendarId);
                var time = evt.IsAllDay
                    ? "All day"
                    : evt.StartUtc.ToLocalTime().ToString("HH:mm") + "–" + evt.EndUtc.ToLocalTime().ToString("HH:mm");
                body.Append("<tr><td>").Append(BackupHtml.Encode(time))
                    .Append("</td><td><strong>").Append(BackupHtml.Encode(evt.Summary))
                    .Append("</strong>");
                if (!string.IsNullOrWhiteSpace(evt.RRule))
                    body.Append("<div class=\"meta\">Repeats: ").Append(BackupHtml.Encode(evt.RRule)).Append("</div>");
                body.Append("</td><td>").Append(BackupHtml.Encode(calendar?.Name ?? ""))
                    .Append("</td><td>");
                if (!string.IsNullOrWhiteSpace(evt.Location))
                    body.Append(BackupHtml.Encode(evt.Location)).Append("<br>");
                if (!string.IsNullOrWhiteSpace(evt.Description))
                    body.Append(BackupHtml.Encode(evt.Description));
                body.AppendLine("</td></tr>");
            }
            body.AppendLine("</table>");
        }

        if (upcoming.Count == 0)
            body.AppendLine("<p class=\"muted\">No events were included in this backup.</p>");

        return BackupHtml.Page(
            "Calendar",
            body.ToString(),
            $"{file.Calendars.Count} calendar{(file.Calendars.Count == 1 ? "" : "s")} · {file.Events.Count} events");
    }

    private static string CopyTitle(string? name)
    {
        var title = string.IsNullOrWhiteSpace(name) ? "Calendar" : name.Trim();
        return $"{title} (restored {DateTime.Now:yyyy-MM-dd})";
    }

    private static bool IsRestorableCalendar(LocalCalendar calendar) =>
        !calendar.IsWorkflowCalendar &&
        !string.Equals(calendar.Id, CalendarConstants.WorkflowCalendarId, StringComparison.OrdinalIgnoreCase);

    private static string? AppendError(string? current, string next) =>
        string.IsNullOrWhiteSpace(current) ? next : current + "; " + next;
}
