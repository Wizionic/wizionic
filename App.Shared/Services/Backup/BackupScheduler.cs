using App.Core.Auth;
using App.Core.Backup;
using Microsoft.Extensions.DependencyInjection;

namespace App.Shared.Services.Backup;

/// <summary>
/// Process-level automatic backup trigger. Best effort while the app runs; a missed
/// daily/weekly run is caught up on the next tick after launch. No model is involved.
/// </summary>
public sealed class BackupScheduler
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(60);

    private readonly BackupSettingsStore _settings;
    private readonly BackupStatusStore _status;
    private readonly IServiceScopeFactory _scopes;
    private readonly IAuthService _auth;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTimeOffset _lastCheck = DateTimeOffset.MinValue;

    public event Action? Changed;

    public BackupScheduler(
        BackupSettingsStore settings,
        BackupStatusStore status,
        IServiceScopeFactory scopes,
        IAuthService auth)
    {
        _settings = settings;
        _status = status;
        _scopes = scopes;
        _auth = auth;
    }

    public bool IsRunning => _status.Current.IsRunning;

    public async Task TickAsync(CancellationToken ct = default)
    {
        var now = DateTimeOffset.Now;
        if (now - _lastCheck < CheckInterval)
            return;
        _lastCheck = now;

        if (!_auth.IsAuthenticated)
            return;

        var settings = await _settings.LoadAsync(ct);
        if (settings.Schedule == BackupScheduleKind.Manual)
            return;
        if (string.IsNullOrWhiteSpace(settings.DestinationRoot))
            return;

        var status = await _status.LoadAsync(ct);
        if (status.IsRunning || !BackupSchedule.IsDue(settings, status, now))
            return;

        if (!await _gate.WaitAsync(0, ct))
            return;

        _ = RunAsync(settings, ct);
    }

    private async Task RunAsync(BackupSettings settings, CancellationToken ct)
    {
        await _status.SetRunningAsync(true);
        RaiseChanged();

        try
        {
            using var scope = _scopes.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IBackupService>();
            var itemIds = settings.ItemIds
                .Where(kv => kv.Value.Count > 0)
                .ToDictionary(
                    kv => kv.Key,
                    kv => (IReadOnlySet<string>)new HashSet<string>(kv.Value, StringComparer.OrdinalIgnoreCase),
                    StringComparer.OrdinalIgnoreCase);
            await service.CreateBackupAsync(
                new BackupRequest(
                    settings.EffectiveSections,
                    "scheduled",
                    itemIds.Count == 0 ? null : itemIds),
                progress: null,
                ct);
        }
        catch (OperationCanceledException)
        {
            var status = await _status.LoadAsync(CancellationToken.None);
            status.IsRunning = false;
            status.LastStatus = BackupRunStatuses.Partial;
            status.LastError = "Backup canceled.";
            await _status.SaveAsync(status, CancellationToken.None);
        }
        catch (Exception ex)
        {
            var status = await _status.LoadAsync(CancellationToken.None);
            status.IsRunning = false;
            status.LastRunUtc = DateTimeOffset.UtcNow;
            status.LastStatus = BackupRunStatuses.Failed;
            status.LastError = ex.Message;
            await _status.SaveAsync(status, CancellationToken.None);
        }
        finally
        {
            await _status.SetRunningAsync(false);
            _gate.Release();
            RaiseChanged();
        }
    }

    private void RaiseChanged()
    {
        try { Changed?.Invoke(); }
        catch { /* listeners must not break the scheduler */ }
    }
}
