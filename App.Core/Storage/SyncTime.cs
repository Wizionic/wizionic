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
    public static DateTime ParseUtc(string value) =>
        DateTime.Parse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind | DateTimeStyles.AdjustToUniversal);

    public static long ParseUtcTicks(string value) => ParseUtc(value).Ticks;
}
