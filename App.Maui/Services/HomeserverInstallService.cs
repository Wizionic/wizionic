using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using App.Core.Configuration;
using App.Core.Homeserver;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
#if WINDOWS
using System.ServiceProcess;
#endif

namespace App.Maui.Services;

/// <summary>
/// Downloads, installs, updates, starts, stops, and uninstalls the optional Wizionic Home Server
/// (Windows Service / Linux systemd; Linux falls back to a user session when elevation is denied).
/// Updates replace binaries only; uninstall deletes login data under ProgramData.
/// </summary>
public sealed class HomeserverInstallService : IHomeserverInstallService
{
    private readonly string _productionBaseUrl;
    private readonly ILogger<HomeserverInstallService> _logger;
    private readonly HttpClient _http;
    private readonly IAppServerEndpoint? _serverEndpoint;

    public HomeserverInstallService(
        IOptions<AppServerOptions> options,
        ILogger<HomeserverInstallService> logger,
        IHttpClientFactory httpClientFactory,
        IAppServerEndpoint? serverEndpoint = null)
    {
        _productionBaseUrl = string.IsNullOrWhiteSpace(options.Value.BaseUrl)
            ? "https://wizionic.com"
            : options.Value.BaseUrl.TrimEnd('/');
        _logger = logger;
        _http = httpClientFactory.CreateClient(nameof(HomeserverInstallService));
        _http.Timeout = TimeSpan.FromMinutes(15);
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("Wizionic");
        _serverEndpoint = serverEndpoint;

        if (File.Exists(HomeserverPaths.PendingUpdateFlagPath))
            PendingUpdateCheck = true;
    }

    public bool IsSupported =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
        || RuntimeInformation.IsOSPlatform(OSPlatform.Linux);

    public bool ShouldPromptOnStartup { get; set; }

    public bool PendingUpdateCheck { get; set; }

    public HomeserverState GetState() => HomeserverState.Load();

    public void Decline()
    {
        var state = HomeserverState.Load();
        state.InstallMode = HomeserverInstallMode.Declined;
        state.AskedAt ??= DateTimeOffset.UtcNow;
        state.DeclinedAt = DateTimeOffset.UtcNow;
        state.Save();
        ShouldPromptOnStartup = false;
        _logger.LogInformation("[Homeserver] User declined homeserver install.");
    }

    public async Task<HomeserverInstallResult> InstallAsync(
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!IsSupported)
            return HomeserverInstallResult.Fail("Home Server is only supported on Windows and Linux.");

        try
        {
            if (!HomeserverState.Load().IsInstalled)
            {
                progress?.Report("Clearing leftover Home Server data…");
                await ClearStaleInstallAsync(cancellationToken);
            }

#if WINDOWS
            await StopWindowsServiceIfRunningAsync(cancellationToken);
            KillHostProcesses();
#else
            KillHostProcesses();
#endif
            HomeserverPaths.ResetWindowsRootCache();
            AppendInstallLog($"Install start root={HomeserverPaths.RootDirectory}");
            progress?.Report("Checking for Home Server package…");
            var manifest = await GetFeedManifestAsync(cancellationToken)
                ?? throw new InvalidOperationException(
                    "Could not find a Home Server package on the update feed. Deploy the homeserver package first.");
            AppendInstallLog($"Feed ok version={manifest.Version} url={manifest.Url}");

            progress?.Report($"Downloading Home Server {manifest.Version}…");
            var zipPath = await DownloadPackageAsync(manifest, cancellationToken);

            progress?.Report("Installing files…");
            EnsureDataLayout();
            try
            {
                ExtractPackage(zipPath, HomeserverPaths.AppDirectory);
            }
            catch (Exception ex) when (OperatingSystem.IsWindows()
                && IsAccessFailure(ex)
                && IsProgramDataRoot())
            {
                AppendInstallLog("ProgramData replace failed without elevation; extracting to this user folder first.", ex);
                HomeserverPaths.ForceUserLocalRoot();
                progress?.Report("Installing files (this user folder)…");
                EnsureDataLayout();
                ExtractPackage(zipPath, HomeserverPaths.AppDirectory);
            }
            EnsureHostExecutable();
            WriteHomeserverAppsettings(HomeserverPaths.DefaultPort);
            TryDelete(zipPath);

            progress?.Report("Starting Home Server service…");
            HomeserverInstallMode mode;
#if WINDOWS
            mode = await InstallWindowsServiceAsync(progress, cancellationToken);
#else
            mode = await StartAsServiceOrUserSessionAsync(cancellationToken);
            if (mode == HomeserverInstallMode.UserSession)
                await EnsureLanFirewallAsync(cancellationToken);
#endif

            var state = HomeserverState.Load();
            state.InstallMode = mode;
            state.InstalledVersion = manifest.Version;
            state.Port = HomeserverPaths.DefaultPort;
            state.BaseUrl = HomeserverPaths.DefaultBaseUrl;
            state.AskedAt ??= DateTimeOffset.UtcNow;
            state.InstalledAt = DateTimeOffset.UtcNow;
            state.DeclinedAt = null;
            state.OnboardingCompletedAt = null;
            state.Save();

            var restartRequired = await RetargetMauiToLocalHomeserverAsync(state.BaseUrl);
            ShouldPromptOnStartup = false;
            AppendInstallLog($"Install ok mode={mode} version={manifest.Version} restart={restartRequired}");

            var modeLabel = mode switch
            {
                HomeserverInstallMode.WindowsService => "Windows Service (starts automatically)",
                HomeserverInstallMode.Systemd => "systemd unit (starts automatically)",
                _ => "user session (starts at logon)"
            };
            var message = restartRequired
                ? $"Home Server installed ({modeLabel}) at {state.BaseUrl}. Sign out and restart to use it."
                : $"Home Server installed ({modeLabel}) at {state.BaseUrl}";
            return HomeserverInstallResult.Ok(
                message,
                mode,
                state.BaseUrl,
                manifest.Version,
                restartRequired: restartRequired);
        }
        catch (Exception ex)
        {
            AppendInstallLog("Install failed", ex);
            _logger.LogError(ex, "[Homeserver] Install failed");
            return HomeserverInstallResult.Fail(
                $"Home Server install failed: {FormatException(ex)} Log: {InstallLogPath}");
        }
    }

    public async Task<HomeserverInstallResult> UpdateIfNeededAsync(
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        PendingUpdateCheck = false;
        TryDelete(HomeserverPaths.PendingUpdateFlagPath);

        if (!IsSupported)
            return HomeserverInstallResult.Ok("Not supported.", HomeserverInstallMode.Unknown);

        var state = HomeserverState.Load();
        if (!state.IsInstalled)
            return HomeserverInstallResult.Ok("Home Server not installed.", state.InstallMode);

        try
        {
            progress?.Report("Checking Home Server updates…");
            var manifest = await GetFeedManifestAsync(cancellationToken);
            if (manifest is null)
                return HomeserverInstallResult.Ok("No Home Server feed available.", state.InstallMode);

            if (!IsNewerVersion(manifest.Version, state.InstalledVersion))
            {
                return HomeserverInstallResult.Ok(
                    $"Home Server is up to date ({state.InstalledVersion}).",
                    state.InstallMode,
                    state.BaseUrl,
                    state.InstalledVersion);
            }

            progress?.Report($"Updating Home Server to {manifest.Version}…");
            AppendInstallLog($"Update start version={manifest.Version} root={HomeserverPaths.RootDirectory}");
            await StopHostAsync(state.InstallMode, cancellationToken);
            KillHostProcesses();

            var zipPath = await DownloadPackageAsync(manifest, cancellationToken);
            ExtractPackage(zipPath, HomeserverPaths.AppDirectory);
            EnsureHostExecutable();
            WriteHomeserverAppsettings(state.Port);
            TryDelete(zipPath);

#if WINDOWS
            var started = await StartWindowsServiceAsync(progress, cancellationToken);
            if (!started)
            {
                state.Save();
                AppendInstallLog($"Update failed: service did not start version={manifest.Version}");
                return HomeserverInstallResult.Fail(
                    $"Home Server {manifest.Version} was installed but the Windows Service did not start. " +
                    $"Diagnostics: {InstallLogPath}");
            }

            state.InstallMode = HomeserverInstallMode.WindowsService;
#else
            await StartHostAsync(state.InstallMode, cancellationToken);
#endif

            state.InstalledVersion = manifest.Version;
            state.Save();
            AppendInstallLog($"Update ok version={manifest.Version}");

            return HomeserverInstallResult.Ok(
                $"Home Server updated to {manifest.Version}.",
                state.InstallMode,
                state.BaseUrl,
                manifest.Version);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Homeserver] Update failed");
            return HomeserverInstallResult.Fail($"Home Server update failed: {ex.Message}");
        }
    }

    public async Task<HomeserverInstallResult> StartAsync(CancellationToken cancellationToken = default)
    {
        if (!IsSupported)
            return HomeserverInstallResult.Fail("Home Server is only supported on Windows and Linux.");

        var state = HomeserverState.Load();
        if (!state.IsInstalled)
            return HomeserverInstallResult.Fail("Home Server is not installed.");

        try
        {
            await EnsureLanAccessAsync(cancellationToken);

#if WINDOWS
            // Validate the service path, repair it when it points at another install,
            // start it when stopped, and probe localhost:5150. No-op when healthy.
            var started = await StartWindowsServiceAsync(null, cancellationToken);
            if (!started)
            {
                return HomeserverInstallResult.Fail(
                    $"Home Server did not start. Diagnostics: {InstallLogPath}");
            }

            state.InstallMode = HomeserverInstallMode.WindowsService;
            state.Save();
            var restartRequired = await RetargetMauiToLocalHomeserverAsync(state.BaseUrl);
            return HomeserverInstallResult.Ok(
                "Home Server is running.",
                state.InstallMode,
                state.BaseUrl,
                state.InstalledVersion,
                restartRequired: restartRequired);
#else
            if (IsRunning())
            {
                return HomeserverInstallResult.Ok(
                    "Home Server is already running.",
                    state.InstallMode,
                    state.BaseUrl,
                    state.InstalledVersion);
            }

            await StartHostAsync(state.InstallMode, cancellationToken);
            await Task.Delay(800, cancellationToken);
            if (!IsRunning())
                return HomeserverInstallResult.Fail("Home Server did not start.");

            return HomeserverInstallResult.Ok(
                "Home Server started.",
                state.InstallMode,
                state.BaseUrl,
                state.InstalledVersion);
#endif
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Homeserver] Start failed");
            return HomeserverInstallResult.Fail($"Could not start Home Server: {ex.Message}");
        }
    }

    public async Task<HomeserverInstallResult> StopAsync(CancellationToken cancellationToken = default)
    {
        if (!IsSupported)
            return HomeserverInstallResult.Fail("Home Server is only supported on Windows and Linux.");

        var state = HomeserverState.Load();
        if (!state.IsInstalled)
            return HomeserverInstallResult.Fail("Home Server is not installed.");

        try
        {
            if (!IsRunning())
            {
                return HomeserverInstallResult.Ok(
                    "Home Server is already stopped.",
                    state.InstallMode,
                    state.BaseUrl,
                    state.InstalledVersion);
            }

            await StopHostAsync(state.InstallMode, cancellationToken);
            await Task.Delay(500, cancellationToken);
            return HomeserverInstallResult.Ok(
                "Home Server stopped. Login accounts on this PC are unchanged.",
                state.InstallMode,
                state.BaseUrl,
                state.InstalledVersion);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Homeserver] Stop failed");
            return HomeserverInstallResult.Fail($"Could not stop Home Server: {ex.Message}");
        }
    }

    public async Task<HomeserverInstallResult> UninstallAsync(CancellationToken cancellationToken = default)
    {
        if (!IsSupported)
            return HomeserverInstallResult.Fail("Home Server is only supported on Windows and Linux.");

        var state = HomeserverState.Load();
        var retarget = IsLoginServerThisHomeserver(_serverEndpoint?.BaseUrl);
        try
        {
#if WINDOWS
            await StopWindowsServiceIfRunningAsync(cancellationToken);
#endif
            await StopHostAsync(state.InstallMode, cancellationToken);
            await Task.Delay(800, cancellationToken);
#if WINDOWS
            await DeleteWindowsServiceAsync(cancellationToken);
#endif
            if (state.InstallMode == HomeserverInstallMode.Systemd)
                await DeleteSystemdUnitAsync(cancellationToken);

            RemoveUserStartupShortcut();
            await RemoveLanFirewallAsync(cancellationToken);
            DeleteInstallRoot();
#if WINDOWS
            if (Directory.Exists(HomeserverPaths.RootDirectory))
                await RemoveInstallRootElevatedAsync(cancellationToken);
#endif

            var restartRequired = false;
            if (retarget && _serverEndpoint is not null)
            {
                try
                {
                    restartRequired = await _serverEndpoint.SetBaseUrlAsync("https://wizionic.com", cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[Homeserver] Could not retarget login server after uninstall");
                }
            }

            var message = restartRequired
                ? "Home Server uninstalled and login data deleted. Login server set to wizionic.com. Restart Wizionic to connect."
                : "Home Server uninstalled and login data deleted.";
            _logger.LogInformation("[Homeserver] Uninstalled (data deleted).");
            return HomeserverInstallResult.Ok(
                message,
                HomeserverInstallMode.Unknown,
                restartRequired: restartRequired);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Homeserver] Uninstall failed");
            return HomeserverInstallResult.Fail($"Home Server uninstall failed: {ex.Message}");
        }
    }

    public async Task<HomeserverInstallResult> EnsureLanAccessAsync(CancellationToken cancellationToken = default)
    {
        if (!IsSupported)
            return HomeserverInstallResult.Ok("Not supported.", HomeserverInstallMode.Unknown);

        var state = HomeserverState.Load();
        if (!state.IsInstalled)
            return HomeserverInstallResult.Ok("Home Server not installed.", state.InstallMode);

        try
        {
            var bindChanged = NeedsLanBindRewrite(state.Port);
            if (bindChanged)
                WriteHomeserverAppsettings(state.Port);

            var firewallChanged = await EnsureLanFirewallAsync(cancellationToken);
            var envChanged = false;
#if WINDOWS
            if (state.InstallMode == HomeserverInstallMode.WindowsService)
                envChanged = await EnsureWindowsServiceListenEnvAsync(state.Port, cancellationToken);
#endif

            if ((bindChanged || envChanged) && IsRunning())
            {
                await StopHostAsync(state.InstallMode, cancellationToken);
                await StartHostAsync(state.InstallMode, cancellationToken);
                return HomeserverInstallResult.Ok(
                    "Home Server is now reachable on your network.",
                    state.InstallMode,
                    state.BaseUrl,
                    state.InstalledVersion);
            }

            if (bindChanged || envChanged)
            {
                return HomeserverInstallResult.Ok(
                    "Home Server will listen on the network the next time it starts.",
                    state.InstallMode,
                    state.BaseUrl,
                    state.InstalledVersion);
            }

            if (firewallChanged)
            {
                return HomeserverInstallResult.Ok(
                    "Opened the firewall so other devices can reach this Home Server.",
                    state.InstallMode,
                    state.BaseUrl,
                    state.InstalledVersion);
            }

            return HomeserverInstallResult.Ok(
                "LAN access already configured.",
                state.InstallMode,
                state.BaseUrl,
                state.InstalledVersion);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[Homeserver] Ensure LAN access failed");
            return HomeserverInstallResult.Fail($"Could not enable network access: {ex.Message}");
        }
    }

    public bool IsRunning()
    {
        if (!IsSupported)
            return false;

        var state = HomeserverState.Load();
        if (!state.IsInstalled)
            return false;

#if WINDOWS
        // Windows is service-only; check the service even if state.json is stale.
        if (WindowsServiceExists())
        {
            try
            {
                using var sc = new ServiceController(HomeserverPaths.ServiceName);
                return sc.Status is ServiceControllerStatus.Running or ServiceControllerStatus.StartPending;
            }
            catch
            {
                return false;
            }
        }

        return false;
#endif

        if (state.InstallMode == HomeserverInstallMode.Systemd)
            return IsSystemdUnitActive();

        return IsHostProcessRunning();
    }

    public async Task<bool> IsRespondingAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(4));
            using var resp = await _http.GetAsync(
                $"{HomeserverPaths.DefaultBaseUrl}/api/auth/setup-status", cts.Token);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public string? DiagnosticsLogPath => InstallLogPath;

    public HomeserverListenAddresses GetListenAddresses()
    {
        var state = HomeserverState.Load();
        var port = string.IsNullOrWhiteSpace(state.Port) ? HomeserverPaths.DefaultPort : state.Port;
        return HomeserverListenAddresses.Detect(port);
    }

    public bool IsLoginServerThisHomeserver(string? baseUrl)
    {
        if (!GetState().IsInstalled)
            return false;
        return GetListenAddresses().MatchesLoginServer(baseUrl);
    }

    public string? GetServiceStatusText()
    {
        if (!IsSupported)
            return null;

        var state = HomeserverState.Load();
        if (state.InstallMode == HomeserverInstallMode.Declined)
            return "Declined";
        if (!state.IsInstalled)
            return "Not installed";

        var local = state.BaseUrl;
#if WINDOWS
        if (state.InstallMode == HomeserverInstallMode.WindowsService)
        {
            try
            {
                using var sc = new ServiceController(HomeserverPaths.ServiceName);
                return $"Installed v{state.InstalledVersion ?? "?"} — Service {sc.Status} ({local})";
            }
            catch
            {
                return $"Installed v{state.InstalledVersion ?? "?"} — Service not found ({local})";
            }
        }
#endif

        if (state.InstallMode == HomeserverInstallMode.Systemd)
        {
            var active = IsSystemdUnitActive();
            return $"Installed v{state.InstalledVersion ?? "?"} — systemd {(active ? "active" : "inactive")} ({local})";
        }

        var running = IsHostProcessRunning();
        return $"Installed v{state.InstalledVersion ?? "?"} — User session {(running ? "running" : "stopped")} ({local})";
    }

    // ── feed / download ──────────────────────────────────────────────────

    private async Task<HomeserverFeedManifest?> GetFeedManifestAsync(CancellationToken ct)
    {
        var url = OperatingSystem.IsLinux()
            ? AppServerOptions.HomeserverLinuxManifestUrl
            : AppServerOptions.HomeserverWinManifestUrl;
        try
        {
            var manifest = await _http.GetFromJsonAsync<HomeserverFeedManifest>(url, ct);
            if (manifest is null || string.IsNullOrWhiteSpace(manifest.Version))
                return null;

            if (string.IsNullOrWhiteSpace(manifest.Url))
            {
                var rid = OperatingSystem.IsLinux() ? "linux-x64" : "win-x64";
                var fileName = string.IsNullOrWhiteSpace(manifest.FileName)
                    ? $"homeserver-{rid}-{manifest.Version}.zip"
                    : manifest.FileName;
                manifest.Url = AppServerOptions.GitHubLatestDownloadUrl(fileName);
            }

            return manifest;
        }
        catch (Exception ex)
        {
            AppendInstallLog($"Failed to read feed {url}", ex);
            _logger.LogWarning(ex, "[Homeserver] Failed to read feed {Url}", url);
            throw new InvalidOperationException(
                $"Could not read Home Server package list from {url}: {ex.Message}", ex);
        }
    }

    private async Task<string> DownloadPackageAsync(HomeserverFeedManifest manifest, CancellationToken ct)
    {
        var url = manifest.Url
            ?? throw new InvalidOperationException("Manifest has no package URL.");
        Directory.CreateDirectory(HomeserverPaths.RootDirectory);
        var zipPath = Path.Combine(Path.GetTempPath(), $"wizionic-homeserver-{manifest.Version}-{Guid.NewGuid():N}.zip");

        await using (var remote = await _http.GetStreamAsync(url, ct))
        await using (var file = File.Create(zipPath))
            await remote.CopyToAsync(file, ct);

        if (!string.IsNullOrWhiteSpace(manifest.Sha256))
        {
            await using var fs = File.OpenRead(zipPath);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)).ToLowerInvariant();
            if (!hash.Equals(manifest.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(zipPath);
                throw new InvalidOperationException("Home Server package hash mismatch.");
            }
        }

        return zipPath;
    }

    private static bool IsProgramDataRoot() =>
        string.Equals(
            Path.GetFullPath(HomeserverPaths.RootDirectory).TrimEnd('\\', '/'),
            Path.GetFullPath(HomeserverPaths.WindowsProgramDataRoot).TrimEnd('\\', '/'),
            StringComparison.OrdinalIgnoreCase);

    private static bool IsAccessFailure(Exception ex) =>
        ex is UnauthorizedAccessException or IOException;

    private static void ExtractPackage(string zipPath, string targetDir)
    {
        var staging = targetDir + ".staging";
        DeleteDirectoryRobust(staging);
        Directory.CreateDirectory(staging);

        ZipFile.ExtractToDirectory(zipPath, staging, overwriteFiles: true);

        var entries = Directory.GetFileSystemEntries(staging);
        if (entries.Length == 1 && Directory.Exists(entries[0]))
        {
            var inner = entries[0];
            var unwrap = staging + ".unwrap";
            DeleteDirectoryRobust(unwrap);
            Directory.Move(inner, unwrap);
            DeleteDirectoryRobust(staging);
            staging = unwrap;
        }

        if (Directory.Exists(targetDir))
        {
            var backup = targetDir + ".old";
            DeleteDirectoryRobust(backup);
            Directory.Move(targetDir, backup);
            try
            {
                Directory.Move(staging, targetDir);
                try { DeleteDirectoryRobust(backup); } catch { /* leftover .old is ok */ }
            }
            catch
            {
                if (Directory.Exists(targetDir))
                    DeleteDirectoryRobust(targetDir);
                Directory.Move(backup, targetDir);
                throw;
            }
        }
        else
        {
            Directory.Move(staging, targetDir);
        }

        if (!File.Exists(HomeserverPaths.HostExecutablePath) &&
            !File.Exists(Path.Combine(targetDir, "App.dll")))
        {
            throw new InvalidOperationException(
                $"Package did not contain host entrypoint at {HomeserverPaths.HostExecutablePath}");
        }
    }

    private static void EnsureHostExecutable()
    {
        var exe = HomeserverPaths.HostExecutablePath;
        if (!File.Exists(exe))
            return;

        if (OperatingSystem.IsLinux())
        {
            try
            {
                // Ensure +x for self-contained native host binary
                Process.Start(new ProcessStartInfo
                {
                    FileName = "chmod",
                    Arguments = $"+x \"{exe}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                })?.WaitForExit(5000);
            }
            catch
            {
                // best effort
            }
        }
    }

    private static void EnsureDataLayout()
    {
        Directory.CreateDirectory(HomeserverPaths.DataDirectory);
        Directory.CreateDirectory(HomeserverPaths.AppDirectory);
    }

    private static void WriteHomeserverAppsettings(string port)
    {
        Directory.CreateDirectory(HomeserverPaths.RootDirectory);
        var dbPath = HomeserverPaths.DatabasePath.Replace('\\', '/');
        var json = $$"""
            {
              "Urls": "http://0.0.0.0:{{port}}",
              "Homeserver": {
                "AllowHttpCookies": true
              },
              "ConnectionStrings": {
                "DefaultConnection": "Data Source={{dbPath}}"
              },
              "AiProviders": {
                "Proxied": []
              },
              "Logging": {
                "LogLevel": {
                  "Default": "Information",
                  "Microsoft.AspNetCore": "Warning"
                }
              },
              "Kestrel": {
                "Endpoints": {
                  "Http": {
                    "Url": "http://0.0.0.0:{{port}}"
                  }
                }
              }
            }
            """;
        File.WriteAllText(HomeserverPaths.AppsettingsPath, json);
    }

    // ── service / process control ────────────────────────────────────────

    private async Task<HomeserverInstallMode> StartAsServiceOrUserSessionAsync(CancellationToken ct)
    {
#if WINDOWS
        if (OperatingSystem.IsWindows())
        {
            var started = await StartWindowsServiceAsync(null, ct);
            if (!started)
                throw new InvalidOperationException(
                    "The Windows Service did not start. Home Server must run as a Windows Service.");

            return HomeserverInstallMode.WindowsService;
        }
#endif

        if (OperatingSystem.IsLinux())
        {
            if (await TryInstallAndStartSystemdAsync(ct))
                return HomeserverInstallMode.Systemd;

            _logger.LogWarning("[Homeserver] systemd install failed or elevation denied — using user-session fallback.");
            StartUserSessionHost();
            InstallUserStartupShortcut();
            return HomeserverInstallMode.UserSession;
        }

        StartUserSessionHost();
        InstallUserStartupShortcut();
        return HomeserverInstallMode.UserSession;
    }

#if WINDOWS
    /// <summary>
    /// Install/extract is done; provision the Windows Service, start it, and verify it answers.
    /// No user-session fallback: the Home Server is a service on Windows.
    /// </summary>
    private async Task<HomeserverInstallMode> InstallWindowsServiceAsync(
        IProgress<string>? progress, CancellationToken ct)
    {
        AppendInstallLog("Installing Windows Service (service only)");
        await StopWindowsServiceIfRunningAsync(ct);
        KillHostProcesses();

        if (!await WaitForPortFreeAsync(HomeserverPaths.DefaultPort, TimeSpan.FromSeconds(45), ct))
        {
            int.TryParse(HomeserverPaths.DefaultPort, out var portNumber);
            IsPortFree(portNumber, out var portError);
            throw new InvalidOperationException(
                portError ?? $"TCP {HomeserverPaths.DefaultPort} is still in use. Stop the program using it and try again.");
        }

        if (!await ProvisionWindowsServiceAsync(ct))
            throw new InvalidOperationException(
                "The Windows Service could not be installed. Windows may have blocked the elevation prompt.");

        if (!await WaitForWindowsServiceRunningAsync(TimeSpan.FromSeconds(60), ct))
        {
            AppendWindowsServiceDiagnostics("service not running after install");
            await StartWindowsServiceProcessAsync(ct);
            if (!await WaitForWindowsServiceRunningAsync(TimeSpan.FromSeconds(60), ct))
            {
                AppendWindowsServiceDiagnostics("service not running after retry");
                throw new InvalidOperationException(
                    "The Windows Service did not stay running.");
            }
        }

        progress?.Report("Waiting for Home Server to answer…");
        if (await WaitForReadyAsync(TimeSpan.FromSeconds(120), progress, ct))
        {
            AppendInstallLog("Windows Service ready");
            return HomeserverInstallMode.WindowsService;
        }

        // A cold first start can need a second attempt (DB creation / antivirus scan).
        AppendWindowsServiceDiagnostics("not answering after install");
        await StartWindowsServiceProcessAsync(ct);
        if (await WaitForReadyAsync(TimeSpan.FromSeconds(90), progress, ct))
        {
            AppendInstallLog("Windows Service ready after retry");
            return HomeserverInstallMode.WindowsService;
        }

        AppendWindowsServiceDiagnostics("not answering after retry");
        throw new InvalidOperationException(
            $$"""
            The Windows Service is running but the Home Server is not answering on http://localhost:{{HomeserverPaths.DefaultPort}}.
            """);
    }

    /// <summary>Start an existing install, repairing the service definition when needed.</summary>
    private async Task<bool> StartWindowsServiceAsync(IProgress<string>? progress, CancellationToken ct)
    {
        try
        {
            AppendInstallLog($"Start requested root={HomeserverPaths.RootDirectory}");

            var machineRoot = PathsEqual(
                HomeserverPaths.RootDirectory, HomeserverPaths.WindowsProgramDataRoot);
            if (!machineRoot || !ServiceDefinitionMatchesInstall())
            {
                AppendInstallLog(
                    $"Windows Service is missing, points at another install, or uses a per-user root " +
                    $"(machineRoot={machineRoot}); provisioning it again.");
                if (!await ProvisionWindowsServiceAsync(ct))
                    return false;

                progress?.Report("Waiting for Home Server to answer…");
                if (await WaitForWindowsServiceRunningAsync(TimeSpan.FromSeconds(60), ct) &&
                    await WaitForReadyAsync(TimeSpan.FromSeconds(90), progress, ct))
                {
                    AppendInstallLog("Windows Service ready after provisioning");
                    return true;
                }
            }

            if (await IsRespondingAsync(ct))
            {
                AppendInstallLog("Home Server already answering");
                return true;
            }

            await StopWindowsServiceIfRunningAsync(ct);
            KillHostProcesses();
            if (!await WaitForPortFreeAsync(HomeserverPaths.DefaultPort, TimeSpan.FromSeconds(30), ct))
            {
                AppendInstallLog($"TCP {HomeserverPaths.DefaultPort} is still in use; starting anyway");
            }

            await StartWindowsServiceProcessAsync(ct);

            if (!await WaitForWindowsServiceRunningAsync(TimeSpan.FromSeconds(60), ct))
            {
                AppendWindowsServiceDiagnostics("service not running after start");
                if (!await ProvisionWindowsServiceAsync(ct) ||
                    !await WaitForWindowsServiceRunningAsync(TimeSpan.FromSeconds(60), ct))
                {
                    AppendWindowsServiceDiagnostics("service not running after rebuild");
                    return false;
                }
            }

            progress?.Report("Waiting for Home Server to answer…");
            if (await WaitForReadyAsync(TimeSpan.FromSeconds(120), progress, ct))
            {
                AppendInstallLog("Windows Service ready");
                return true;
            }

            AppendWindowsServiceDiagnostics("service not answering after start");
            await StartWindowsServiceProcessAsync(ct);
            if (await WaitForReadyAsync(TimeSpan.FromSeconds(90), progress, ct))
            {
                AppendInstallLog("Windows Service ready after retry");
                return true;
            }

            AppendWindowsServiceDiagnostics("service not answering after retry");
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[Homeserver] Windows service start failed");
            AppendInstallLog("Windows Service start failed", ex);
            return false;
        }
    }

    /// <summary>
    /// Stops the existing service (if any), deletes it, recreates it with the current install path,
    /// applies ACLs so this user can read logs/write state and delete data on uninstall, then starts it.
    /// </summary>
    private async Task<bool> ProvisionWindowsServiceAsync(CancellationToken ct)
    {
        var root = HomeserverPaths.RootDirectory;
        var destRoot = HomeserverPaths.WindowsProgramDataRoot;
        var destExe = Path.Combine(destRoot, "app", "App.exe");
        var copyFiles = !PathsEqual(root, destRoot);
        var script = BuildWindowsServiceInstallScript(root, destRoot, destExe, copyFiles, startService: !copyFiles);

        AppendInstallLog(
            $"Provisioning service copy={copyFiles} src={root} dest={destRoot} exe={destExe}");
        AppendInstallLog($"--- service script ---{Environment.NewLine}{script}");
        var result = await RunElevatedCmdScriptAsync(script, ct);
        AppendInstallLog($"Service script marker={result.Ok} code={result.ExitCode}");
        if (!string.IsNullOrWhiteSpace(result.Output))
            AppendInstallLog(result.Output);

        if (!result.Ok)
        {
            AppendInstallLog("Elevated service install was cancelled, failed, or produced no result.");
            return false;
        }

        var scriptResult = ParseScriptResult(result.Output);
        if (scriptResult < 0)
        {
            // The script finished but did not write its result line. The service may
            // still have been created/started; verify it directly instead of failing.
            AppendInstallLog(
                "Service script did not report a result line; verifying the service directly.");
        }
        else if (scriptResult != 0)
        {
            AppendInstallLog("Service script reported an error; see the lines above.");
            return false;
        }

        if (copyFiles && File.Exists(destExe))
        {
            HomeserverPaths.ResetWindowsRootCache();
            AppendInstallLog($"Install root moved to {HomeserverPaths.RootDirectory}");
        }
        else if (copyFiles)
        {
            AppendInstallLog($"Service copy did not produce {destExe}; cannot start it.");
            return false;
        }

        if (!WindowsServiceExists() || !ServiceDefinitionMatchesInstall())
        {
            AppendInstallLog(
                "The Windows Service was not created with the expected executable path.");
            return false;
        }

        // Write the config from the final root so the service account's DB path is correct.
        WriteHomeserverAppsettings(HomeserverPaths.DefaultPort);

        if (copyFiles)
            await StartWindowsServiceProcessAsync(ct);

        return true;
    }

    private static int ParseScriptResult(string output)
    {
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("result=", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(line["result=".Length..], out var code))
            {
                return code;
            }
        }

        return -1;
    }

    private static string BuildWindowsServiceInstallScript(
        string srcRoot, string destRoot, string destExe, bool copyFiles, bool startService)
    {
        var userSid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
        var aclBlock = string.IsNullOrWhiteSpace(userSid)
            ? ""
            : $$"""
                icacls "{{destRoot}}" /grant *{{userSid}}:(OI)(CI)F /t /c /q >nul 2>&1
                if errorlevel 1 echo warn=acl>>"%WIZIONIC_RESULT%"
                """;
        var copyBlock = copyFiles
            ? $$"""
                takeown /f "{{destRoot}}" /r /d y >nul 2>&1
                icacls "{{destRoot}}" /grant *S-1-5-32-544:(OI)(CI)F /t /c /q >nul 2>&1
                rmdir /s /q "{{destRoot}}"
                if exist "{{destRoot}}" goto failrmdir
                mkdir "{{destRoot}}"
                robocopy "{{srcRoot}}" "{{destRoot}}" /E /NFL /NDL /NJH /NJS /nc /ns /np
                """
            : "";
        var startBlock = startService
            ? """
                sc.exe start "%SVC%"
                echo startExit=%ERRORLEVEL%>>"%WIZIONIC_RESULT%"
                """
            : """
                rem start deferred until appsettings is rewritten for the final root
                """;

        // No `exit /b` in this body: the helper appends the marker line after it.
        var body = $$"""
            setlocal EnableExtensions
            set "SVC={{HomeserverPaths.ServiceName}}"
            set "EXE={{destExe}}"
            set "CODE=0"
            > "%WIZIONIC_RESULT%" echo begin

            sc.exe query "%SVC%" >nul 2>&1
            if errorlevel 1 goto create
            echo existing=yes>>"%WIZIONIC_RESULT%"
            sc.exe stop "%SVC%" >nul 2>&1
            set /a tries=0
            :deleteloop
            sc.exe delete "%SVC%" >nul 2>&1
            sc.exe query "%SVC%" >nul 2>&1
            if errorlevel 1 goto create
            set /a tries+=1
            if %tries% GEQ 60 goto faildelete
            ping -n 2 127.0.0.1 >nul
            goto deleteloop

            :create
            {{copyBlock}}
            {{aclBlock}}
            sc.exe create "%SVC%" binPath= "%EXE%" start= auto DisplayName= "{{HomeserverPaths.ServiceDisplayName}}"
            if errorlevel 1 goto failcreate
            sc.exe description "%SVC%" "Wizionic local login server and website" >nul 2>&1
            reg.exe add "HKLM\SYSTEM\CurrentControlSet\Services\%SVC%" /v Environment /t REG_MULTI_SZ /d "ASPNETCORE_URLS=http://0.0.0.0:{{HomeserverPaths.DefaultPort}}\0APP_HOMESERVER=1" /f >nul 2>&1
            if errorlevel 1 echo warn=reg-env>>"%WIZIONIC_RESULT%"
            netsh advfirewall firewall delete rule name="{{HomeserverPaths.FirewallRuleName}}" >nul 2>&1
            netsh advfirewall firewall add rule name="{{HomeserverPaths.FirewallRuleName}}" dir=in action=allow protocol=TCP localport={{HomeserverPaths.DefaultPort}} profile=any enable=yes >nul 2>&1
            if errorlevel 1 echo warn=firewall>>"%WIZIONIC_RESULT%"
            {{startBlock}}
            goto done

            :faildelete
            set "CODE=3"
            echo error=delete-timeout>>"%WIZIONIC_RESULT%"
            goto done
            :failcreate
            set "CODE=4"
            echo error=create>>"%WIZIONIC_RESULT%"
            goto done
            :failrmdir
            set "CODE=5"
            echo error=rmdir>>"%WIZIONIC_RESULT%"
            goto done

            :done
            echo result=%CODE%>>"%WIZIONIC_RESULT%"
            """;

        // Batch labels must start in the first column; strip the C# indentation and
        // normalize line endings so we never emit a stray CR before the CRLF.
        return string.Join(
            Environment.NewLine,
            body.Replace("\r\n", "\n")
                .Split('\n')
                .Select(static line => line.TrimStart().TrimEnd('\r')));
    }

    private static bool PathsEqual(string a, string b) =>
        string.Equals(
            Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    private static bool ServiceDefinitionMatchesInstall()
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "reg.exe",
                Arguments =
                    $"query \"HKLM\\SYSTEM\\CurrentControlSet\\Services\\{HomeserverPaths.ServiceName}\" /v ImagePath",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            });
            if (proc is null)
                return false;

            var output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(5000);
            return proc.ExitCode == 0 &&
                   output.Contains(HomeserverPaths.HostExecutablePath, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool WindowsServiceExists()
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "reg.exe",
                Arguments = $"query \"HKLM\\SYSTEM\\CurrentControlSet\\Services\\{HomeserverPaths.ServiceName}\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            });
            if (proc is null)
                return false;

            proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(5000);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsWindowsServiceRunning()
    {
        try
        {
            using var sc = new ServiceController(HomeserverPaths.ServiceName);
            sc.Refresh();
            return sc.Status == ServiceControllerStatus.Running;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<bool> WaitForWindowsServiceRunningAsync(TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        do
        {
            if (IsWindowsServiceRunning())
                return true;

            await Task.Delay(1000, ct);
        } while (DateTimeOffset.UtcNow < deadline);

        return false;
    }

    private async Task<bool> StartWindowsServiceProcessAsync(CancellationToken ct)
    {
        var ok = await RunElevatedWindowsAsync("sc.exe", $"start {HomeserverPaths.ServiceName}", ct);
        AppendInstallLog($"sc start ok={ok}");
        return ok;
    }

    private async Task StopWindowsServiceIfRunningAsync(CancellationToken ct)
    {
        try
        {
            using var sc = new ServiceController(HomeserverPaths.ServiceName);
            if (sc.Status is ServiceControllerStatus.Running
                or ServiceControllerStatus.StartPending
                or ServiceControllerStatus.StopPending)
            {
                AppendInstallLog($"Stopping Windows Service (status={sc.Status})");
                await RunElevatedWindowsAsync("sc.exe", $"stop {HomeserverPaths.ServiceName}", ct);
                await Task.Delay(500, ct);
            }
        }
        catch
        {
            // Not installed / inaccessible — nothing to stop.
        }
    }

    private async Task DeleteWindowsServiceAsync(CancellationToken ct)
    {
        AppendInstallLog("Deleting Windows Service");
        await StopWindowsServiceIfRunningAsync(ct);

        if (WindowsServiceExists())
        {
            // Delete once; the service disappears asynchronously. Do not re-prompt every second.
            await RunElevatedWindowsAsync(
                "sc.exe",
                $"delete {HomeserverPaths.ServiceName}",
                ct,
                acceptAnyExitCode: true);
        }

        for (var attempt = 1; attempt <= 30 && WindowsServiceExists(); attempt++)
            await Task.Delay(1000, ct);

        var existsAfterDelete = WindowsServiceExists();
        AppendInstallLog($"Service exists after delete={existsAfterDelete}");
        if (existsAfterDelete)
        {
            throw new InvalidOperationException(
                "The Windows Service could not be deleted. Stop it in Services and try again.");
        }
    }

    private async Task RemoveInstallRootElevatedAsync(CancellationToken ct)
    {
        var root = HomeserverPaths.RootDirectory;
        if (!Directory.Exists(root))
            return;

        var script = $$"""
            setlocal EnableExtensions
            rmdir /s /q "{{root}}"
            echo result=%ERRORLEVEL%>>"%WIZIONIC_RESULT%"
            """;
        var result = await RunElevatedCmdScriptAsync(script, ct);
        AppendInstallLog($"Elevated root cleanup root={root} marker={result.Ok} code={result.ExitCode}");
        HomeserverPaths.ResetWindowsRootCache();
    }

    private async Task<bool> WaitForPortFreeAsync(string port, TimeSpan timeout, CancellationToken ct)
    {
        if (!int.TryParse(port, out var portNumber))
            portNumber = 5150;

        var deadline = DateTimeOffset.UtcNow + timeout;
        do
        {
            if (IsPortFree(portNumber, out _))
                return true;
            await Task.Delay(1000, ct);
        } while (DateTimeOffset.UtcNow < deadline);

        return false;
    }

    private static bool IsPortFree(int port, out string? error)
    {
        try
        {
            var listener = new TcpListener(IPAddress.Any, port);
            listener.Server.SetSocketOption(
                SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            listener.Start();
            listener.Stop();
            error = null;
            return true;
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AccessDenied)
        {
            error = $"TCP {port} is reserved or blocked by Windows. If Hyper-V/WSL/Docker is installed, " +
                    $"run 'netsh int ipv4 show excludedportrange protocol=tcp' and free the range.";
            return false;
        }
        catch (SocketException)
        {
            error = $"TCP {port} is already in use by another program.";
            return false;
        }
    }

    private async Task<bool> WaitForReadyAsync(
        TimeSpan timeout, IProgress<string>? progress, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        var attempt = 0;
        do
        {
            ct.ThrowIfCancellationRequested();
            attempt++;
            if (await IsRespondingAsync(ct))
            {
                AppendInstallLog($"Home Server answered after {attempt} probe(s)");
                return true;
            }

            progress?.Report($"Waiting for Home Server… ({attempt * 2}s)");
            await Task.Delay(2000, ct);
        } while (DateTimeOffset.UtcNow < deadline);

        AppendInstallLog($"Home Server did not answer within {timeout.TotalSeconds:0}s");
        return false;
    }

    private void AppendWindowsServiceDiagnostics(string reason)
    {
        AppendInstallLog($"--- Windows Service diagnostics: {reason} ---");
        AppendProcessOutput("sc.exe", $"queryex {HomeserverPaths.ServiceName}");
        AppendProcessOutput("sc.exe", $"qc {HomeserverPaths.ServiceName}");
        AppendProcessOutput(
            "wevtutil",
            "qe System /q:\"*[System[(Provider[@Name='Service Control Manager'])]]\" /c:12 /rd:true /f:text",
            maxChars: 6000);
        AppendProcessOutput(
            "wevtutil",
            "qe Application /q:\"*[System[TimeCreated[timediff(@SystemTime) <= 1800000]]]\" /c:20 /rd:true /f:text",
            maxChars: 8000);
        AppendHostLogTail();
    }

    private void AppendProcessOutput(string fileName, string arguments, int timeoutMs = 5000, int maxChars = 4000)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            });
            if (proc is null)
                return;

            var output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(timeoutMs);
            if (string.IsNullOrWhiteSpace(output))
                output = proc.StandardError.ReadToEnd();

            if (output.Length > maxChars)
                output = output[^maxChars..];

            AppendInstallLog($"$ {fileName} {arguments}{Environment.NewLine}{output}");
        }
        catch (Exception ex)
        {
            AppendInstallLog($"Could not run {fileName} {arguments}", ex);
        }
    }

    private void AppendHostLogTail()
    {
        try
        {
            var path = Path.Combine(HomeserverPaths.DataDirectory, "logs", "host.log");
            if (!File.Exists(path))
            {
                AppendInstallLog($"Host log not found: {path}");
                return;
            }

            using var fs = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = (int)Math.Min(fs.Length, 16000);
            fs.Seek(-length, SeekOrigin.End);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            AppendInstallLog($"--- {path} (tail) ---{Environment.NewLine}{reader.ReadToEnd()}");
        }
        catch (Exception ex)
        {
            AppendInstallLog("Could not read host log", ex);
        }
    }
#endif

    private async Task<bool> TryInstallAndStartSystemdAsync(CancellationToken ct)
    {
        try
        {
            var unitPath = Path.Combine(Path.GetTempPath(), HomeserverPaths.SystemdUnitFileName);
            var userName = Environment.UserName;
            var exe = HomeserverPaths.HostExecutablePath;
            var workDir = HomeserverPaths.AppDirectory;
            // Prefer native host; fall back to dotnet App.dll if only DLL published.
            var execStart = File.Exists(exe)
                ? exe
                : $"dotnet {Path.Combine(workDir, "App.dll")}";

            var unit = $"""
                [Unit]
                Description={HomeserverPaths.ServiceDisplayName}
                After=network-online.target
                Wants=network-online.target

                [Service]
                Type=notify
                User={userName}
                WorkingDirectory={workDir}
                ExecStart={execStart}
                Restart=on-failure
                RestartSec=5
                Environment=ASPNETCORE_ENVIRONMENT=Production
                Environment=DOTNET_PrintStackToConsoleOnException=1
                Environment=APP_HOMESERVER=1
                Environment=ASPNETCORE_URLS=http://0.0.0.0:{HomeserverPaths.DefaultPort}
                # HomeserverPaths.AppsettingsPath is under the user's LocalApplicationData
                # and is loaded by the host when present.

                [Install]
                WantedBy=multi-user.target
                """;
            await File.WriteAllTextAsync(unitPath, unit, ct);

            var dest = $"/etc/systemd/system/{HomeserverPaths.SystemdUnitFileName}";
            var script = $"""
                set -e
                cp '{unitPath}' '{dest}'
                systemctl daemon-reload
                systemctl enable '{HomeserverPaths.SystemdUnitName}.service'
                systemctl restart '{HomeserverPaths.SystemdUnitName}.service' || systemctl start '{HomeserverPaths.SystemdUnitName}.service'
                """;

            if (!await RunElevatedLinuxAsync(script, ct, timeoutMs: 60_000))
                return false;

            await Task.Delay(1500, ct);
            return IsSystemdUnitActive();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[Homeserver] systemd path failed");
            return false;
        }
    }

    private async Task DeleteSystemdUnitAsync(CancellationToken ct)
    {
        var script = $"""
            systemctl stop '{HomeserverPaths.SystemdUnitName}.service' 2>/dev/null || true
            systemctl disable '{HomeserverPaths.SystemdUnitName}.service' 2>/dev/null || true
            rm -f '/etc/systemd/system/{HomeserverPaths.SystemdUnitFileName}'
            systemctl daemon-reload 2>/dev/null || true
            """;
        await RunElevatedLinuxAsync(script, ct, timeoutMs: 60_000);
    }

    private static bool IsSystemdUnitActive()
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "systemctl",
                Arguments = $"is-active {HomeserverPaths.SystemdUnitName}.service",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            });
            if (proc is null)
                return false;
            var output = proc.StandardOutput.ReadToEnd().Trim();
            proc.WaitForExit(5000);
            return output.Equals("active", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private async Task StartHostAsync(HomeserverInstallMode mode, CancellationToken ct)
    {
#if WINDOWS
        // Windows is service-only; ignore a stale state mode from an older per-user install.
        await RunElevatedWindowsAsync("sc.exe", $"start {HomeserverPaths.ServiceName}", ct);
        return;
#endif
        if (mode == HomeserverInstallMode.Systemd)
        {
            await RunElevatedLinuxAsync(
                $"systemctl start '{HomeserverPaths.SystemdUnitName}.service'",
                ct,
                timeoutMs: 30_000);
            return;
        }

        StartUserSessionHost();
    }

    private async Task StopHostAsync(HomeserverInstallMode mode, CancellationToken ct)
    {
#if WINDOWS
        if (WindowsServiceExists())
        {
            try
            {
                using var sc = new ServiceController(HomeserverPaths.ServiceName);
                if (sc.Status is ServiceControllerStatus.Running or ServiceControllerStatus.StartPending)
                {
                    await RunElevatedWindowsAsync("sc.exe", $"stop {HomeserverPaths.ServiceName}", ct);
                    await Task.Delay(1000, ct);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "[Homeserver] Stop service note");
            }
        }

        KillHostProcesses();
        return;
#endif
        if (mode == HomeserverInstallMode.Systemd)
        {
            await RunElevatedLinuxAsync(
                $"systemctl stop '{HomeserverPaths.SystemdUnitName}.service' || true",
                ct,
                timeoutMs: 30_000);
            return;
        }

        KillHostProcesses();
    }

    private void StartUserSessionHost()
    {
        var exe = HomeserverPaths.HostExecutablePath;
        var dll = Path.Combine(HomeserverPaths.AppDirectory, "App.dll");
        if (!File.Exists(exe) && !File.Exists(dll))
            throw new InvalidOperationException("Home Server executable not found.");

        if (IsHostProcessRunning())
            return;

        ProcessStartInfo psi;
        if (File.Exists(exe))
        {
            psi = new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = HomeserverPaths.AppDirectory,
                UseShellExecute = false,
                CreateNoWindow = true
            };
        }
        else
        {
            psi = new ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments = $"\"{dll}\"",
                WorkingDirectory = HomeserverPaths.AppDirectory,
                UseShellExecute = false,
                CreateNoWindow = true
            };
        }

        psi.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        psi.Environment["APP_HOMESERVER"] = "1";
        psi.Environment["ASPNETCORE_URLS"] = $"http://0.0.0.0:{HomeserverPaths.DefaultPort}";
        Process.Start(psi);
    }

    private static bool IsHostProcessRunning()
    {
        try
        {
            return Process.GetProcessesByName("App")
                .Any(p =>
                {
                    try
                    {
                        return p.MainModule?.FileName?.StartsWith(
                            HomeserverPaths.AppDirectory,
                            StringComparison.OrdinalIgnoreCase) == true;
                    }
                    catch
                    {
                        return false;
                    }
                });
        }
        catch
        {
            return false;
        }
    }

    private static void KillHostProcesses()
    {
        var appRoots = HomeserverPaths.AllRootDirectories
            .Select(r => Path.Combine(r, "app") + Path.DirectorySeparatorChar)
            .ToArray();

        foreach (var p in Process.GetProcessesByName("App"))
        {
            try
            {
                var path = p.MainModule?.FileName;
                if (path is not null &&
                    appRoots.Any(root => path.StartsWith(root, StringComparison.OrdinalIgnoreCase)))
                {
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(5000);
                }
            }
            catch
            {
                // best effort
            }
        }
    }

    private static void InstallUserStartupShortcut()
    {
        if (OperatingSystem.IsWindows())
        {
            var cmdPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                "Wizionic Home Server.cmd");
            var cmd = $"""
                @echo off
                start "" /D "{HomeserverPaths.AppDirectory}" "{HomeserverPaths.HostExecutablePath}"
                """;
            File.WriteAllText(cmdPath, cmd.Trim() + Environment.NewLine);
            return;
        }

        if (OperatingSystem.IsLinux())
        {
            var desktopPath = HomeserverPaths.LinuxAutostartDesktopPath;
            Directory.CreateDirectory(Path.GetDirectoryName(desktopPath)!);
            var exec = File.Exists(HomeserverPaths.HostExecutablePath)
                ? HomeserverPaths.HostExecutablePath
                : $"dotnet {Path.Combine(HomeserverPaths.AppDirectory, "App.dll")}";
            var desktop = $"""
                [Desktop Entry]
                Type=Application
                Name=Wizionic Home Server
                Comment=Local Wizionic login server and website
                Exec={exec}
                Path={HomeserverPaths.AppDirectory}
                Terminal=false
                X-GNOME-Autostart-enabled=true
                """;
            File.WriteAllText(desktopPath, desktop);
        }
    }

    private static void RemoveUserStartupShortcut()
    {
        if (OperatingSystem.IsWindows())
        {
            TryDelete(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                "Wizionic Home Server.cmd"));
        }

        if (OperatingSystem.IsLinux())
            TryDelete(HomeserverPaths.LinuxAutostartDesktopPath);
    }

    private async Task<bool> RetargetMauiToLocalHomeserverAsync(string baseUrl)
    {
        try
        {
            if (_serverEndpoint is not null)
            {
                var restartRequired = await _serverEndpoint.SetBaseUrlAsync(baseUrl);
                _logger.LogInformation("[Homeserver] Login server set via endpoint to {BaseUrl}", baseUrl);
                return restartRequired;
            }

            var path = Path.Combine(MauiAppData.Directory, "appsettings.Local.json");
            Directory.CreateDirectory(MauiAppData.Directory);
            var updateFeed = AppServerOptions.GitHubRepoUrl;
            var json = JsonSerializer.Serialize(new
            {
                AppServer = new
                {
                    BaseUrl = baseUrl,
                    UpdateFeedUrl = updateFeed
                }
            }, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(path, json);
            _logger.LogInformation("[Homeserver] Wrote MAUI local override {Path} BaseUrl={BaseUrl}", path, baseUrl);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[Homeserver] Could not retarget MAUI BaseUrl");
            return true;
        }
    }

    // ── elevation helpers ────────────────────────────────────────────────

#if WINDOWS
    private sealed record ElevatedScriptResult(bool Ok, int ExitCode, string Output);

    private async Task<ElevatedScriptResult> RunElevatedCmdScriptAsync(
        string scriptBody, CancellationToken ct)
    {
        var marker = Path.Combine(Path.GetTempPath(), $"wizionic-elev-{Guid.NewGuid():N}.exit");
        var resultPath = Path.Combine(Path.GetTempPath(), $"wizionic-elev-{Guid.NewGuid():N}.log");
        TryDelete(marker);
        TryDelete(resultPath);
        var bat = Path.Combine(Path.GetTempPath(), $"wizionic-elev-{Guid.NewGuid():N}.cmd");
        var batBody = $"""
            @echo off
            set "WIZIONIC_RESULT={resultPath}"
            {scriptBody}
            echo %ERRORLEVEL%> "{marker}"
            """;
        await File.WriteAllTextAsync(bat, batBody, ct);
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = bat,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc is null)
                return new ElevatedScriptResult(false, -1, "Elevated process did not start.");

            await proc.WaitForExitAsync(ct);
            var output = File.Exists(resultPath)
                ? await File.ReadAllTextAsync(resultPath, ct)
                : "";
            var markerText = File.Exists(marker)
                ? (await File.ReadAllTextAsync(marker, ct)).Trim()
                : null;
            var code = int.TryParse(markerText, out var parsed) ? parsed : -1;
            return new ElevatedScriptResult(markerText is not null, code, output);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return new ElevatedScriptResult(false, -1, "Elevation was cancelled: " + ex.Message);
        }
        catch (Exception ex)
        {
            return new ElevatedScriptResult(false, -1, "Elevated process failed: " + ex.Message);
        }
        finally
        {
            TryDelete(bat);
            TryDelete(marker);
            TryDelete(resultPath);
        }
    }

    private static async Task<bool> RunElevatedWindowsAsync(
        string fileName,
        string arguments,
        CancellationToken ct,
        bool acceptAnyExitCode = false)
    {
        var marker = Path.Combine(Path.GetTempPath(), $"wizionic-elev-{Guid.NewGuid():N}.exit");
        TryDelete(marker);

        var bat = Path.Combine(Path.GetTempPath(), $"wizionic-elev-{Guid.NewGuid():N}.cmd");
        var batBody = $"""
            @echo off
            {fileName} {arguments}
            echo %ERRORLEVEL%> "{marker}"
            """;
        await File.WriteAllTextAsync(bat, batBody, ct);

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = bat,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc is null)
                return false;

            await proc.WaitForExitAsync(ct);

            if (!File.Exists(marker))
                return false;

            if (acceptAnyExitCode)
                return true;

            var codeText = (await File.ReadAllTextAsync(marker, ct)).Trim();
            return int.TryParse(codeText, out var code) && code == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
        finally
        {
            TryDelete(bat);
            TryDelete(marker);
        }
    }
#endif

    /// <summary>
    /// Runs a shell script with elevation (pkexec preferred, then sudo).
    /// </summary>
    private async Task<bool> RunElevatedLinuxAsync(string scriptBody, CancellationToken ct, int timeoutMs)
    {
        var scriptPath = Path.Combine(Path.GetTempPath(), $"wizionic-elev-{Guid.NewGuid():N}.sh");
        await File.WriteAllTextAsync(scriptPath, "#!/bin/bash\n" + scriptBody + "\n", ct);
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "chmod",
                Arguments = $"+x \"{scriptPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            })?.WaitForExit(3000);

            // Prefer graphical polkit elevation when available.
            foreach (var (file, args) in new[]
                     {
                         ("pkexec", $"bash \"{scriptPath}\""),
                         ("sudo", $"-n bash \"{scriptPath}\""),
                         ("sudo", $"bash \"{scriptPath}\"")
                     })
            {
                if (!CommandExists(file))
                    continue;

                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = file,
                        Arguments = args,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    };
                    using var proc = Process.Start(psi);
                    if (proc is null)
                        continue;

                    using var reg = ct.Register(() => { try { proc.Kill(true); } catch { } });
                    var finished = await Task.Run(() => proc.WaitForExit(timeoutMs), ct);
                    if (!finished)
                    {
                        try { proc.Kill(true); } catch { }
                        continue;
                    }

                    if (proc.ExitCode == 0)
                        return true;

                    var err = await proc.StandardError.ReadToEndAsync(ct);
                    _logger.LogDebug("[Homeserver] Elevated {File} exited {Code}: {Err}", file, proc.ExitCode, err);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "[Homeserver] Elevation via {File} failed", file);
                }
            }

            return false;
        }
        finally
        {
            TryDelete(scriptPath);
        }
    }

    private static bool CommandExists(string name)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "which",
                Arguments = name,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            });
            if (proc is null)
                return false;
            var output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(3000);
            return proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(output);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsNewerVersion(string candidate, string? current)
    {
        if (string.IsNullOrWhiteSpace(current))
            return true;

        static Version Parse(string v)
        {
            var core = v.Split('+', '-')[0];
            return Version.TryParse(core, out var parsed) ? parsed : new Version(0, 0);
        }

        return Parse(candidate) > Parse(current);
    }

    private static bool NeedsLanBindRewrite(string port)
    {
        var path = HomeserverPaths.AppsettingsPath;
        if (!File.Exists(path))
            return true;

        var text = File.ReadAllText(path);
        if (text.Contains("127.0.0.1", StringComparison.Ordinal) ||
            text.Contains("localhost:", StringComparison.OrdinalIgnoreCase))
            return true;

        var p = string.IsNullOrWhiteSpace(port) ? HomeserverPaths.DefaultPort : port.Trim();
        // Installed 0.2.x hosts honor "Urls" more reliably than Kestrel:Endpoints with "*".
        if (text.Contains($"\"Urls\": \"http://0.0.0.0:{p}\"", StringComparison.Ordinal) ||
            text.Contains($"http://0.0.0.0:{p}", StringComparison.Ordinal))
            return false;

        return true;
    }

#if WINDOWS
    private async Task<bool> EnsureWindowsServiceListenEnvAsync(string port, CancellationToken ct)
    {
        var p = string.IsNullOrWhiteSpace(port) ? HomeserverPaths.DefaultPort : port.Trim();
        if (WindowsServiceListenEnvConfigured(p))
            return false;

        var args =
            $"add \"HKLM\\SYSTEM\\CurrentControlSet\\Services\\{HomeserverPaths.ServiceName}\" " +
            $"/v Environment /t REG_MULTI_SZ " +
            $"/d \"ASPNETCORE_URLS=http://0.0.0.0:{p}\\0APP_HOMESERVER=1\" /f";
        var ok = await RunElevatedWindowsAsync("reg.exe", args, ct);
        if (!ok)
        {
            _logger.LogWarning(
                "[Homeserver] Could not set ASPNETCORE_URLS on the Windows Service. LAN bind may still be loopback.");
            return false;
        }

        return true;
    }

    private static bool WindowsServiceListenEnvConfigured(string port)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "reg.exe",
                Arguments =
                    $"query \"HKLM\\SYSTEM\\CurrentControlSet\\Services\\{HomeserverPaths.ServiceName}\" /v Environment",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            });
            if (proc is null)
                return false;
            var output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(5000);
            return proc.ExitCode == 0 &&
                   output.Contains($"ASPNETCORE_URLS=http://0.0.0.0:{port}", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
#endif

    private async Task<bool> EnsureLanFirewallAsync(CancellationToken ct)
    {
#if WINDOWS
        if (OperatingSystem.IsWindows())
        {
            if (WindowsFirewallRuleAllowsLan())
                return false;

            var args =
                $"advfirewall firewall delete rule name=\"{HomeserverPaths.FirewallRuleName}\" & " +
                $"netsh advfirewall firewall add rule name=\"{HomeserverPaths.FirewallRuleName}\" " +
                $"dir=in action=allow protocol=TCP localport={HomeserverPaths.DefaultPort} profile=any enable=yes";
            var ok = await RunElevatedWindowsAsync("netsh", args, ct, acceptAnyExitCode: true);
            if (!ok || !WindowsFirewallRuleAllowsLan())
            {
                _logger.LogWarning(
                    "[Homeserver] Could not add Windows Firewall rule. Other devices on the LAN may not connect.");
                return false;
            }
            return true;
        }
#endif
        if (OperatingSystem.IsLinux())
            return await EnsureLinuxFirewallAsync(ct);

        return false;
    }

    private async Task RemoveLanFirewallAsync(CancellationToken ct)
    {
#if WINDOWS
        if (OperatingSystem.IsWindows())
        {
            await RunElevatedWindowsAsync(
                "netsh",
                $"advfirewall firewall delete rule name=\"{HomeserverPaths.FirewallRuleName}\"",
                ct,
                acceptAnyExitCode: true);
            return;
        }
#endif
        if (OperatingSystem.IsLinux() && CommandExists("ufw"))
        {
            await RunElevatedLinuxAsync(
                $"ufw delete allow {HomeserverPaths.DefaultPort}/tcp || true",
                ct,
                timeoutMs: 15_000);
        }
    }

#if WINDOWS
    private static bool WindowsFirewallRuleAllowsLan()
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "netsh",
                Arguments = $"advfirewall firewall show rule name=\"{HomeserverPaths.FirewallRuleName}\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            });
            if (proc is null)
                return false;
            var output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(5000);
            if (proc.ExitCode != 0 ||
                !output.Contains(HomeserverPaths.FirewallRuleName, StringComparison.OrdinalIgnoreCase))
                return false;

            // Home Wi-Fi is often classified as Public; Private-only rules do not apply.
            return output.Contains("Public", StringComparison.OrdinalIgnoreCase)
                   || output.Contains("Any", StringComparison.OrdinalIgnoreCase)
                   || output.Contains("All", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
#endif

    private async Task<bool> EnsureLinuxFirewallAsync(CancellationToken ct)
    {
        if (!CommandExists("ufw"))
            return false;

        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "ufw",
                Arguments = "status",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            });
            if (proc is null)
                return false;
            var output = await proc.StandardOutput.ReadToEndAsync(ct);
            proc.WaitForExit(5000);
            if (!output.Contains("Status: active", StringComparison.OrdinalIgnoreCase))
                return false;
            if (output.Contains(HomeserverPaths.DefaultPort, StringComparison.Ordinal))
                return false;

            return await RunElevatedLinuxAsync(
                $"ufw allow {HomeserverPaths.DefaultPort}/tcp comment 'Wizionic Home Server'",
                ct,
                timeoutMs: 15_000);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[Homeserver] ufw probe failed");
            return false;
        }
    }

    /// <summary>
    /// Incomplete uninstall can leave homeserver.db (and a running process) while
    /// state.json says "not installed". A later wizard install would skip first-admin.
    /// </summary>
    private async Task ClearStaleInstallAsync(CancellationToken ct)
    {
        try
        {
            await StopHostAsync(HomeserverInstallMode.WindowsService, ct);
        }
        catch { /* best effort */ }

        try
        {
            await StopHostAsync(HomeserverInstallMode.UserSession, ct);
        }
        catch { /* best effort */ }

        try { await Task.Delay(400, ct); }
        catch { /* ignore */ }

        KillHostProcesses();
        foreach (var root in HomeserverPaths.AllRootDirectories)
        {
            TryDeleteDirectory(Path.Combine(root, "app"));
            TryDeleteDirectory(Path.Combine(root, "app.old"));
            TryDeleteDirectory(Path.Combine(root, "app.staging"));
        }

        TryDelete(HomeserverPaths.DatabasePath);
        TryDeleteDirectory(HomeserverPaths.DataDirectory);
        TryDelete(HomeserverPaths.StateFilePath);
    }

    private void DeleteInstallRoot()
    {
        TryDeleteDirectory(HomeserverPaths.AppDirectory);
        TryDeleteDirectory(HomeserverPaths.DataDirectory);
        TryDelete(HomeserverPaths.StateFilePath);
        TryDelete(HomeserverPaths.AppsettingsPath);
        TryDelete(HomeserverPaths.PendingUpdateFlagPath);
        TryDeleteDirectory(HomeserverPaths.RootDirectory);
    }

    private void TryDeleteDirectory(string path)
    {
        try
        {
            DeleteDirectoryRobust(path);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[Homeserver] Could not fully delete {Path}", path);
        }
    }

    private static void DeleteDirectoryRobust(string path)
    {
        if (!Directory.Exists(path))
            return;

        Exception? last = null;
        for (var i = 0; i < 6; i++)
        {
            try
            {
                NormalizeDirectoryAttributes(path);
                Directory.Delete(path, recursive: true);
                if (!Directory.Exists(path))
                    return;
            }
            catch (Exception ex)
            {
                last = ex;
                Thread.Sleep(200 * (i + 1));
            }
        }

        NormalizeDirectoryAttributes(path);
        if (last is not null)
            throw last;
        Directory.Delete(path, recursive: true);
    }

    private static void NormalizeDirectoryAttributes(string path)
    {
        try
        {
            var dir = new DirectoryInfo(path);
            dir.Attributes = FileAttributes.Normal;
            foreach (var info in dir.EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
            {
                try { info.Attributes = FileAttributes.Normal; }
                catch { /* skip locked entries */ }
            }
        }
        catch
        {
            // ignore
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // ignore
        }
    }

    internal static string InstallLogPath
    {
        get
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var dir = Path.Combine(local, "Wizionic", "userdata");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "homeserver-install.log");
        }
    }

    private void AppendInstallLog(string message, Exception? ex = null)
    {
        try
        {
            var line = $"{DateTimeOffset.Now:u} {message}";
            if (ex is not null)
                line += Environment.NewLine + ex;
            File.AppendAllText(InstallLogPath, line + Environment.NewLine + Environment.NewLine);
        }
        catch
        {
            // ignore
        }
    }

    private static string FormatException(Exception ex)
    {
        var parts = new List<string>();
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (!string.IsNullOrWhiteSpace(e.Message) && !parts.Contains(e.Message))
                parts.Add(e.Message);
        }

        return parts.Count == 0 ? ex.GetType().Name : string.Join(" → ", parts);
    }
}
