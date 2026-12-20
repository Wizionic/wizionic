using App.Core.Auth;
using App.Core.Diagnostics;
using App.Core.Storage;
using System.Globalization;

namespace App.Maui.Services;

public sealed class MauiStorageQuotaService : IStorageQuotaService
{
    private const string PercentKey = "app-storage-quota-percent";
    private const string HardCapKey = "app-storage-quota-hard-cap";

    /// <summary>
    /// A snapshot is several full-table scans, so it is cached and reused by every save in the
    /// window. Deletes and compaction invalidate it explicitly.
    /// </summary>
    private static readonly TimeSpan SnapshotTtl = TimeSpan.FromSeconds(30);

    private readonly SqliteSettingsDatabase _settings;
    private readonly SqliteHistoryDatabase _history;
    private readonly IAuthService _auth;
    private readonly string _dataRoot;
    private readonly SemaphoreSlim _snapshotGate = new(1, 1);

    private SnapshotCache? _cache;
    private long _reservedBytes;

    public MauiStorageQuotaService(
        SqliteSettingsDatabase settings,
        SqliteHistoryDatabase history,
        IAuthService auth)
    {
        _settings = settings;
        _history = history;
        _auth = auth;
        _dataRoot = MauiAppData.Directory;
    }

    private sealed record SnapshotCache(StorageQuotaSnapshot Snapshot, DateTime AtUtc);

    private string PrefKey(string baseKey)
    {
        var ns = StorageNamespace.GetPrefix(_auth);
        return ns + baseKey;
    }

    public async Task<StorageQuotaSettings> GetSettingsAsync(CancellationToken ct = default)
    {
        double percent = 50;
        var p = await _settings.GetStringAsync(PrefKey(PercentKey), ct);
        if (double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            percent = Math.Clamp(v, 10, 90);

        long? hard = null;
        var h = await _settings.GetStringAsync(PrefKey(HardCapKey), ct);
        if (long.TryParse(h, out var hb) && hb > 0)
            hard = hb;

        return new StorageQuotaSettings(percent, hard);
    }

    public async Task SetSettingsAsync(StorageQuotaSettings settings, CancellationToken ct = default)
    {
        var percent = Math.Clamp(settings.PercentOfAvailable, 10, 90);
        await _settings.SetStringAsync(PrefKey(PercentKey), percent.ToString(CultureInfo.InvariantCulture), ct);
        await _settings.SetStringAsync(
            PrefKey(HardCapKey),
            settings.HardCapBytes is > 0 ? settings.HardCapBytes.Value.ToString(CultureInfo.InvariantCulture) : "",
            ct);
        InvalidateSnapshot();
    }

    public async Task<long> MeasureAppUsageBytesAsync(CancellationToken ct = default)
    {
        var snap = await GetSnapshotAsync(ct);
        return snap.AppUsageBytes;
    }

    public Task<StorageQuotaSnapshot> GetSnapshotAsync(CancellationToken ct = default)
    {
        var cached = _cache;
        if (cached is not null && DateTime.UtcNow - cached.AtUtc < SnapshotTtl)
            return Task.FromResult(cached.Snapshot);

        return RefreshSnapshotAsync(ct);
    }

    private async Task<StorageQuotaSnapshot> RefreshSnapshotAsync(CancellationToken ct)
    {
        await _snapshotGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var cached = _cache;
            if (cached is not null && DateTime.UtcNow - cached.AtUtc < SnapshotTtl)
                return cached.Snapshot;

            // Scanning every content table plus DriveInfo must not run on the UI thread.
            var snapshot = await MauiSqlite.OffUiThreadAsync(() => BuildSnapshotAsync(ct)).ConfigureAwait(false);
            _cache = new SnapshotCache(snapshot, DateTime.UtcNow);
            Interlocked.Exchange(ref _reservedBytes, 0);
            return snapshot;
        }
        finally
        {
            _snapshotGate.Release();
        }
    }

    private async Task<StorageQuotaSnapshot> BuildSnapshotAsync(CancellationToken ct)
    {
        using var trace = PerfTrace.Begin("storage.quota.snapshot");

        var settings = await GetSettingsAsync(ct);

        // One connection, one command: live encrypted payload sizes per area.
        var totals = await _history.ReadContentTotalsAsync(ct);
        var chat = totals.Conversations;
        var notes = totals.Notes;
        var gallery = totals.AlbumImages + totals.LegacyAlbums;
        var noteAudio = totals.NoteAudio;
        var documents = totals.Documents;

        // On-disk size of the app data DB only (not help_rag.db / other files under AppData).
        long dbBytes = 0;
        try
        {
            dbBytes = FileSizeIfExists(_history.DatabasePath)
                      + FileSizeIfExists(_history.DatabasePath + "-wal")
                      + FileSizeIfExists(_history.DatabasePath + "-shm");
        }
        catch { /* ignore */ }

        // "Used" on the Sync page is live encrypted content so deletes drop immediately.
        // OtherBytes is SQLite file overhead (WAL / freelist) until Compact.
        var contentSum = chat + notes + gallery + noteAudio + documents;
        var usage = contentSum;
        var other = Math.Max(0, dbBytes - contentSum);

        long free = 0;
        var source = "unknown";
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(_dataRoot));
            if (!string.IsNullOrEmpty(root))
            {
                free = new DriveInfo(root).AvailableFreeSpace;
                source = "disk-free";
            }
        }
        catch { /* ignore */ }

        if (free <= 0)
        {
            free = Math.Max(usage * 2, 2L * 1024 * 1024 * 1024);
            source = "unknown";
        }

        var limitFromPercent = (long)(free * (settings.PercentOfAvailable / 100.0));
        var limit = settings.HardCapBytes is > 0
            ? Math.Min(limitFromPercent, settings.HardCapBytes.Value)
            : limitFromPercent;

        return new StorageQuotaSnapshot(
            usage, free, Math.Max(limit, 0), source,
            chat, notes, gallery, other, noteAudio);
    }

    public async Task CompactAsync(CancellationToken ct = default)
    {
        // VACUUM rewrites the whole SQLite file; keep it off the UI dispatcher.
        await MauiSqlite.OffUiThreadAsync(async () =>
        {
            // Drop leftover whole-album blobs from the first gallery implementation.
            await _history.PurgeLegacyAlbumContentAsync(ct).ConfigureAwait(false);
            await _history.VacuumAsync(ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
        InvalidateSnapshot();
    }

    public async Task<bool> CanAcceptBytesAsync(long additionalBytes, CancellationToken ct = default)
    {
        if (additionalBytes <= 0) return true;

        var snap = await GetSnapshotAsync(ct);

        // The snapshot is cached, so count bytes accepted since it was taken.
        var used = snap.AppUsageBytes + Interlocked.Read(ref _reservedBytes) + additionalBytes;
        if (used > snap.EffectiveLimitBytes && _cache is not null && DateTime.UtcNow - _cache.AtUtc >= SnapshotTtl / 4)
        {
            // Close to the edge and working from an older snapshot: take a fresh reading.
            InvalidateSnapshot();
            snap = await GetSnapshotAsync(ct);
            used = snap.AppUsageBytes + Interlocked.Read(ref _reservedBytes) + additionalBytes;
        }

        if (used > snap.EffectiveLimitBytes)
            return false;

        Interlocked.Add(ref _reservedBytes, additionalBytes);
        return true;
    }

    /// <summary>Drop the cached snapshot (settings change, compact, or a caller that just deleted data).</summary>
    public void InvalidateSnapshot() => _cache = null;

    private static long FileSizeIfExists(string path)
    {
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : 0;
        }
        catch
        {
            return 0;
        }
    }
}
