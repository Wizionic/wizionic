using App.Core.Auth;
using App.Core.Backup;
using App.Core.Storage;
using App.Core.Sync;

namespace App.Shared.Services.Backup;

/// <summary>Last backup result, retained across restarts.</summary>
public sealed class BackupStatusStore
{
    public const string StorageKey = "app-backup-status-v1";

    private readonly ISyncPreferencesStore _prefs;
    private readonly IAuthService _auth;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private BackupStatus _current = new();
    private bool _loaded;
    private string _userKey = "";

    public event Action? Changed;

    public BackupStatusStore(ISyncPreferencesStore prefs, IAuthService auth)
    {
        _prefs = prefs ?? throw new ArgumentNullException(nameof(prefs));
        _auth = auth ?? throw new ArgumentNullException(nameof(auth));
    }

    public BackupStatus Current => _current;

    public async Task<BackupStatus> LoadAsync(CancellationToken ct = default)
    {
        var userKey = StorageNamespace.GetPrefix(_auth);
        if (_loaded && _userKey == userKey)
            return _current;

        await _gate.WaitAsync(ct);
        try
        {
            if (_loaded && _userKey == userKey)
                return _current;

            var json = await _prefs.GetStringAsync(StorageKey, ct);
            _current = BackupJson.Deserialize<BackupStatus>(json) ?? new BackupStatus();
            _current.IsRunning = false;
            _userKey = userKey;
            _loaded = true;
            return _current;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(BackupStatus status, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            _current = status;
            _userKey = StorageNamespace.GetPrefix(_auth);
            _loaded = true;
            await _prefs.SetStringAsync(StorageKey, BackupJson.Serialize(_current), ct);
        }
        finally
        {
            _gate.Release();
        }

        try { Changed?.Invoke(); }
        catch { /* listeners must not break status persistence */ }
    }

    public Task SetRunningAsync(bool running)
    {
        _current.IsRunning = running;
        try { Changed?.Invoke(); }
        catch { /* listeners must not break the scheduler */ }
        return Task.CompletedTask;
    }
}
