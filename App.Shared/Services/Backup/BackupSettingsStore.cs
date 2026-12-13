using App.Core.Auth;
using App.Core.Backup;
using App.Core.Storage;
using App.Core.Sync;

namespace App.Shared.Services.Backup;

/// <summary>Device-local backup settings (per user, never synced).</summary>
public sealed class BackupSettingsStore
{
    public const string StorageKey = "app-backup-settings-v1";

    private readonly ISyncPreferencesStore _prefs;
    private readonly IAuthService _auth;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private BackupSettings? _cached;
    private bool _loaded;
    private string _userKey = "";

    public event Action? Changed;

    public BackupSettingsStore(ISyncPreferencesStore prefs, IAuthService auth)
    {
        _prefs = prefs ?? throw new ArgumentNullException(nameof(prefs));
        _auth = auth ?? throw new ArgumentNullException(nameof(auth));
    }

    public async Task<BackupSettings> LoadAsync(CancellationToken ct = default)
    {
        var userKey = StorageNamespace.GetPrefix(_auth);
        if (_loaded && _cached is not null && _userKey == userKey)
            return _cached.Clone();

        await _gate.WaitAsync(ct);
        try
        {
            if (_loaded && _cached is not null && _userKey == userKey)
                return _cached.Clone();

            var json = await _prefs.GetStringAsync(StorageKey, ct);
            _cached = BackupJson.Deserialize<BackupSettings>(json) ?? new BackupSettings();
            _cached.Sections ??= [];
            if (_cached.Sections.Count == 0)
                _cached.Sections = [BackupSection.Notes, BackupSection.Calendar];
            _cached.ItemIds ??= new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in _cached.ItemIds.Keys.ToList())
                _cached.ItemIds[key] ??= [];
            _cached.KeepRuns = Math.Clamp(_cached.KeepRuns, 1, 365);
            _userKey = userKey;
            _loaded = true;
            return _cached.Clone();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(BackupSettings settings, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var copy = settings.Clone();
            if (copy.Sections.Count == 0)
                copy.Sections = [BackupSection.Notes, BackupSection.Calendar];
            copy.KeepRuns = Math.Clamp(copy.KeepRuns, 1, 365);
            _cached = copy;
            _userKey = StorageNamespace.GetPrefix(_auth);
            _loaded = true;
            await _prefs.SetStringAsync(StorageKey, BackupJson.Serialize(_cached), ct);
        }
        finally
        {
            _gate.Release();
        }

        try { Changed?.Invoke(); }
        catch { /* listeners must not break settings persistence */ }
    }
}
