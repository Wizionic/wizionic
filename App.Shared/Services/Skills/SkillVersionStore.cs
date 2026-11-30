using System.Text.Json;
using App.Core.Skills;
using App.Core.Sync;

namespace App.Shared.Services.Skills;

/// <summary>
/// In-memory skill version history with JSON load/save hooks for platform stores.
/// Local-only: the live <see cref="SkillRecord"/> syncs, versions do not.
/// </summary>
public abstract class SkillVersionStoreBase : ISkillVersionStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    private readonly List<SkillVersion> _versions = new();
    private readonly object _lock = new();

    public event Action? Changed;

    public virtual async Task LoadAsync(CancellationToken ct = default)
    {
        var json = await ReadJsonAsync(ct);
        lock (_lock)
        {
            _versions.Clear();
            if (string.IsNullOrWhiteSpace(json))
                return;

            try
            {
                var list = JsonSerializer.Deserialize<List<SkillVersion>>(json, JsonOpts);
                if (list is not null)
                    _versions.AddRange(list.Where(v => !string.IsNullOrWhiteSpace(v.SkillId)));
            }
            catch
            {
                // corrupt → start empty
            }
        }
    }

    public IReadOnlyList<SkillVersion> List(string skillId)
    {
        if (string.IsNullOrWhiteSpace(skillId))
            return Array.Empty<SkillVersion>();

        lock (_lock)
        {
            return _versions
                .Where(v => v.SkillId.Equals(skillId, StringComparison.OrdinalIgnoreCase))
                .OrderBy(v => v.Revision)
                .ToList();
        }
    }

    public IReadOnlyList<SkillVersion> ListAll()
    {
        lock (_lock)
            return _versions.OrderBy(v => v.CreatedAtUtc).ToList();
    }

    public SkillVersion? Get(string versionId)
    {
        if (string.IsNullOrWhiteSpace(versionId))
            return null;

        lock (_lock)
        {
            return _versions.FirstOrDefault(v =>
                v.Id.Equals(versionId, StringComparison.OrdinalIgnoreCase));
        }
    }

    public async Task AddAsync(SkillVersion version, CancellationToken ct = default)
    {
        if (version is null || string.IsNullOrWhiteSpace(version.SkillId))
            return;

        lock (_lock)
        {
            _versions.RemoveAll(v => v.Id.Equals(version.Id, StringComparison.OrdinalIgnoreCase));
            _versions.Add(version);
        }

        await PersistAsync(ct);
        Changed?.Invoke();
    }

    public async Task UpdateAsync(SkillVersion version, CancellationToken ct = default)
    {
        if (version is null || string.IsNullOrWhiteSpace(version.Id))
            return;

        lock (_lock)
        {
            var idx = _versions.FindIndex(v => v.Id.Equals(version.Id, StringComparison.OrdinalIgnoreCase));
            if (idx < 0)
                _versions.Add(version);
            else
                _versions[idx] = version;
        }

        await PersistAsync(ct);
        Changed?.Invoke();
    }

    public async Task ReplaceAllAsync(IEnumerable<SkillVersion> versions, CancellationToken ct = default)
    {
        lock (_lock)
        {
            _versions.Clear();
            foreach (var v in versions ?? Enumerable.Empty<SkillVersion>())
            {
                if (v is null || string.IsNullOrWhiteSpace(v.SkillId) || string.IsNullOrWhiteSpace(v.Markdown))
                    continue;
                _versions.Add(v);
            }
        }

        await PersistAsync(ct);
        Changed?.Invoke();
    }

    private async Task PersistAsync(CancellationToken ct)
    {
        string json;
        lock (_lock)
            json = JsonSerializer.Serialize(_versions, JsonOpts);
        await WriteJsonAsync(json, ct);
    }

    protected abstract Task<string?> ReadJsonAsync(CancellationToken ct);
    protected abstract Task WriteJsonAsync(string json, CancellationToken ct);
}

/// <summary>Version history backed by <see cref="ISyncPreferencesStore"/> (WASM and MAUI).</summary>
public sealed class PreferencesSkillVersionStore : SkillVersionStoreBase
{
    public const string StorageKey = "app-skill-versions-v1";

    private readonly ISyncPreferencesStore _prefs;

    public PreferencesSkillVersionStore(ISyncPreferencesStore prefs)
    {
        _prefs = prefs ?? throw new ArgumentNullException(nameof(prefs));
    }

    protected override Task<string?> ReadJsonAsync(CancellationToken ct) =>
        _prefs.GetStringAsync(StorageKey, ct);

    protected override Task WriteJsonAsync(string json, CancellationToken ct) =>
        _prefs.SetStringAsync(StorageKey, json, ct);
}

/// <summary>Host-side no-op (versions live on WASM/MAUI clients).</summary>
public sealed class NullSkillVersionStore : ISkillVersionStore
{
    public static readonly NullSkillVersionStore Instance = new();

    public event Action? Changed;

    public Task LoadAsync(CancellationToken ct = default) => Task.CompletedTask;
    public IReadOnlyList<SkillVersion> List(string skillId) => Array.Empty<SkillVersion>();
    public IReadOnlyList<SkillVersion> ListAll() => Array.Empty<SkillVersion>();
    public SkillVersion? Get(string versionId) => null;
    public Task AddAsync(SkillVersion version, CancellationToken ct = default) => Task.CompletedTask;
    public Task UpdateAsync(SkillVersion version, CancellationToken ct = default) => Task.CompletedTask;
    public Task ReplaceAllAsync(IEnumerable<SkillVersion> versions, CancellationToken ct = default) => Task.CompletedTask;
}
