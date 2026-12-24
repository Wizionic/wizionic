using App.Core.Auth;
using App.Core.Memory;
using App.Core.Storage;
using App.Core.Sync;
using Microsoft.Extensions.DependencyInjection;

namespace App.Shared.Services.Memory;

/// <summary>
/// Encrypted, per-record memory storage built on the same versioned document backend as
/// project records. Memory entries are independent records (<c>mem:&lt;id&gt;</c>) so they
/// sync with per-record revisions and tombstones instead of a full-replace settings blob.
/// Vectors live in local-only <c>:index</c> cache records and are never synced.
/// </summary>
public sealed class MemoryStore : IMemoryStore
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IServiceProvider _services;
    private readonly IAuthService _auth;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, (string Revision, MemoryEntry Entry)> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MemoryVector> _vectors = new(StringComparer.Ordinal);
    private string? _prefix;

    public MemoryStore(IServiceScopeFactory scopeFactory, IServiceProvider services, IAuthService auth)
    {
        _scopeFactory = scopeFactory;
        _services = services;
        _auth = auth;
    }

    public event Action? Changed;

    private void EnsurePrefix()
    {
        var prefix = StorageNamespace.GetPrefix(_auth);
        if (string.Equals(prefix, _prefix, StringComparison.Ordinal)) return;
        _entries.Clear();
        _vectors.Clear();
        _prefix = prefix;
    }

    private static bool IsEntryRow(LibraryDocument row) =>
        ProjectStore.IsMemory(row.Id) &&
        !ProjectStore.IsCache(row.Id) &&
        MemoryIds.IsMemoryId(row.Id);

    public async Task<List<MemoryEntry>> LoadAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            EnsurePrefix();
            using var scope = _scopeFactory.CreateScope();
            var projects = scope.ServiceProvider.GetRequiredService<ProjectStore>();
            var rows = await projects.IndexAsync();
            var live = rows.Where(r => IsEntryRow(r) && !ProjectStore.Deleted(r)).ToList();
            var liveIds = live.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);

            foreach (var stale in _entries.Keys.Where(k => !liveIds.Contains(k)).ToList())
                _entries.Remove(stale);

            foreach (var row in live)
            {
                ct.ThrowIfCancellationRequested();
                if (_entries.TryGetValue(row.Id, out var cached) &&
                    string.Equals(cached.Revision, row.Source, StringComparison.Ordinal))
                    continue;

                try
                {
                    var entry = await projects.ReadAsync<MemoryEntry>(row.Id);
                    if (entry is null || !MemoryIds.IsMemoryId(entry.Id))
                    {
                        _entries.Remove(row.Id);
                        continue;
                    }
                    _entries[row.Id] = (row.Source ?? "", entry);
                }
                catch
                {
                    // Corrupt/undecryptable record: omit it rather than break chat.
                    _entries.Remove(row.Id);
                }
            }

            return _entries.Values
                .Select(v => v.Entry)
                .OrderByDescending(e => e.UpdatedAtUtc)
                .ThenBy(e => e.Id, StringComparer.Ordinal)
                .ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<MemoryEntry?> GetAsync(string id, CancellationToken ct = default)
    {
        if (!MemoryIds.IsMemoryId(id)) return null;
        var all = await LoadAsync(ct);
        return all.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.Ordinal));
    }

    public async Task SaveAsync(MemoryEntry entry, CancellationToken ct = default)
    {
        if (entry is null || !MemoryIds.IsMemoryId(entry.Id))
            throw new ArgumentException("Invalid memory id.", nameof(entry));

        await _gate.WaitAsync(ct);
        try
        {
            EnsurePrefix();
            using var scope = _scopeFactory.CreateScope();
            var projects = scope.ServiceProvider.GetRequiredService<ProjectStore>();
            await projects.SaveAsync(entry.Id, "Memory", entry);
            _entries.Remove(entry.Id);
        }
        finally
        {
            _gate.Release();
        }

        ScheduleSync();
        Changed?.Invoke();
    }

    public async Task DeleteAsync(string id, CancellationToken ct = default)
    {
        if (!MemoryIds.IsMemoryId(id)) return;

        await _gate.WaitAsync(ct);
        try
        {
            EnsurePrefix();
            using var scope = _scopeFactory.CreateScope();
            var projects = scope.ServiceProvider.GetRequiredService<ProjectStore>();
            await projects.DeleteAsync(id);
            _entries.Remove(id);
            _vectors.Remove(id);
        }
        finally
        {
            _gate.Release();
        }

        ScheduleSync();
        Changed?.Invoke();
    }

    public async Task<MemoryVector?> LoadVectorAsync(string memoryId, CancellationToken ct = default)
    {
        if (!MemoryIds.IsMemoryId(memoryId)) return null;
        await _gate.WaitAsync(ct);
        try
        {
            EnsurePrefix();
            if (_vectors.TryGetValue(memoryId, out var cached)) return cached;

            using var scope = _scopeFactory.CreateScope();
            var projects = scope.ServiceProvider.GetRequiredService<ProjectStore>();
            var indexId = memoryId + ":index";
            var row = (await projects.IndexAsync()).FirstOrDefault(d => d.Id == indexId && !ProjectStore.Deleted(d));
            if (row is null) return null;
            try
            {
                var vector = await projects.ReadAsync<MemoryVector>(indexId);
                if (vector is null) return null;
                _vectors[memoryId] = vector;
                return vector;
            }
            catch
            {
                return null;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveVectorAsync(string memoryId, MemoryVector vector, CancellationToken ct = default)
    {
        if (!MemoryIds.IsMemoryId(memoryId) || vector is null) return;
        await _gate.WaitAsync(ct);
        try
        {
            EnsurePrefix();
            using var scope = _scopeFactory.CreateScope();
            var projects = scope.ServiceProvider.GetRequiredService<ProjectStore>();
            await projects.SaveAsync(memoryId + ":index", "Memory index", vector);
            _vectors[memoryId] = vector;
        }
        finally
        {
            _gate.Release();
        }
        // Vectors are local-only derived caches: no sync schedule and no Changed event.
    }

    private void ScheduleSync()
    {
        try { _services.GetService<ISyncService>()?.ScheduleProjectSync(); }
        catch { /* sync is optional (SSR / tests) */ }
    }
}
