using System.Globalization;

namespace App.Core.Storage;

/// <summary>
/// Parses stored sync timestamps as UTC regardless of the host timezone.
/// Plain <see cref="DateTime.Parse(string)"/> returns a local-time value, and a browser
/// runtime reporting UTC versus a native client reporting local time then differ by the
/// timezone offset — which made calendars look four hours out of date on every manifest.
/// </summary>
public static class SyncTime
{
    /// <summary>
    /// Parses a stored timestamp and always returns UTC. Offset-bearing values ("Z" or
    /// "+hh:mm") are normalised; a value with no zone is assumed to be UTC. Unparseable
    /// values fall back to the epoch so one bad row cannot break a whole sync manifest.
    /// </summary>
    public static DateTime ParseUtc(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return DateTime.UnixEpoch;

        if (!DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
            return DateTime.UnixEpoch;

        return parsed.Kind switch
        {
            DateTimeKind.Utc => parsed,
            DateTimeKind.Local => parsed.ToUniversalTime(),
            _ => DateTime.SpecifyKind(parsed, DateTimeKind.Utc)
        };
    }

    public static long ParseUtcTicks(string? value) => ParseUtc(value).Ticks;
}
