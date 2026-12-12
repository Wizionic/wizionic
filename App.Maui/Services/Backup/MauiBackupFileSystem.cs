using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using App.Core.Backup;

namespace App.Maui.Services.Backup;

/// <summary>
/// Desktop file access for backups. All paths are relative to the selected root;
/// the service refuses anything that escapes it.
/// </summary>
public sealed class MauiBackupFileSystem : IBackupFileSystem
{
#if WINDOWS || LINUX_DESKTOP
    public bool IsSupported => true;
#else
    public bool IsSupported => false;
#endif

    public string GetDefaultRoot()
    {
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrWhiteSpace(documents))
            documents = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(documents))
            documents = Path.GetTempPath();
        return Path.Combine(documents, "Wizionic Backups");
    }

    public async Task<string?> PickFolderAsync(string? startingPath = null, CancellationToken ct = default)
    {
#if WINDOWS
        return await PickWindowsFolderAsync(startingPath);
#elif LINUX_DESKTOP
        return await PickLinuxFolderAsync(startingPath, ct);
#else
        await Task.CompletedTask;
        return null;
#endif
    }

    public async Task<string?> PickArchiveAsync(string? startingPath = null, CancellationToken ct = default)
    {
#if WINDOWS
        return await PickWindowsArchiveAsync(startingPath);
#elif LINUX_DESKTOP
        return await PickLinuxArchiveAsync(startingPath, ct);
#else
        await Task.CompletedTask;
        return null;
#endif
    }

    public bool IsAccessible(string path) =>
        !string.IsNullOrWhiteSpace(path) && Directory.Exists(path);

    public string Combine(string root, string relativePath)
    {
        var rootFull = Path.GetFullPath(root);
        if (string.IsNullOrWhiteSpace(relativePath))
            return rootFull;

        if (Path.IsPathRooted(relativePath))
            throw new InvalidDataException("Backup paths must be relative.");

        var combined = Path.GetFullPath(Path.Combine(rootFull,
            relativePath.Replace('/', Path.DirectorySeparatorChar)));
        var prefix = rootFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                     + Path.DirectorySeparatorChar;

        if (!combined.Equals(rootFull, StringComparison.OrdinalIgnoreCase) &&
            !combined.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Backup path escapes the selected folder.");

        return combined;
    }

    public Task CreateDirectoryAsync(string root, string relativePath, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Combine(root, relativePath));
        return Task.CompletedTask;
    }

    public Task DeleteDirectoryAsync(string root, string relativePath, CancellationToken ct = default)
    {
        var path = Combine(root, relativePath);
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
        return Task.CompletedTask;
    }

    public Task MoveDirectoryAsync(string root, string fromRelativePath, string toRelativePath, CancellationToken ct = default)
    {
        var from = Combine(root, fromRelativePath);
        var to = Combine(root, toRelativePath);
        if (Directory.Exists(to))
            throw new IOException("The backup folder already exists.");
        Directory.Move(from, to);
        return Task.CompletedTask;
    }

    public Task<bool> DirectoryExistsAsync(string root, string relativePath, CancellationToken ct = default) =>
        Task.FromResult(Directory.Exists(Combine(root, relativePath)));

    public Task<bool> FileExistsAsync(string root, string relativePath, CancellationToken ct = default) =>
        Task.FromResult(File.Exists(Combine(root, relativePath)));

    public Task<IReadOnlyList<string>> ListDirectoriesAsync(string root, string relativePath, CancellationToken ct = default)
    {
        var path = Combine(root, relativePath);
        if (!Directory.Exists(path))
            return Task.FromResult<IReadOnlyList<string>>([]);
        return Task.FromResult<IReadOnlyList<string>>(
            Directory.EnumerateDirectories(path)
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrEmpty(n))
                .Select(n => n!)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList());
    }

    public Task<IReadOnlyList<string>> ListFilesAsync(string root, string relativePath, string searchPattern = "*", CancellationToken ct = default)
    {
        var path = Combine(root, relativePath);
        if (!Directory.Exists(path))
            return Task.FromResult<IReadOnlyList<string>>([]);
        return Task.FromResult<IReadOnlyList<string>>(
            Directory.EnumerateFiles(path, searchPattern)
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrEmpty(n))
                .Select(n => n!)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList());
    }

    public async Task WriteTextAsync(string root, string relativePath, string text, CancellationToken ct = default)
    {
        var path = Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? root);
        await File.WriteAllTextAsync(path, text ?? "", ct);
    }

    public async Task WriteBytesAsync(string root, string relativePath, byte[] bytes, CancellationToken ct = default)
    {
        var path = Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? root);
        await File.WriteAllBytesAsync(path, bytes, ct);
    }

    public async Task<string?> ReadTextAsync(string root, string relativePath, CancellationToken ct = default)
    {
        var path = Combine(root, relativePath);
        return File.Exists(path) ? await File.ReadAllTextAsync(path, ct) : null;
    }

    public async Task<byte[]?> ReadBytesAsync(string root, string relativePath, CancellationToken ct = default)
    {
        var path = Combine(root, relativePath);
        return File.Exists(path) ? await File.ReadAllBytesAsync(path, ct) : null;
    }

    public Task<bool> LinkOrCopyFileAsync(
        string sourceRoot,
        string sourceRelativePath,
        string destinationRoot,
        string destinationRelativePath,
        CancellationToken ct = default)
    {
        var source = Combine(sourceRoot, sourceRelativePath);
        var destination = Combine(destinationRoot, destinationRelativePath);
        if (!File.Exists(source))
            return Task.FromResult(false);

        Directory.CreateDirectory(Path.GetDirectoryName(destination) ?? destinationRoot);
        if (TryCreateHardLink(source, destination))
            return Task.FromResult(true);

        try
        {
            File.Copy(source, destination, overwrite: false);
            return Task.FromResult(true);
        }
        catch
        {
            return Task.FromResult(false);
        }
    }

    private static bool TryCreateHardLink(string source, string destination)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                return CreateHardLinkW(destination, source, IntPtr.Zero);

            if (OperatingSystem.IsLinux())
                return link(source, destination) == 0;
        }
        catch
        {
            // Fall through to a normal copy.
        }

        return false;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLinkW(
        string lpFileName,
        string lpExistingFileName,
        IntPtr lpSecurityAttributes);

    [DllImport("libc", SetLastError = true)]
    private static extern int link(string oldpath, string newpath);

    public async Task<string> CreateArchiveAsync(
        string runFolderFullPath,
        string? passphrase,
        CancellationToken ct = default)
    {
        var runRoot = Path.GetFullPath(runFolderFullPath);
        if (!Directory.Exists(runRoot))
            throw new DirectoryNotFoundException("The backup folder no longer exists.");
        if (!File.Exists(Path.Combine(runRoot, "manifest.json")))
            throw new InvalidDataException("Only a Wizionic backup run can be archived.");

        var parent = Path.GetDirectoryName(runRoot) ?? runRoot;
        var baseName = Path.GetFileName(runRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var extension = string.IsNullOrWhiteSpace(passphrase) ? ".zip" : ".wzb";
        var finalPath = UniqueArchivePath(parent, baseName + extension);
        var tempBase = Path.Combine(parent, ".archive-" + Guid.NewGuid().ToString("N"));
        var tempZip = tempBase + ".zip";
        var tempEncrypted = tempBase + ".wzb";

        try
        {
            ZipFile.CreateFromDirectory(runRoot, tempZip, CompressionLevel.Optimal, includeBaseDirectory: true);
            if (string.IsNullOrWhiteSpace(passphrase))
            {
                File.Move(tempZip, finalPath);
            }
            else
            {
                await EncryptFileAsync(tempZip, tempEncrypted, passphrase, ct);
                try { File.Delete(tempZip); } catch { }
                File.Move(tempEncrypted, finalPath);
            }
            return finalPath;
        }
        catch
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
            try { if (File.Exists(tempEncrypted)) File.Delete(tempEncrypted); } catch { }
            try { if (File.Exists(finalPath)) File.Delete(finalPath); } catch { }
            throw;
        }
    }

    public async Task<string> ExtractArchiveAsync(
        string archiveFullPath,
        string? passphrase,
        CancellationToken ct = default)
    {
        var archive = Path.GetFullPath(archiveFullPath);
        if (!File.Exists(archive))
            throw new FileNotFoundException("The backup archive was not found.", archive);

        var tempRoot = Path.Combine(Path.GetTempPath(), "wizionic-backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        var zipPath = archive;

        try
        {
            if (await IsEncryptedArchiveAsync(archive, ct))
            {
                if (string.IsNullOrWhiteSpace(passphrase))
                    throw new InvalidDataException("This backup is encrypted. Enter its password.");

                zipPath = Path.Combine(tempRoot, "payload.zip");
                await DecryptFileAsync(archive, zipPath, passphrase, ct);
            }

            var extractRoot = Path.Combine(tempRoot, "files");
            Directory.CreateDirectory(extractRoot);
            ZipFile.ExtractToDirectory(zipPath, extractRoot);
            if (!string.Equals(zipPath, archive, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(zipPath); } catch { }
            }

            var candidates = Directory.GetDirectories(extractRoot);
            if (candidates.Length == 1 && File.Exists(Path.Combine(candidates[0], "manifest.json")))
                return candidates[0];

            if (File.Exists(Path.Combine(extractRoot, "manifest.json")))
                return extractRoot;

            throw new InvalidDataException("The archive does not contain a Wizionic backup run.");
        }
        catch
        {
            try { Directory.Delete(tempRoot, true); } catch { }
            throw;
        }
    }

    public Task DeleteTempDirectoryAsync(string fullPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return Task.CompletedTask;

        var full = Path.GetFullPath(fullPath);
        var temp = Path.GetFullPath(Path.GetTempPath());
        if (!full.StartsWith(temp, StringComparison.OrdinalIgnoreCase))
            return Task.CompletedTask;

        try
        {
            var parent = Path.GetDirectoryName(full);
            if (parent is not null &&
                Path.GetFileName(parent).StartsWith("wizionic-backup-", StringComparison.OrdinalIgnoreCase))
            {
                Directory.Delete(parent, true);
                return Task.CompletedTask;
            }

            if (parent is not null &&
                Path.GetFileName(parent).Equals("files", StringComparison.OrdinalIgnoreCase) &&
                Path.GetDirectoryName(parent) is { } grandParent &&
                Path.GetFileName(grandParent).StartsWith("wizionic-backup-", StringComparison.OrdinalIgnoreCase))
            {
                Directory.Delete(grandParent, true);
                return Task.CompletedTask;
            }

            Directory.Delete(full, true);
        }
        catch
        {
            // Best effort.
        }

        return Task.CompletedTask;
    }

    private static string UniqueArchivePath(string parent, string fileName)
    {
        var path = Path.Combine(parent, fileName);
        if (!File.Exists(path))
            return path;

        var name = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (var i = 2; i < 10_000; i++)
        {
            var candidate = Path.Combine(parent, $"{name} ({i}){extension}");
            if (!File.Exists(candidate))
                return candidate;
        }

        return Path.Combine(parent, $"{name}-{Guid.NewGuid():N}{extension}");
    }

    private static async Task<bool> IsEncryptedArchiveAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        var magic = new byte[4];
        var read = await stream.ReadAsync(magic, ct);
        return read == 4 &&
               magic[0] == (byte)'W' && magic[1] == (byte)'Z' &&
               magic[2] == (byte)'B' && magic[3] == (byte)'1';
    }

    private static async Task EncryptFileAsync(
        string sourcePath,
        string destinationPath,
        string passphrase,
        CancellationToken ct)
    {
        const int chunkSize = 1024 * 1024;
        var salt = RandomNumberGenerator.GetBytes(16);
        var baseNonce = RandomNumberGenerator.GetBytes(12);
        var key = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(passphrase), salt, 210_000, HashAlgorithmName.SHA256, 32);
        var length = new FileInfo(sourcePath).Length;

        await using var source = File.OpenRead(sourcePath);
        await using var destination = File.Create(destinationPath);
        destination.Write("WZB1"u8);
        destination.WriteByte(1);
        destination.Write(salt);
        destination.Write(baseNonce);
        Span<byte> intBuffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(intBuffer, chunkSize);
        destination.Write(intBuffer);
        Span<byte> longBuffer = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(longBuffer, length);
        destination.Write(longBuffer);

        using var aes = new AesGcm(key, 16);
        var plain = new byte[chunkSize];
        var cipher = new byte[chunkSize];
        var tag = new byte[16];
        var counter = 0;
        long remaining = length;
        while (remaining > 0)
        {
            ct.ThrowIfCancellationRequested();
            var wanted = (int)Math.Min(chunkSize, remaining);
            var read = await ReadUpToAsync(source, plain.AsMemory(0, wanted), ct);
            if (read <= 0)
                break;

            var nonce = (byte[])baseNonce.Clone();
            BinaryPrimitives.WriteInt32BigEndian(nonce.AsSpan(8), counter++);
            aes.Encrypt(nonce, plain.AsSpan(0, read), cipher.AsSpan(0, read), tag);
            await destination.WriteAsync(cipher.AsMemory(0, read), ct);
            await destination.WriteAsync(tag, ct);
            remaining -= read;
        }
    }

    private static async Task DecryptFileAsync(
        string sourcePath,
        string destinationPath,
        string passphrase,
        CancellationToken ct)
    {
        await using var source = File.OpenRead(sourcePath);
        var magic = new byte[4];
        if (await source.ReadAsync(magic, ct) != 4 || magic[0] != (byte)'W' ||
            magic[1] != (byte)'Z' || magic[2] != (byte)'B' || magic[3] != (byte)'1')
            throw new InvalidDataException("This is not a Wizionic encrypted backup.");

        if (source.ReadByte() != 1)
            throw new InvalidDataException("Unsupported encrypted backup version.");

        var salt = new byte[16];
        var baseNonce = new byte[12];
        await ReadExactlyAsync(source, salt, ct);
        await ReadExactlyAsync(source, baseNonce, ct);
        var header = new byte[12];
        await ReadExactlyAsync(source, header, ct);
        var chunkSize = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(0, 4));
        var length = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(4, 8));
        if (chunkSize is <= 0 or > 16 * 1024 * 1024 || length < 0)
            throw new InvalidDataException("Invalid encrypted backup header.");

        var key = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(passphrase), salt, 210_000, HashAlgorithmName.SHA256, 32);
        using var aes = new AesGcm(key, 16);
        await using var destination = File.Create(destinationPath);
        var cipher = new byte[chunkSize];
        var tag = new byte[16];
        var plain = new byte[chunkSize];
        var counter = 0;
        long remaining = length;

        try
        {
            while (remaining > 0)
            {
                ct.ThrowIfCancellationRequested();
                var wanted = (int)Math.Min(chunkSize, remaining);
                await ReadExactlyAsync(source, cipher.AsMemory(0, wanted), ct);
                await ReadExactlyAsync(source, tag, ct);
                var nonce = (byte[])baseNonce.Clone();
                BinaryPrimitives.WriteInt32BigEndian(nonce.AsSpan(8), counter++);
                aes.Decrypt(nonce, cipher.AsSpan(0, wanted), tag, plain.AsSpan(0, wanted));
                await destination.WriteAsync(plain.AsMemory(0, wanted), ct);
                remaining -= wanted;
            }
        }
        catch (CryptographicException)
        {
            throw new InvalidDataException("The backup password is incorrect or the archive is damaged.");
        }
    }

    private static async Task ReadExactlyAsync(Stream stream, Memory<byte> buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer[offset..], ct);
            if (read <= 0)
                throw new EndOfStreamException("The encrypted backup is truncated.");
            offset += read;
        }
    }

    private static async Task ReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken ct) =>
        await ReadExactlyAsync(stream, buffer.AsMemory(), ct);

    private static async Task<int> ReadUpToAsync(Stream stream, Memory<byte> buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer[offset..], ct);
            if (read <= 0)
                break;
            offset += read;
        }
        return offset;
    }

    public Task RevealAsync(string fullPath, CancellationToken ct = default)
    {
        try
        {
            if (Directory.Exists(fullPath))
            {
                if (OperatingSystem.IsWindows())
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{fullPath}\"")
                    {
                        UseShellExecute = true
                    });
                }
                else if (OperatingSystem.IsLinux())
                {
                    var psi = new ProcessStartInfo("xdg-open")
                    {
                        UseShellExecute = false
                    };
                    psi.ArgumentList.Add(fullPath);
                    Process.Start(psi);
                }
            }
        }
        catch
        {
            // Revealing the folder is a convenience; the path is also shown in the UI.
        }

        return Task.CompletedTask;
    }

#if WINDOWS
    private static async Task<string?> PickWindowsFolderAsync(string? startingPath)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FolderPicker
            {
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeFilter.Add("*");

            var hwnd = GetMainWindowHandle();
            if (hwnd != IntPtr.Zero)
                WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

            var folder = await picker.PickSingleFolderAsync();
            return string.IsNullOrWhiteSpace(folder?.Path) ? null : folder.Path;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Backup] folder picker failed: {ex.Message}");
            return null;
        }
    }

    private static async Task<string?> PickWindowsArchiveAsync(string? startingPath)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker
            {
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Downloads
            };
            picker.FileTypeFilter.Add(".zip");
            picker.FileTypeFilter.Add(".wzb");

            var hwnd = GetMainWindowHandle();
            if (hwnd != IntPtr.Zero)
                WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

            var file = await picker.PickSingleFileAsync();
            return string.IsNullOrWhiteSpace(file?.Path) ? null : file.Path;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Backup] archive picker failed: {ex.Message}");
            return null;
        }
    }

    private static IntPtr GetMainWindowHandle()
    {
        try
        {
            var window = Microsoft.Maui.Controls.Application.Current?.Windows?.FirstOrDefault();
            if (window?.Handler?.PlatformView is Microsoft.UI.Xaml.Window winui)
                return WinRT.Interop.WindowNative.GetWindowHandle(winui);
        }
        catch
        {
            // ignore
        }

        return IntPtr.Zero;
    }
#endif

#if LINUX_DESKTOP
    private static async Task<string?> PickLinuxFolderAsync(string? startingPath, CancellationToken ct)
    {
        var attempts = new List<(string Exe, List<string> Args)>
        {
            ("zenity", ["--file-selection", "--directory", "--title=Choose backup folder"]),
            ("kdialog", ["--getexistingdirectory", startingPath ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)])
        };

        foreach (var (exe, args) in attempts)
        {
            try
            {
                if (exe == "zenity" && !string.IsNullOrWhiteSpace(startingPath))
                    args.Add("--filename=" + startingPath.TrimEnd('/') + "/");

                var path = await RunLinuxPickerAsync(exe, args, ct);
                if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                    return path;
            }
            catch
            {
                // Try the next dialog helper; the page also accepts a typed path.
            }
        }

        return null;
    }

    private static async Task<string?> PickLinuxArchiveAsync(string? startingPath, CancellationToken ct)
    {
        var attempts = new List<(string Exe, List<string> Args)>
        {
            ("zenity", ["--file-selection", "--title=Choose backup archive", "--file-filter=Backup archives | *.zip *.wzb"]),
            ("kdialog", ["--getopenfilename", startingPath ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "*.zip *.wzb"])
        };

        foreach (var (exe, args) in attempts)
        {
            try
            {
                var path = await RunLinuxPickerAsync(exe, args, ct);
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                    return path;
            }
            catch
            {
                // Try the next dialog helper.
            }
        }

        return null;
    }

    private static async Task<string?> RunLinuxPickerAsync(
        string exe,
        List<string> args,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi);
        if (process is null)
            return null;

        var errorTask = process.StandardError.ReadToEndAsync(ct);
        var output = await process.StandardOutput.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        await errorTask;
        return process.ExitCode == 0 ? output.Trim() : null;
    }
#endif
}
