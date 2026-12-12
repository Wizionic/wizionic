using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using App.Core.Auth;
using App.Core.Backup;

namespace App.Shared.Services.Backup;

/// <summary>
/// Creates and restores open-format backup folders. Section work lives in
/// <see cref="IBackupSectionHandler"/> implementations.
/// </summary>
public sealed class BackupService : IBackupService
{
    private static readonly string[] ManifestJson = ["manifest.json"];

    private static readonly SemaphoreSlim RunGate = new(1, 1);

    private readonly IEnumerable<IBackupSectionHandler> _handlers;
    private readonly IBackupFileSystem _files;
    private readonly BackupSettingsStore _settings;
    private readonly BackupStatusStore _status;
    private readonly IAuthService _auth;

    public BackupService(
        IEnumerable<IBackupSectionHandler> handlers,
        IBackupFileSystem files,
        BackupSettingsStore settings,
        BackupStatusStore status,
        IAuthService auth)
    {
        _handlers = handlers;
        _files = files;
        _settings = settings;
        _status = status;
        _auth = auth;
    }

    public bool IsSupported => _files.IsSupported && _handlers.Any(h => h.IsSupported);

    public Task<BackupSettings> GetSettingsAsync(CancellationToken ct = default) => _settings.LoadAsync(ct);

    public Task SaveSettingsAsync(BackupSettings settings, CancellationToken ct = default) =>
        _settings.SaveAsync(settings, ct);

    public async Task<BackupStatus> GetStatusAsync(CancellationToken ct = default)
    {
        var settings = await _settings.LoadAsync(ct);
        var status = await _status.LoadAsync(ct);
        var now = DateTimeOffset.Now;
        status.NextDueUtc = BackupSchedule.IsDue(settings, status, now)
            ? now
            : BackupSchedule.NextDue(settings, status, now);
        return status;
    }

    public async Task<IReadOnlyList<BackupItemInfo>> ListItemsAsync(
        BackupSection section,
        CancellationToken ct = default)
    {
        var handler = _handlers.FirstOrDefault(h => h.Section == section && h.IsSupported);
        if (handler is null)
            return [];
        try { return await handler.ListItemsAsync(ct); }
        catch { return []; }
    }

    public async Task<IReadOnlyList<BackupItemInfo>> ListBackupItemsAsync(
        string runFolder,
        BackupSection section,
        CancellationToken ct = default)
    {
        var handler = _handlers.FirstOrDefault(h => h.Section == section && h.IsSupported);
        if (handler is null)
            return [];

        var inspection = await InspectAsync(runFolder, ct);
        if (!inspection.Manifest.Sections.Any(s =>
                s.Id.Equals(handler.Id, StringComparison.OrdinalIgnoreCase)))
            return [];

        var settings = await _settings.LoadAsync(ct);
        var context = RestoreContext(inspection.FolderPath, handler.Id, inspection.Manifest, settings);
        try { return await handler.ListBackupItemsAsync(context, ct); }
        catch { return []; }
    }

    public async Task<BackupRunSummary> CreateBackupAsync(
        BackupRequest request,
        IProgress<BackupProgress>? progress = null,
        CancellationToken ct = default)
    {
        await RunGate.WaitAsync(ct);
        try
        {
            return await CreateBackupCoreAsync(request, progress, ct);
        }
        finally
        {
            RunGate.Release();
        }
    }

    private async Task<BackupRunSummary> CreateBackupCoreAsync(
        BackupRequest request,
        IProgress<BackupProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (!IsSupported)
            throw new NotSupportedException("Backup is only available in the desktop app.");

        var settings = await _settings.LoadAsync(ct);
        var root = settings.DestinationRoot?.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(root))
            throw new InvalidOperationException("Choose a backup folder first.");

        var selected = (request.Sections is { Count: > 0 } ? request.Sections : settings.EffectiveSections)
            .Distinct()
            .Where(section => _handlers.Any(h => h.Section == section && h.IsSupported))
            .ToList();
        if (selected.Count == 0)
            throw new InvalidOperationException("No supported sections were selected.");

        await _files.CreateDirectoryAsync(root, "", ct);

        // A crashed/terminated run leaves a dot-folder. It is never listed or restored.
        try
        {
            foreach (var directory in await _files.ListDirectoriesAsync(root, "", ct))
            {
                if (!directory.StartsWith(".partial-", StringComparison.OrdinalIgnoreCase))
                    continue;
                try { await _files.DeleteDirectoryAsync(root, directory, ct); }
                catch { /* best effort */ }
            }
        }
        catch { /* cleanup is best effort */ }

        var previous = (await ListBackupsAsync(ct)).FirstOrDefault();
        string? reuseRoot = null;
        Dictionary<string, string>? reuseByHash = null;
        if (previous is not null)
        {
            var previousManifest = await ReadManifestAsync(previous.FolderPath, ct);
            if (previousManifest is not null)
            {
                reuseRoot = previous.FolderPath;
                reuseByHash = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in previousManifest.Files)
                {
                    if (!string.IsNullOrWhiteSpace(file.Sha256) && !string.IsNullOrWhiteSpace(file.Path))
                        reuseByHash.TryAdd(file.Sha256, file.Path);
                }
                if (reuseByHash.Count == 0)
                    reuseByHash = null;
            }
        }

        var now = DateTimeOffset.Now;
        var baseName = BackupPaths.RunFolderName(now, request.Label);
        var finalName = baseName;
        for (var i = 2; await _files.DirectoryExistsAsync(root, finalName, ct); i++)
            finalName = $"{baseName} ({i})";

        var partialName = ".partial-" + Guid.NewGuid().ToString("N");
        await _files.CreateDirectoryAsync(root, partialName, ct);
        var partialRoot = _files.Combine(root, partialName);

        var manifest = new BackupManifest
        {
            AppVersion = GetAppVersion(),
            AccountEmail = _auth.Email ?? "",
            CreatedUtc = now.ToUniversalTime(),
            Status = BackupRunStatuses.Partial,
            Label = request.Label
        };

        var errors = new List<string>();
        var previousStatus = await _status.LoadAsync(ct);
        var moved = false;
        try
        {
            foreach (var section in selected)
            {
                ct.ThrowIfCancellationRequested();
                var handler = _handlers.First(h => h.Section == section && h.IsSupported);
                var sectionRoot = handler.Id;
                await _files.CreateDirectoryAsync(partialRoot, sectionRoot, ct);

                var context = new BackupSectionContext
                {
                    RunRoot = partialRoot,
                    SectionRoot = sectionRoot,
                    Manifest = manifest,
                    Settings = settings,
                    Files = _files,
                    Progress = progress,
                    ReuseRoot = reuseRoot,
                    ReuseByHash = reuseByHash,
                    SelectedItemIds = request.ItemIds is not null &&
                                      request.ItemIds.TryGetValue(sectionRoot, out var selectedIds)
                        ? selectedIds
                        : null
                };

                try
                {
                    context.Report("starting", 0, 0);
                    var result = await handler.ExportAsync(context, ct);
                    var (files, bytes) = CountSectionFiles(manifest, sectionRoot);
                    manifest.Sections.Add(new BackupManifestSection
                    {
                        Id = sectionRoot,
                        Schema = SchemaFor(section),
                        Items = result.Items,
                        Files = files,
                        Bytes = bytes,
                        Notes = result.Notes
                    });
                    context.Report("done", 1, 1, bytes);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    errors.Add($"{BackupSections.Title(section)}: {ex.Message}");
                    manifest.Sections.Add(new BackupManifestSection
                    {
                        Id = sectionRoot,
                        Schema = SchemaFor(section),
                        Items = 0,
                        Files = 0,
                        Bytes = 0,
                        Notes = "Failed: " + ex.Message
                    });
                }
            }

            manifest.Status = errors.Count == 0
                ? BackupRunStatuses.Complete
                : BackupRunStatuses.Partial;
            manifest.CompletedUtc = DateTimeOffset.UtcNow;
            manifest.Totals = new BackupManifestTotals
            {
                Items = manifest.Sections.Sum(s => s.Items),
                Bytes = manifest.Sections.Sum(s => s.Bytes)
            };

            var rootContext = new BackupSectionContext
            {
                RunRoot = partialRoot,
                SectionRoot = "",
                Manifest = manifest,
                Settings = settings,
                Files = _files,
                Progress = progress
            };
            await rootContext.WriteTextAsync("README.html", BuildReadme(manifest, selected), ct);
            await rootContext.WriteTextAsync("FORMAT.md", BuildFormatReadme(), ct);

            await _files.WriteTextAsync(partialRoot, "manifest.json", BackupJson.Serialize(manifest), ct);
            await _files.MoveDirectoryAsync(root, partialName, finalName, ct);
            moved = true;

            var finalRoot = _files.Combine(root, finalName);
            var summary = new BackupRunSummary(
                finalRoot,
                manifest.CreatedUtc,
                manifest.CompletedUtc,
                manifest.Status,
                manifest.Totals.Items,
                manifest.Totals.Bytes,
                manifest.Sections
                    .Select(s => new BackupSectionSummary(s.Id, s.Items, s.Files, s.Bytes, s.Notes))
                    .ToList(),
                errors.Count == 0 ? null : string.Join("; ", errors));

            await SaveStatusRunAsync(summary, errors.Count == 0 ? null : summary.Error, ct);
            await PruneAsync(root, settings.GetKeepRuns(), finalName, ct);
            return summary;
        }
        catch
        {
            if (!moved)
            {
                try { await _files.DeleteDirectoryAsync(root, partialName, ct); }
                catch { /* best effort */ }
            }

            var failed = new BackupStatus
            {
                LastRunUtc = DateTimeOffset.UtcNow,
                LastRunPath = previousStatus.LastRunPath,
                LastStatus = BackupRunStatuses.Failed,
                LastError = "Backup failed.",
                LastItemCount = previousStatus.LastItemCount,
                LastBytes = previousStatus.LastBytes,
                IsRunning = false
            };
            await _status.SaveAsync(failed, CancellationToken.None);
            throw;
        }
    }

    public async Task<IReadOnlyList<BackupRunSummary>> ListBackupsAsync(CancellationToken ct = default)    {
        if (!_files.IsSupported)
            return [];

        var settings = await _settings.LoadAsync(ct);
        var root = settings.DestinationRoot?.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(root) || !_files.IsAccessible(root))
            return [];

        var list = new List<BackupRunSummary>();
        foreach (var directory in await _files.ListDirectoriesAsync(root, "", ct))
        {
            if (directory.StartsWith('.'))
                continue;

            try
            {
                var manifest = await ReadManifestAsync(_files.Combine(root, directory), ct);
                if (manifest is null)
                    continue;

                list.Add(SummaryFromManifest(_files.Combine(root, directory), manifest));
            }
            catch
            {
                // A stray folder is not a backup; ignore it.
            }
        }

        return list
            .OrderByDescending(r => r.CreatedUtc)
            .ToList();
    }

    public async Task<BackupInspection> InspectAsync(string runFolder, CancellationToken ct = default)
    {
        if (!_files.IsSupported)
            throw new NotSupportedException("Backup is only available in the desktop app.");
        if (string.IsNullOrWhiteSpace(runFolder))
            throw new ArgumentException("Choose a backup folder.", nameof(runFolder));

        var folder = runFolder.Trim().Trim('"');
        var warnings = new List<string>();

        if (!await _files.FileExistsAsync(folder, ManifestJson[0], ct))
        {
            var parent = folder;
            var candidates = new List<(string Folder, BackupManifest Manifest)>();
            foreach (var directory in await _files.ListDirectoriesAsync(parent, "", ct))
            {
                if (directory.StartsWith('.'))
                    continue;

                var candidate = _files.Combine(parent, directory);
                var manifest = await ReadManifestAsync(candidate, ct);
                if (manifest is not null)
                    candidates.Add((candidate, manifest));
            }

            if (candidates.Count == 0)
                throw new InvalidDataException("That folder does not contain a Wizionic backup.");

            var newest = candidates.OrderByDescending(c => c.Manifest.CreatedUtc).First();
            folder = newest.Folder;
            if (candidates.Count > 1)
                warnings.Add("Selected the newest backup in this folder.");
        }

        var found = await ReadManifestAsync(folder, ct)
                    ?? throw new InvalidDataException("The backup manifest is missing or unreadable.");

        if (string.IsNullOrWhiteSpace(found.Schema) ||
            !found.Schema.StartsWith("wizionic.backup/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("This is not a Wizionic backup.");

        if (!string.Equals(found.Status, BackupRunStatuses.Complete, StringComparison.OrdinalIgnoreCase))
            warnings.Add($"This backup is marked '{found.Status}'. Some items may be missing.");

        var currentEmail = _auth.Email ?? "";
        if (!string.IsNullOrWhiteSpace(found.AccountEmail) &&
            !string.IsNullOrWhiteSpace(currentEmail) &&
            !found.AccountEmail.Equals(currentEmail, StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add($"This backup was made by {found.AccountEmail}. Restore into the current account only if that is intentional.");
        }

        return new BackupInspection(found, folder, warnings);
    }

    public async Task<BackupVerificationResult> VerifyBackupAsync(
        string runFolder,
        IProgress<BackupProgress>? progress = null,
        CancellationToken ct = default)
    {
        var inspection = await InspectAsync(runFolder, ct);
        var manifest = inspection.Manifest;
        if (manifest.Files.Count == 0)
            return new BackupVerificationResult(false, 0, 0, 0, 0, ["The manifest has no files to verify."]);

        var checkedFiles = 0;
        var missingFiles = 0;
        var mismatchedFiles = 0;
        long bytes = 0;
        var errors = new List<string>();
        var total = manifest.Files.Count;

        for (var i = 0; i < manifest.Files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var file = manifest.Files[i];
            var data = await _files.ReadBytesAsync(inspection.FolderPath, file.Path, ct);
            if (data is null)
            {
                missingFiles++;
                if (errors.Count < 20)
                    errors.Add("Missing: " + file.Path);
                progress?.Report(new BackupProgress("verify", "missing", i + 1, total, bytes));
                continue;
            }

            checkedFiles++;
            bytes += data.LongLength;
            var actual = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(file.Sha256) &&
                !actual.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                mismatchedFiles++;
                if (errors.Count < 20)
                    errors.Add("Checksum mismatch: " + file.Path);
            }

            progress?.Report(new BackupProgress("verify", "checking", i + 1, total, bytes));
        }

        return new BackupVerificationResult(
            missingFiles == 0 && mismatchedFiles == 0,
            checkedFiles,
            missingFiles,
            mismatchedFiles,
            bytes,
            errors);
    }

    public async Task<RestorePreview> PreviewRestoreAsync(
        string runFolder,
        RestoreOptions options,
        CancellationToken ct = default)
    {
        var inspection = await InspectAsync(runFolder, ct);
        var manifest = inspection.Manifest;
        var sections = ResolveRestoreSections(manifest, options);
        var counts = new Dictionary<string, RestoreCounts>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>(inspection.Warnings);
        var settings = await _settings.LoadAsync(ct);

        foreach (var handler in _handlers.Where(h => h.IsSupported && sections.Contains(h.Section)))
        {
            if (!manifest.Sections.Any(s => string.Equals(s.Id, handler.Id, StringComparison.OrdinalIgnoreCase)))
            {
                warnings.Add($"{BackupSections.Title(handler.Section)} is not in this backup.");
                continue;
            }

            var selected = options.ItemIds is not null &&
                           options.ItemIds.TryGetValue(handler.Id, out var selectedIds)
                ? selectedIds
                : null;
            var context = RestoreContext(inspection.FolderPath, handler.Id, manifest, settings,
                selectedItemIds: selected);
            try
            {
                counts[handler.Id] = await handler.PreviewRestoreAsync(context, options, ct);
            }            catch (Exception ex)
            {
                warnings.Add($"{BackupSections.Title(handler.Section)} preview failed: {ex.Message}");
            }
        }

        return new RestorePreview(SummaryFromManifest(inspection.FolderPath, manifest), counts, warnings);
    }

    public async Task<RestoreResult> RestoreAsync(
        string runFolder,
        RestoreOptions options,
        IProgress<BackupProgress>? progress = null,
        CancellationToken ct = default)
    {
        var inspection = await InspectAsync(runFolder, ct);
        var manifest = inspection.Manifest;
        var sections = ResolveRestoreSections(manifest, options);
        var results = new List<RestoreSectionResult>();
        var mappings = new List<RestoreMapping>();
        var errors = new List<string>();
        var settings = await _settings.LoadAsync(ct);

        foreach (var handler in _handlers.Where(h => h.IsSupported && sections.Contains(h.Section)))
        {
            if (!manifest.Sections.Any(s => string.Equals(s.Id, handler.Id, StringComparison.OrdinalIgnoreCase)))
                continue;

            var selected = options.ItemIds is not null &&
                           options.ItemIds.TryGetValue(handler.Id, out var selectedIds)
                ? selectedIds
                : null;
            var context = RestoreContext(inspection.FolderPath, handler.Id, manifest, settings,
                progress, selected);
            try
            {
                var result = await handler.RestoreAsync(context, options, ct);
                results.Add(result);
                if (result.Failed > 0 && !string.IsNullOrWhiteSpace(result.Error))
                    errors.Add($"{BackupSections.Title(handler.Section)}: {result.Error}");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                errors.Add($"{BackupSections.Title(handler.Section)}: {ex.Message}");
                results.Add(new RestoreSectionResult(handler.Id, 0, 0, 1, ex.Message));
            }
        }

        return new RestoreResult(errors.Count == 0, results, errors, mappings);
    }

    public Task RevealAsync(string fullPath, CancellationToken ct = default) => _files.RevealAsync(fullPath, ct);

    public async Task<string> CreateArchiveAsync(
        string runFolder,
        string? passphrase,
        IProgress<BackupProgress>? progress = null,
        CancellationToken ct = default)
    {
        var inspection = await InspectAsync(runFolder, ct);
        progress?.Report(new BackupProgress("archive", "packing", 0, 1));
        var path = await _files.CreateArchiveAsync(
            inspection.FolderPath,
            string.IsNullOrWhiteSpace(passphrase) ? null : passphrase,
            ct);
        progress?.Report(new BackupProgress("archive", "done", 1, 1));
        return path;
    }

    public Task<string> ExtractArchiveAsync(
        string archivePath,
        string? passphrase,
        CancellationToken ct = default) =>
        _files.ExtractArchiveAsync(
            archivePath,
            string.IsNullOrWhiteSpace(passphrase) ? null : passphrase,
            ct);

    public Task DeleteTempDirectoryAsync(string fullPath, CancellationToken ct = default) =>
        _files.DeleteTempDirectoryAsync(fullPath, ct);

    public async Task DeleteBackupAsync(string runFolder, CancellationToken ct = default)
    {        if (!_files.IsSupported)
            throw new NotSupportedException("Backup is only available in the desktop app.");
        if (string.IsNullOrWhiteSpace(runFolder))
            throw new ArgumentException("Choose a backup folder.", nameof(runFolder));

        var settings = await _settings.LoadAsync(ct);
        var root = settings.DestinationRoot?.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(root))
            throw new InvalidOperationException("Choose a backup folder first.");

        var folder = runFolder.Trim().Trim('"');
        var manifest = await ReadManifestAsync(folder, ct);
        if (manifest is null)
            throw new InvalidDataException("Only a Wizionic backup run can be deleted here.");

        var rootFull = _files.Combine(root, "");
        var folderFull = Path.GetFullPath(folder);
        var relative = Path.GetRelativePath(rootFull, folderFull);
        if (string.IsNullOrWhiteSpace(relative) || relative == "." ||
            Path.IsPathRooted(relative) ||
            relative.StartsWith("..", StringComparison.Ordinal))
            throw new InvalidOperationException("That folder is outside the configured backup folder.");

        await _files.DeleteDirectoryAsync(root, relative, ct);

        try
        {
            var status = await _status.LoadAsync(ct);
            if (!string.IsNullOrWhiteSpace(status.LastRunPath) &&
                string.Equals(Path.GetFullPath(status.LastRunPath.Trim().Trim('"')), folderFull,
                    StringComparison.OrdinalIgnoreCase))
            {
                var remaining = await ListBackupsAsync(ct);
                var newest = remaining.FirstOrDefault();
                await _status.SaveAsync(new BackupStatus
                {
                    LastRunUtc = newest?.CompletedUtc ?? newest?.CreatedUtc,
                    LastRunPath = newest?.FolderPath,
                    LastStatus = newest?.Status,
                    LastError = null,
                    LastItemCount = newest?.ItemCount ?? 0,
                    LastBytes = newest?.TotalBytes ?? 0,
                    IsRunning = false
                }, ct);
            }
        }
        catch
        {
            // The run folder is already gone; status refresh is best effort.
        }
    }

    private BackupSectionContext RestoreContext(
        string folder,
        string sectionRoot,
        BackupManifest manifest,
        BackupSettings settings,
        IProgress<BackupProgress>? progress = null,
        IReadOnlySet<string>? selectedItemIds = null) => new()
    {
        RunRoot = folder,
        SectionRoot = sectionRoot,
        Manifest = manifest,
        Settings = settings,
        Files = _files,
        Progress = progress,
        SelectedItemIds = selectedItemIds
    };

    private static HashSet<BackupSection> ResolveRestoreSections(BackupManifest manifest, RestoreOptions options)
    {
        var available = manifest.Sections
            .Select(s => BackupSections.TryParse(s.Id, out var section) ? section : (BackupSection?)null)
            .Where(s => s.HasValue)
            .Select(s => s!.Value)
            .ToHashSet();

        var requested = options.Sections is { Count: > 0 }
            ? options.Sections
            : available.ToList();

        return requested.Where(available.Contains).ToHashSet();
    }

    private async Task<BackupManifest?> ReadManifestAsync(string runFolder, CancellationToken ct)
    {
        try
        {
            var text = await _files.ReadTextAsync(runFolder, ManifestJson[0], ct);
            var manifest = BackupJson.Deserialize<BackupManifest>(text);
            if (manifest is null ||
                !string.Equals(manifest.Kind, BackupManifestKinds.Backup, StringComparison.OrdinalIgnoreCase))
                return null;
            manifest.Sections ??= [];
            manifest.Files ??= [];
            manifest.Totals ??= new BackupManifestTotals();
            return manifest;
        }
        catch
        {
            return null;
        }
    }

    private static BackupRunSummary SummaryFromManifest(string folder, BackupManifest manifest) => new(
        folder,
        manifest.CreatedUtc,
        manifest.CompletedUtc,
        manifest.Status,
        manifest.Totals.Items > 0 ? manifest.Totals.Items : manifest.Sections.Sum(s => s.Items),
        manifest.Totals.Bytes > 0 ? manifest.Totals.Bytes : manifest.Sections.Sum(s => s.Bytes),
        manifest.Sections
            .Select(s => new BackupSectionSummary(s.Id, s.Items, s.Files, s.Bytes, s.Notes))
            .ToList(),
        null);

    private async Task SaveStatusRunAsync(BackupRunSummary summary, string? error, CancellationToken ct)
    {
        var status = new BackupStatus
        {
            LastRunUtc = summary.CompletedUtc ?? summary.CreatedUtc,
            LastRunPath = summary.FolderPath,
            LastStatus = summary.Status,
            LastError = error,
            LastItemCount = summary.ItemCount,
            LastBytes = summary.TotalBytes,
            IsRunning = false
        };
        await _status.SaveAsync(status, ct);
    }

    private async Task PruneAsync(string root, int keepRuns, string currentFolder, CancellationToken ct)
    {
        var runs = new List<(string Name, DateTimeOffset Created)>();
        foreach (var directory in await _files.ListDirectoriesAsync(root, "", ct))
        {
            if (directory.StartsWith('.') || directory.Equals(currentFolder, StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                var manifest = await ReadManifestAsync(_files.Combine(root, directory), ct);
                if (manifest is not null)
                    runs.Add((directory, manifest.CreatedUtc));
            }
            catch
            {
                // Leave unknown folders alone.
            }
        }

        foreach (var old in runs.OrderByDescending(r => r.Created).Skip(Math.Max(0, keepRuns - 1)))
        {
            try { await _files.DeleteDirectoryAsync(root, old.Name, ct); }
            catch { /* retention is best effort */ }
        }
    }

    private static (int Files, long Bytes) CountSectionFiles(BackupManifest manifest, string sectionRoot)
    {
        var prefix = sectionRoot.TrimEnd('/') + "/";
        var files = manifest.Files.Where(f =>
            f.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
        return (files.Count, files.Sum(f => f.Bytes));
    }

    private static string SchemaFor(BackupSection section) => section switch
    {
        BackupSection.Notes => BackupSchema.Notes,
        BackupSection.Calendar => BackupSchema.Calendar,
        BackupSection.Chats => BackupSchema.Chats,
        BackupSection.Creations => BackupSchema.Creations,
        BackupSection.Projects => BackupSchema.Projects,
        BackupSection.Skills => BackupSchema.Skills,
        BackupSection.Workflows => BackupSchema.Workflows,
        BackupSection.Settings => BackupSchema.Settings,
        BackupSection.Browser => BackupSchema.Browser,
        _ => ""
    };

    private static string GetAppVersion()
    {
        try
        {
            var assembly = Assembly.GetEntryAssembly() ?? typeof(BackupService).Assembly;
            return assembly.GetName().Version?.ToString(3) ?? "";
        }
        catch
        {
            return "";
        }
    }

    private static string BuildReadme(BackupManifest manifest, IReadOnlyList<BackupSection> sections)
    {
        var body = new StringBuilder();
        if (!string.Equals(manifest.Status, BackupRunStatuses.Complete, StringComparison.OrdinalIgnoreCase))
        {
            body.Append("<p class=\"warning\"><strong>This backup is marked ")
                .Append(BackupHtml.Encode(manifest.Status))
                .AppendLine(".</strong> Some items may be missing; check the section notes before restoring.</p>");
        }
        body.AppendLine("<p class=\"warning\"><strong>This backup is not encrypted.</strong> Anyone who can open this folder can read the notes, chats, calendar events, media, project records, skills, workflows, settings, and browser bookmarks inside. Store it on a drive you trust.</p>");
        body.AppendLine("<h2>What is in this backup</h2>");
        body.AppendLine("<table><tr><th>Section</th><th>Items</th><th>Files</th><th>Size</th><th>Open</th></tr>");
        foreach (var section in manifest.Sections)
        {
            var title = BackupSections.TryParse(section.Id, out var parsed)
                ? BackupSections.Title(parsed)
                : section.Id;
            var index = section.Id + "/index.html";
            body.Append("<tr><td>").Append(BackupHtml.Encode(title))
                .Append("</td><td>").Append(section.Items)
                .Append("</td><td>").Append(section.Files)
                .Append("</td><td>").Append(BackupPaths.Bytes(section.Bytes))
                .Append("</td><td>");
            if (sections.Any(s => BackupSections.Id(s) == section.Id))
                body.Append("<a href=\"").Append(BackupHtml.Encode(index)).Append("\">Open</a>");
            else
                body.Append("<span class=\"muted\">—</span>");
            body.AppendLine("</td></tr>");
        }
        body.AppendLine("</table>");
        if (!string.IsNullOrWhiteSpace(manifest.AccountEmail))
            body.Append("<p class=\"muted\">Made by: ").Append(BackupHtml.Encode(manifest.AccountEmail)).AppendLine("</p>");
        body.Append("<p class=\"muted\">Created: ")
            .Append(BackupHtml.Encode(manifest.CreatedUtc.ToLocalTime().ToString("MMMM d, yyyy HH:mm")))
            .AppendLine("</p>");

        body.AppendLine("<h2>Restore</h2>");
        body.AppendLine("<ol>");
        body.AppendLine("<li>Open Wizionic and sign in to the account you want the data in.</li>");
        body.AppendLine("<li>Go to <strong>Settings → Backup → Restore</strong>.</li>");
        body.AppendLine("<li>Choose this folder, pick the sections, and use <strong>Merge</strong> unless you want an exact replacement.</li>");
        body.AppendLine("</ol>");
        body.AppendLine("<p class=\"muted\">Restoring into a different account is supported; choose Merge and review the preview first.</p>");
        body.AppendLine("<p><a href=\"FORMAT.md\">Format notes</a></p>");

        return BackupHtml.Page(
            "Wizionic Backup",
            body.ToString(),
            BackupHtml.MetaLine(manifest.CreatedUtc, manifest.Totals.Items, manifest.Totals.Bytes,
                string.IsNullOrWhiteSpace(manifest.Label) ? null : manifest.Label));
    }

    private static string BuildFormatReadme() =>
        """
        # Wizionic backup format (v1)

        This folder is an open, human-readable backup. Wizionic can restore it, and the
        HTML files open in any browser without Wizionic.

        ```
        manifest.json                 index: sections, counts, SHA-256 file list
        README.html                   start here
        FORMAT.md                     this file
        notes/index.html              all notebooks
        notes/notebooks.json          lossless notebook/entry data
        notes/notebooks/<name>/       one readable page per notebook
        notes/media/images/<hash>.*   note images
        notes/media/audio/<id>.*      lecture/dictation audio (desktop)
        calendar/index.html           readable agenda
        calendar/calendars.json       lossless calendars/events
        calendar/<name>.ics           importable iCalendar copy
        chats/index.html              readable chat list
        chats/conversations.json      conversation index
        chats/conversations/<name>/   one lossless + one readable chat
        chats/media/<hash>.*          chat attachments
        creations/index.html          readable album gallery
        creations/albums.json         lossless album/media index
        creations/media/...           original images, video, audio, 3D
        projects/index.html           readable project record tree
        projects/blocks.json          raw project record index
        projects/blocks/<id>.bin      raw project records
        skills/index.html             readable skill list
        skills/skills.json            skill index
        skills/<name>/SKILL.md        portable skill
        workflows/index.html          readable workflow list
        workflows/workflows.json      workflow index
        workflows/<name>.yaml         portable workflow
        settings/index.html           readable settings list
        settings/settings.json        safe settings index
        settings/<category>.json      non-secret settings data
        browser/index.html            readable bookmark/app list
        browser/browser.json          folders, bookmarks, sidebar apps
        ```

        `notes/notebooks.json` is the canonical restore source. It keeps notebook ids,
        entry ids, timestamps, ordering and protection flags. Image and audio bytes are
        referenced as files; the JSON never embeds them. `chats/conversations.json` and
        `creations/albums.json` are the restore indexes for the other sections.
        `manifest.json` lists every asset with its SHA-256 so a restore can verify the
        folder.

        A backup is a snapshot. Deleted items are not included; restore a run made before
        the deletion. Backups are plaintext and are not end-to-end encrypted.
        Unchanged media may be hardlinked to an earlier run on the same drive; each run
        still restores on its own.
        The `settings/` section contains only safe categories (profile, memories,
        instructions, appearance, model profiles, local-AI URLs/models); it never contains
        provider keys, OAuth/MCP tokens, or the Home Assistant token.
        """;
}
