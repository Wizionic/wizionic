using System.Security.Cryptography;
using System.Text;

namespace App.Core.Backup;

/// <summary>One handler per backup section. Handlers write only inside their section folder.</summary>
public interface IBackupSectionHandler
{
    BackupSection Section { get; }

    /// <summary>Folder name inside the run, e.g. "notes".</summary>
    string Id { get; }

    bool IsSupported { get; }

    Task<IReadOnlyList<BackupItemInfo>> ListItemsAsync(CancellationToken ct = default);

    Task<IReadOnlyList<BackupItemInfo>> ListBackupItemsAsync(
        BackupSectionContext context,
        CancellationToken ct = default);

    Task<BackupSectionExport> ExportAsync(BackupSectionContext context, CancellationToken ct = default);

    Task<RestoreCounts> PreviewRestoreAsync(BackupSectionContext context, RestoreOptions options, CancellationToken ct = default);

    Task<RestoreSectionResult> RestoreAsync(BackupSectionContext context, RestoreOptions options, CancellationToken ct = default);
}

public sealed record BackupSectionExport(int Items, string? Notes = null);

/// <summary>
/// Paths, settings and the manifest file list for one section. Writes are hashed
/// into the manifest automatically; reads verify those hashes when present.
/// </summary>
public sealed class BackupSectionContext
{
    public required string RunRoot { get; init; }
    public required string SectionRoot { get; init; }
    public required BackupManifest Manifest { get; init; }
    public required BackupSettings Settings { get; init; }
    public required IBackupFileSystem Files { get; init; }
    public IProgress<BackupProgress>? Progress { get; init; }

    /// <summary>Root of the previous run when media can be reused (hardlink/copy).</summary>
    public string? ReuseRoot { get; init; }

    /// <summary>SHA-256 → path relative to <see cref="ReuseRoot"/> for identical files.</summary>
    public IReadOnlyDictionary<string, string>? ReuseByHash { get; init; }

    /// <summary>Selected item ids for this section; null or empty means all items.</summary>
    public IReadOnlySet<string>? SelectedItemIds { get; init; }

    public bool IsItemSelected(string id) =>
        SelectedItemIds is not { Count: > 0 } || SelectedItemIds.Contains(id);

    public string SectionPath(string relativePath)
    {
        var root = SectionRoot.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(relativePath))
            return root;
        var relative = relativePath.TrimStart('/');
        return string.IsNullOrEmpty(root) ? relative : root + "/" + relative;
    }

    public void Report(string stage, int completed = 0, int total = 0, long bytes = 0) =>
        Progress?.Report(new BackupProgress(SectionRoot, stage, completed, total, bytes));

    public async Task WriteTextAsync(string relativePath, string text, CancellationToken ct = default)
    {
        var bytes = Encoding.UTF8.GetBytes(text ?? "");
        await WriteBytesAsync(relativePath, bytes, ct);
    }

    public async Task WriteBytesAsync(
        string relativePath,
        byte[] bytes,
        CancellationToken ct = default,
        bool allowReuse = false)
    {
        var relative = SectionPath(relativePath);
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        if (allowReuse && ReuseRoot is not null && ReuseByHash is not null &&
            ReuseByHash.TryGetValue(hash, out var sourceRelative))
        {
            try
            {
                if (await Files.LinkOrCopyFileAsync(ReuseRoot, sourceRelative, RunRoot, relative, ct))
                {
                    Manifest.Files.RemoveAll(f => string.Equals(f.Path, relative, StringComparison.OrdinalIgnoreCase));
                    Manifest.Files.Add(new BackupManifestFile { Path = relative, Sha256 = hash, Bytes = bytes.LongLength });
                    return;
                }
            }
            catch
            {
                // Fall through to a full write.
            }
        }

        await Files.WriteBytesAsync(RunRoot, relative, bytes, ct);
        Manifest.Files.RemoveAll(f => string.Equals(f.Path, relative, StringComparison.OrdinalIgnoreCase));
        Manifest.Files.Add(new BackupManifestFile { Path = relative, Sha256 = hash, Bytes = bytes.LongLength });
    }

    public async Task<byte[]> ReadBytesAsync(string relativePath, CancellationToken ct = default)
    {
        var relative = SectionPath(relativePath);
        var bytes = await Files.ReadBytesAsync(RunRoot, relative, ct)
                    ?? throw new FileNotFoundException($"Backup file is missing: {relative}", relative);

        var entry = Manifest.Files.FirstOrDefault(f =>
            string.Equals(f.Path, relative, StringComparison.OrdinalIgnoreCase));
        if (entry is not null && !string.IsNullOrEmpty(entry.Sha256))
        {
            var actual = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            if (!actual.Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Backup file checksum failed: {relative}");
        }

        return bytes;
    }

    public async Task<string> ReadTextAsync(string relativePath, CancellationToken ct = default)
    {
        var bytes = await ReadBytesAsync(relativePath, ct);
        return Encoding.UTF8.GetString(bytes);
    }
}
