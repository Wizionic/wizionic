namespace App.Core.Backup;

public interface IBackupService
{
    bool IsSupported { get; }

    Task<BackupSettings> GetSettingsAsync(CancellationToken ct = default);
    Task SaveSettingsAsync(BackupSettings settings, CancellationToken ct = default);
    Task<BackupStatus> GetStatusAsync(CancellationToken ct = default);

    Task<BackupRunSummary> CreateBackupAsync(
        BackupRequest request,
        IProgress<BackupProgress>? progress = null,
        CancellationToken ct = default);

    Task<IReadOnlyList<BackupItemInfo>> ListItemsAsync(
        BackupSection section,
        CancellationToken ct = default);

    Task<IReadOnlyList<BackupItemInfo>> ListBackupItemsAsync(
        string runFolder,
        BackupSection section,
        CancellationToken ct = default);

    Task<IReadOnlyList<BackupRunSummary>> ListBackupsAsync(CancellationToken ct = default);

    Task<BackupInspection> InspectAsync(string runFolder, CancellationToken ct = default);

    Task<BackupVerificationResult> VerifyBackupAsync(
        string runFolder,
        IProgress<BackupProgress>? progress = null,
        CancellationToken ct = default);

    Task<RestorePreview> PreviewRestoreAsync(
        string runFolder,
        RestoreOptions options,
        CancellationToken ct = default);

    Task<RestoreResult> RestoreAsync(
        string runFolder,
        RestoreOptions options,
        IProgress<BackupProgress>? progress = null,
        CancellationToken ct = default);

    Task RevealAsync(string fullPath, CancellationToken ct = default);

    /// <summary>Delete one backup run from disk. Only a valid run under the configured root is allowed.</summary>
    Task DeleteBackupAsync(string runFolder, CancellationToken ct = default);

    /// <summary>Create a .zip or passphrase-encrypted .wzb archive next to a run.</summary>
    Task<string> CreateArchiveAsync(
        string runFolder,
        string? passphrase,
        IProgress<BackupProgress>? progress = null,
        CancellationToken ct = default);

    /// <summary>Extract a backup archive to a temporary folder and return the run folder.</summary>
    Task<string> ExtractArchiveAsync(
        string archivePath,
        string? passphrase,
        CancellationToken ct = default);

    Task DeleteTempDirectoryAsync(string fullPath, CancellationToken ct = default);
}

/// <summary>Browser/host placeholder; the Backup page explains that desktop is required.</summary>
public sealed class UnsupportedBackupService : IBackupService
{
    public static UnsupportedBackupService Instance { get; } = new();

    public bool IsSupported => false;

    public Task<BackupSettings> GetSettingsAsync(CancellationToken ct = default) =>
        Task.FromResult(new BackupSettings());

    public Task SaveSettingsAsync(BackupSettings settings, CancellationToken ct = default) =>
        throw new NotSupportedException("Backup is available in the desktop app.");

    public Task<BackupStatus> GetStatusAsync(CancellationToken ct = default) =>
        Task.FromResult(new BackupStatus());

    public Task<BackupRunSummary> CreateBackupAsync(
        BackupRequest request,
        IProgress<BackupProgress>? progress = null,
        CancellationToken ct = default) =>
        throw new NotSupportedException("Backup is available in the desktop app.");

    public Task<IReadOnlyList<BackupItemInfo>> ListItemsAsync(
        BackupSection section,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<BackupItemInfo>>([]);

    public Task<IReadOnlyList<BackupItemInfo>> ListBackupItemsAsync(
        string runFolder,
        BackupSection section,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<BackupItemInfo>>([]);

    public Task<IReadOnlyList<BackupRunSummary>> ListBackupsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<BackupRunSummary>>([]);

    public Task<BackupInspection> InspectAsync(string runFolder, CancellationToken ct = default) =>
        throw new NotSupportedException("Backup is available in the desktop app.");

    public Task<BackupVerificationResult> VerifyBackupAsync(
        string runFolder,
        IProgress<BackupProgress>? progress = null,
        CancellationToken ct = default) =>
        throw new NotSupportedException("Backup is available in the desktop app.");

    public Task<RestorePreview> PreviewRestoreAsync(
        string runFolder,
        RestoreOptions options,
        CancellationToken ct = default) =>
        throw new NotSupportedException("Backup is available in the desktop app.");

    public Task<RestoreResult> RestoreAsync(
        string runFolder,
        RestoreOptions options,
        IProgress<BackupProgress>? progress = null,
        CancellationToken ct = default) =>
        throw new NotSupportedException("Backup is available in the desktop app.");

    public Task RevealAsync(string fullPath, CancellationToken ct = default) => Task.CompletedTask;

    public Task DeleteBackupAsync(string runFolder, CancellationToken ct = default) =>
        throw new NotSupportedException("Backup is available in the desktop app.");

    public Task<string> CreateArchiveAsync(
        string runFolder,
        string? passphrase,
        IProgress<BackupProgress>? progress = null,
        CancellationToken ct = default) =>
        throw new NotSupportedException("Backup is available in the desktop app.");

    public Task<string> ExtractArchiveAsync(
        string archivePath,
        string? passphrase,
        CancellationToken ct = default) =>
        throw new NotSupportedException("Backup is available in the desktop app.");

    public Task DeleteTempDirectoryAsync(string fullPath, CancellationToken ct = default) =>
        Task.CompletedTask;
}
