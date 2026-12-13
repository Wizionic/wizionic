namespace App.Core.Backup;

/// <summary>
/// Root-scoped file access for backups. Implementations must reject relative paths
/// that escape the supplied root and must not expose arbitrary reads to the model.
/// </summary>
public interface IBackupFileSystem
{
    bool IsSupported { get; }

    /// <summary>Default destination suggestion, e.g. Documents/Wizionic Backups.</summary>
    string GetDefaultRoot();

    /// <summary>Show a native folder picker. Null when canceled or unsupported.</summary>
    Task<string?> PickFolderAsync(string? startingPath = null, CancellationToken ct = default);

    /// <summary>Show a native file picker for .zip / .wzb backups.</summary>
    Task<string?> PickArchiveAsync(string? startingPath = null, CancellationToken ct = default);

    bool IsAccessible(string path);

    /// <summary>Combine <paramref name="relativePath"/> under <paramref name="root"/>, rejecting escapes.</summary>
    string Combine(string root, string relativePath);

    Task CreateDirectoryAsync(string root, string relativePath, CancellationToken ct = default);
    Task DeleteDirectoryAsync(string root, string relativePath, CancellationToken ct = default);
    Task MoveDirectoryAsync(string root, string fromRelativePath, string toRelativePath, CancellationToken ct = default);
    Task<bool> DirectoryExistsAsync(string root, string relativePath, CancellationToken ct = default);
    Task<bool> FileExistsAsync(string root, string relativePath, CancellationToken ct = default);

    Task<IReadOnlyList<string>> ListDirectoriesAsync(string root, string relativePath, CancellationToken ct = default);
    Task<IReadOnlyList<string>> ListFilesAsync(string root, string relativePath, string searchPattern = "*", CancellationToken ct = default);

    Task WriteTextAsync(string root, string relativePath, string text, CancellationToken ct = default);
    Task WriteBytesAsync(string root, string relativePath, byte[] bytes, CancellationToken ct = default);
    Task<string?> ReadTextAsync(string root, string relativePath, CancellationToken ct = default);
    Task<byte[]?> ReadBytesAsync(string root, string relativePath, CancellationToken ct = default);

    /// <summary>
    /// Reuse an identical file from an earlier run. Implementations should try a hardlink
    /// first, then fall back to a copy. Returns true when the destination was created.
    /// </summary>
    Task<bool> LinkOrCopyFileAsync(
        string sourceRoot,
        string sourceRelativePath,
        string destinationRoot,
        string destinationRelativePath,
        CancellationToken ct = default);

    /// <summary>Create a .zip (no passphrase) or passphrase-encrypted .wzb next to the run.</summary>
    Task<string> CreateArchiveAsync(
        string runFolderFullPath,
        string? passphrase,
        CancellationToken ct = default);

    /// <summary>Extract a .zip or .wzb into a temporary folder and return the run folder.</summary>
    Task<string> ExtractArchiveAsync(
        string archiveFullPath,
        string? passphrase,
        CancellationToken ct = default);

    /// <summary>Delete a temporary extraction folder created by <see cref="ExtractArchiveAsync"/>.</summary>
    Task DeleteTempDirectoryAsync(string fullPath, CancellationToken ct = default);

    /// <summary>Open the folder in the platform file manager.</summary>
    Task RevealAsync(string fullPath, CancellationToken ct = default);
}

/// <summary>No-op implementation for browser/host shells.</summary>
public sealed class UnsupportedBackupFileSystem : IBackupFileSystem
{
    public static UnsupportedBackupFileSystem Instance { get; } = new();

    public bool IsSupported => false;

    public string GetDefaultRoot() => "";

    public Task<string?> PickFolderAsync(string? startingPath = null, CancellationToken ct = default) =>
        Task.FromResult<string?>(null);

    public Task<string?> PickArchiveAsync(string? startingPath = null, CancellationToken ct = default) =>
        Task.FromResult<string?>(null);

    public bool IsAccessible(string path) => false;

    public string Combine(string root, string relativePath) => relativePath;

    public Task CreateDirectoryAsync(string root, string relativePath, CancellationToken ct = default) =>
        Task.CompletedTask;

    public Task DeleteDirectoryAsync(string root, string relativePath, CancellationToken ct = default) =>
        Task.CompletedTask;

    public Task MoveDirectoryAsync(string root, string fromRelativePath, string toRelativePath, CancellationToken ct = default) =>
        Task.CompletedTask;

    public Task<bool> DirectoryExistsAsync(string root, string relativePath, CancellationToken ct = default) =>
        Task.FromResult(false);

    public Task<bool> FileExistsAsync(string root, string relativePath, CancellationToken ct = default) =>
        Task.FromResult(false);

    public Task<IReadOnlyList<string>> ListDirectoriesAsync(string root, string relativePath, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task<IReadOnlyList<string>> ListFilesAsync(string root, string relativePath, string searchPattern = "*", CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task WriteTextAsync(string root, string relativePath, string text, CancellationToken ct = default) =>
        throw new NotSupportedException("Backup files are not available in this shell.");

    public Task WriteBytesAsync(string root, string relativePath, byte[] bytes, CancellationToken ct = default) =>
        throw new NotSupportedException("Backup files are not available in this shell.");

    public Task<string?> ReadTextAsync(string root, string relativePath, CancellationToken ct = default) =>
        Task.FromResult<string?>(null);

    public Task<byte[]?> ReadBytesAsync(string root, string relativePath, CancellationToken ct = default) =>
        Task.FromResult<byte[]?>(null);

    public Task<bool> LinkOrCopyFileAsync(
        string sourceRoot,
        string sourceRelativePath,
        string destinationRoot,
        string destinationRelativePath,
        CancellationToken ct = default) =>
        Task.FromResult(false);

    public Task<string> CreateArchiveAsync(
        string runFolderFullPath,
        string? passphrase,
        CancellationToken ct = default) =>
        throw new NotSupportedException("Backup is available in the desktop app.");

    public Task<string> ExtractArchiveAsync(
        string archiveFullPath,
        string? passphrase,
        CancellationToken ct = default) =>
        throw new NotSupportedException("Backup is available in the desktop app.");

    public Task DeleteTempDirectoryAsync(string fullPath, CancellationToken ct = default) =>
        Task.CompletedTask;

    public Task RevealAsync(string fullPath, CancellationToken ct = default) => Task.CompletedTask;
}
