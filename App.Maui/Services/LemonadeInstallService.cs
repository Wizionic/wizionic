using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using App.Core.Lemonade;
using App.Core.Setup;
using App.Core.Storage;
using App.Core.Tools;
using Microsoft.Extensions.Logging;

namespace App.Maui.Services;

/// <summary>
/// Downloads Lemonade MSI, installs (silent when possible), pulls models via CLI, configures KeyStore.
/// Never re-downloads the MSI when Lemonade is already present on the machine.
/// </summary>
public sealed class LemonadeInstallService : ILemonadeInstallService
{
    public const string MsiDownloadUrl =
        "https://github.com/lemonade-sdk/lemonade/releases/latest/download/lemonade.msi";

    /// <summary>Latest VC++ 2015–2022 x64 runtime (MSVCP140 / VCRUNTIME140). Official Microsoft permalink.</summary>
    public const string VcRedistX64Url = "https://aka.ms/vs/17/release/vc_redist.x64.exe";

    /// <summary>Per-model pull timeout (downloads can be large but must not hang forever).</summary>
    private const int PullTimeoutMs = 20 * 60 * 1000;

    private readonly ILogger<LemonadeInstallService> _logger;
    private readonly HttpClient _http;

    private static readonly LemonadeInstallModelChoice[] Models =
    [
        new()
        {
            Id = WizionicRouterModel.LemonadePullId,
            DisplayName = WizionicRouterModel.DisplayName,
            Description = WizionicRouterModel.Description,
            DefaultSelected = true
        },
        new()
        {
            Id = "Whisper-Small",
            DisplayName = "Whisper Small",
            Description = "Speech to text.",
            DefaultSelected = true
        },
        new()
        {
            Id = "kokoro-v1",
            DisplayName = "Kokoro v1",
            Description = "Text to speech.",
            DefaultSelected = true
        },
        new()
        {
            Id = "LFM2.5-1.2B-Instruct-GGUF",
            DisplayName = "LFM2.5 1.2B Instruct",
            Description = "Chat and agentic tool use.",
            DefaultSelected = true
        },
        new()
        {
            Id = "Qwen3.5-4B-GGUF",
            DisplayName = "Qwen3.5 4B",
            Description = "Larger chat / tools.",
            Larger = true
        },
        new()
        {
            Id = "LiquidAI/LFM2.5-2.6B-GGUF:Q8_0",
            DisplayName = "LFM2.5 2.6B Q8",
            Description = "Larger Liquid instruct.",
            Larger = true
        },
        new()
        {
            Id = "nvidia/NVIDIA-Nemotron-3-Nano-4B-GGUF:Q4_K_M",
            DisplayName = "Nemotron 3 Nano 4B",
            Description = "Larger NVIDIA Nano GGUF.",
            Larger = true
        },
        new()
        {
            Id = "TRELLIS-3D",
            DisplayName = "TRELLIS 3D",
            Description = "Image → textured 3D mesh (GLB). Large; GPU reconstruction.",
            Larger = true
        }
    ];

    /// <summary>Process names seen in Task Manager for a full Lemonade install.</summary>
    private static readonly string[] LemonadeProcessNames =
    [
        "lemonade",
        "lemonade-app",
        "lemonade-server",
        "Lemonade Server",
        "LemonadeApp",
        "Lemonade"
    ];

    public LemonadeInstallService(ILogger<LemonadeInstallService> logger, IHttpClientFactory httpClientFactory)
    {
        _logger = logger;
        _http = httpClientFactory.CreateClient(nameof(LemonadeInstallService));
        _http.Timeout = TimeSpan.FromMinutes(30);
    }

    public bool IsSupported =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
        || RuntimeInformation.IsOSPlatform(OSPlatform.Linux);

    public bool IsInstalled => DetectInstallation() is not LemonadeDetection.NotFound;

    public string DefaultBaseUrl => "http://localhost:13305";

    public IReadOnlyList<LemonadeInstallModelChoice> AvailableInstallModels => Models;

    /// <summary>Human-readable why we think Lemonade is present (for wizard UI).</summary>
    public string GetInstalledStatusDescription()
    {
        var d = DetectInstallation();
        return d switch
        {
            LemonadeDetection.NotFound => "Not detected.",
            LemonadeDetection.ServerResponding => "Lemonade server is responding on port 13305.",
            LemonadeDetection.ProcessRunning => "Lemonade process is running (lemonade-app / lemonade.exe / Lemonade Server).",
            LemonadeDetection.CliOnDisk => $"Lemonade CLI found at {ResolveLemonadeCli()}.",
            LemonadeDetection.InstallFolder => "Lemonade install folder found on disk.",
            _ => "Lemonade appears to be installed."
        };
    }

    public async Task<LemonadeInstallResult> InstallServerAsync(
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!IsSupported)
            return LemonadeInstallResult.Fail("Lemonade install is only supported on Windows and Linux.");

        try
        {
            var detection = DetectInstallation();
            if (detection is not LemonadeDetection.NotFound)
            {
                var detail = GetInstalledStatusDescription();
                progress?.Report($"Skipping reinstall — {detail}");
                _logger.LogInformation("[Lemonade] Skipping install; detection={Detection} detail={Detail}", detection, detail);
                if (detection is not LemonadeDetection.ServerResponding)
                    await TryEnsureServerRunningAsync(progress, cancellationToken);
                if (OperatingSystem.IsWindows())
                    await EnsureVcRedistWindowsAsync(progress, cancellationToken);
                return LemonadeInstallResult.Ok($"Lemonade already installed ({detail}). Skipped reinstall.");
            }

            if (OperatingSystem.IsLinux())
                return await InstallServerLinuxAsync(progress, cancellationToken);

            return await InstallServerWindowsAsync(progress, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Lemonade] Install failed");
            return LemonadeInstallResult.Fail($"Lemonade install failed: {ex.Message}");
        }
    }

    private async Task<LemonadeInstallResult> InstallServerWindowsAsync(
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report("Downloading Lemonade installer…");
        var msiPath = Path.Combine(Path.GetTempPath(), $"lemonade-{Guid.NewGuid():N}.msi");
        await using (var remote = await _http.GetStreamAsync(MsiDownloadUrl, cancellationToken))
        await using (var file = File.Create(msiPath))
            await remote.CopyToAsync(file, cancellationToken);

        progress?.Report("Installing Lemonade (one permission prompt)…");
        string? vcPath = null;
        var needVc = !HasVcRuntime140X64();
        if (needVc)
        {
            vcPath = Path.Combine(Path.GetTempPath(), $"vc_redist.x64-{Guid.NewGuid():N}.exe");
            await using (var remote = await _http.GetStreamAsync(VcRedistX64Url, cancellationToken))
            await using (var file = File.Create(vcPath))
                await remote.CopyToAsync(file, cancellationToken);
        }

        var script = $"""
            msiexec.exe /i "{msiPath}" /qn /norestart
            """;
        if (needVc && vcPath is not null)
            script += $"""

                "{vcPath}" /install /quiet /norestart
                """;

        var silentOk = await RunElevatedCmdAsync(script, cancellationToken, timeoutMs: 20 * 60 * 1000);
        if (!silentOk)
        {
            progress?.Report("Silent install failed or was cancelled — opening interactive installer…");
            await RunProcessAsync(
                "msiexec.exe",
                $"/i \"{msiPath}\"",
                elevate: true,
                cancellationToken,
                timeoutMs: 15 * 60 * 1000);
            await Task.Delay(3000, cancellationToken);
        }

        try { File.Delete(msiPath); } catch { /* ignore */ }
        if (vcPath is not null)
            try { File.Delete(vcPath); } catch { /* ignore */ }

        await Task.Delay(2000, cancellationToken);
        if (DetectInstallation() is LemonadeDetection.NotFound)
        {
            return LemonadeInstallResult.Fail(
                "Lemonade installer finished but Lemonade was not detected yet. " +
                "Finish the MSI if it is still open, then re-run this step or open the Lemonade app once.");
        }

        await TryEnsureServerRunningAsync(progress, cancellationToken);
        if (!HasVcRuntime140X64())
            await EnsureVcRedistWindowsAsync(progress, cancellationToken);
        return LemonadeInstallResult.Ok("Lemonade installed.");
    }

    private async Task<LemonadeInstallResult> InstallServerLinuxAsync(
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        // 1) Prefer snap (cross-distro)
        if (CommandExists("snap"))
        {
            progress?.Report("Installing Lemonade via snap (lemonade-server)…");
            var snap = await RunElevatedShellAsync(
                "snap install lemonade-server",
                cancellationToken,
                timeoutMs: 15 * 60 * 1000);
            if (snap.Ok || DetectInstallation() is not LemonadeDetection.NotFound)
            {
                await TryEnsureServerRunningAsync(progress, cancellationToken);
                return LemonadeInstallResult.Ok("Lemonade installed (snap).");
            }

            progress?.Report($"Snap install failed ({snap.Detail}). Trying apt/PPA…");
        }

        // 2) Ubuntu/Debian apt + official PPA
        if (CommandExists("apt-get") || CommandExists("apt"))
        {
            progress?.Report("Installing Lemonade via apt (PPA lemonade-team/stable)…");
            var aptScript = """
                set -e
                if command -v add-apt-repository >/dev/null 2>&1; then
                  add-apt-repository -y ppa:lemonade-team/stable || true
                fi
                apt-get update -y
                DEBIAN_FRONTEND=noninteractive apt-get install -y lemonade-server || apt-get install -y lemonade
                """;
            var apt = await RunElevatedShellAsync(aptScript, cancellationToken, timeoutMs: 20 * 60 * 1000);
            if (apt.Ok || DetectInstallation() is not LemonadeDetection.NotFound)
            {
                // Best-effort start common service names
                await RunElevatedShellAsync(
                    "systemctl enable --now lemonade-server 2>/dev/null || systemctl enable --now lemond 2>/dev/null || true",
                    cancellationToken,
                    timeoutMs: 30_000);
                await TryEnsureServerRunningAsync(progress, cancellationToken);
                return LemonadeInstallResult.Ok("Lemonade installed (apt).");
            }
        }

        return LemonadeInstallResult.Fail(
            "Could not install Lemonade automatically. Install manually, then re-run this step:\n" +
            "  sudo snap install lemonade-server\n" +
            "  # or on Ubuntu: sudo add-apt-repository ppa:lemonade-team/stable && sudo apt install lemonade-server\n" +
            "See https://lemonade-server.ai/docs/guide/install/");
    }

    public async Task<LemonadeInstallResult> PullModelsAsync(
        IEnumerable<string> modelIds,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var models = modelIds.Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim()).Distinct().ToList();
        if (models.Count == 0)
            return LemonadeInstallResult.Ok("No models selected to pull.");

        var cli = ResolveLemonadeCli();
        if (cli is null)
        {
            // Server may still be running without CLI on PATH — fail clearly.
            if (ProbeServerRunning())
            {
                return LemonadeInstallResult.Fail(
                    "Lemonade server is running but the lemonade CLI was not found on PATH. " +
                    "Pull models from the Lemonade app Model Manager, or reinstall Lemonade so the CLI is available.");
            }

            return LemonadeInstallResult.Fail("Lemonade CLI not found. Install Lemonade first.");
        }

        if (OperatingSystem.IsWindows())
            await EnsureVcRedistWindowsAsync(progress, cancellationToken);

        if (!ProbeServerRunning())
            await TryEnsureServerRunningAsync(progress, cancellationToken);

        var failures = new List<string>();
        foreach (var model in models)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report($"Pulling {model}…");

            var (ok, detail) = await RunProcessWithOutputAsync(
                cli,
                $"pull {QuoteArg(model)}",
                cancellationToken,
                timeoutMs: PullTimeoutMs,
                lineProgress: progress,
                progressPrefix: $"Pulling {model}");

            if (!ok)
            {
                failures.Add(model);
                progress?.Report($"Pull failed or timed out for {model}. {detail}");
                _logger.LogWarning("[Lemonade] Pull failed for {Model}: {Detail}", model, detail);
            }
            else
            {
                progress?.Report($"Pulled {model}.");
            }
        }

        if (failures.Count == models.Count)
            return LemonadeInstallResult.Fail(
                "All model pulls failed or timed out. Check Lemonade is running and model names are valid. " +
                "You can pull models later from the Lemonade app.");

        if (failures.Count > 0)
            return LemonadeInstallResult.Ok($"Pulled some models. Failed: {string.Join(", ", failures)}");

        return LemonadeInstallResult.Ok($"Pulled {models.Count} model(s).");
    }

    public async Task<LemonadeInstallResult> EnsureChatBackendAsync(
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
            return LemonadeInstallResult.Ok("");

        var cli = ResolveLemonadeCli();
        if (cli is null)
        {
            _logger.LogInformation("[Lemonade] CLI not found; leaving the llama.cpp backend unchanged.");
            return LemonadeInstallResult.Ok("");
        }

        var pinned = ReadPinnedLlamaCppBackend();
        if (!string.IsNullOrWhiteSpace(pinned)
            && !pinned.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogInformation("[Lemonade] Keeping explicit llama.cpp backend {Backend}.", pinned);
            return LemonadeInstallResult.Ok("");
        }

        if (!ProbeServerRunning())
            await TryEnsureServerRunningAsync(progress, cancellationToken);

        var choice = await ReadLlamaCppChoiceAsync(cancellationToken);
        if (choice is null)
        {
            progress?.Report("Could not read Lemonade hardware info. The llama.cpp backend was left unchanged.");
            return LemonadeInstallResult.Ok(
                "Could not read Lemonade hardware info. The llama.cpp backend was left unchanged.");
        }

        // AMD ROCm, Vulkan, and CPU-only stay on Lemonade's choice. Only an
        // automatic CUDA download is replaced — that package is a .7z archive
        // Windows tar cannot extract before Windows 11 22H2, and the first chat hangs.
        if (!string.Equals(choice.DefaultBackend, "cuda", StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogInformation(
                "[Lemonade] Leaving llama.cpp backend {Backend} (not the CUDA auto-install path).",
                choice.DefaultBackend ?? "(none)");
            return LemonadeInstallResult.Ok("");
        }

        if (CudaPackageAlreadyInstalled(choice.CudaState))
        {
            _logger.LogInformation(
                "[Lemonade] CUDA llama.cpp backend is already installed ({State}). Leaving it.",
                choice.CudaState);
            return LemonadeInstallResult.Ok("");
        }

        progress?.Report("Installing the Vulkan llama.cpp backend…");
        var install = await RunProcessWithOutputAsync(
            cli,
            "backends install llamacpp:vulkan",
            cancellationToken,
            timeoutMs: PullTimeoutMs,
            lineProgress: progress,
            progressPrefix: "Vulkan backend");
        if (!install.Ok)
        {
            _logger.LogWarning("[Lemonade] Vulkan backend install failed: {Detail}", install.Detail);
            progress?.Report(
                "Could not install the Vulkan backend. The first NVIDIA chat may try the CUDA package, which needs Windows 11 22H2 to unpack.");
            return LemonadeInstallResult.Ok(
                "Could not install the Vulkan llama.cpp backend. The first NVIDIA chat may try the CUDA package, which needs Windows 11 22H2 to unpack.");
        }

        var pin = await RunProcessWithOutputAsync(
            cli,
            "config set llamacpp.backend=vulkan",
            cancellationToken,
            timeoutMs: 30_000);
        if (!pin.Ok)
        {
            _logger.LogWarning("[Lemonade] Could not select Vulkan backend: {Detail}", pin.Detail);
            progress?.Report("Vulkan backend installed, but it could not be selected. Lemonade may still try CUDA.");
            return LemonadeInstallResult.Ok(
                "Vulkan llama.cpp backend installed, but it could not be selected. Lemonade may still try CUDA.");
        }

        progress?.Report("Selected the Vulkan llama.cpp backend instead of CUDA.");
        return LemonadeInstallResult.Ok("Selected the Vulkan llama.cpp backend instead of CUDA.");
    }

    public async Task<LemonadeInstallResult> ConfigureAppAsync(
        HttpClient http,
        IKeyStore keyStore,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await keyStore.SetLemonadeBaseUrlAsync(DefaultBaseUrl, cancellationToken);
            using var refreshCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            refreshCts.CancelAfter(TimeSpan.FromSeconds(20));
            await keyStore.RefreshLemonadeModelsFromServerAsync(http, DefaultBaseUrl, null, refreshCts.Token);
            var chat = keyStore.LemonadeModelSettingsList.FirstOrDefault(m => m.IsChatEligible);
            if (chat is not null)
                await keyStore.SetLastSelectedModelAsync($"lemonade/{chat.Name}", cancellationToken);

            return LemonadeInstallResult.Ok(
                $"Wizionic configured for Lemonade at {DefaultBaseUrl}" +
                (chat is not null ? $" (selected {chat.Name})." : "."));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[Lemonade] Configure Wizionic failed");
            return LemonadeInstallResult.Fail(
                $"Lemonade URL saved, but model refresh failed: {ex.Message}. Open Lemonade settings later to refresh.");
        }
    }

    // ── detection ────────────────────────────────────────────────────────

    private enum LemonadeDetection
    {
        NotFound = 0,
        ServerResponding,
        ProcessRunning,
        CliOnDisk,
        InstallFolder
    }

    private LemonadeDetection DetectInstallation()
    {
        // Do not HTTP-probe here — getters run on the Blazor UI thread and
        // localhost IPv6 + GetResult() freezes the setup wizard ~30s.
        if (IsLemonadeProcessRunning())
            return LemonadeDetection.ProcessRunning;

        if (ResolveLemonadeCli() is not null)
            return LemonadeDetection.CliOnDisk;

        if (FindInstallFolders().Any())
            return LemonadeDetection.InstallFolder;

        return LemonadeDetection.NotFound;
    }

    private static bool IsLemonadeProcessRunning()
    {
        try
        {
            foreach (var name in LemonadeProcessNames)
            {
                // Process.GetProcessesByName expects name without .exe
                var bare = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    ? name[..^4]
                    : name;
                if (Process.GetProcessesByName(bare).Length > 0)
                    return true;
            }
        }
        catch
        {
            // ignore access denied on some processes
        }

        return false;
    }

    private async Task TryEnsureServerRunningAsync(IProgress<string>? progress, CancellationToken ct)
    {
        if (ProbeServerRunning())
            return;

        var cli = ResolveLemonadeCli();
        if (cli is null)
        {
            // Try launching lemonade-app if present.
            var app = FindLemonadeAppExe();
            if (app is not null)
            {
                progress?.Report("Starting Lemonade app…");
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = app,
                        UseShellExecute = true
                    });
                    // Wait for API
                    for (var i = 0; i < 20 && !ProbeServerRunning(); i++)
                        await Task.Delay(500, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "[Lemonade] Could not start lemonade-app");
                }
            }
            return;
        }

        progress?.Report("Checking Lemonade server status…");
        try
        {
            // Prefer non-interactive status; do not hang on GUI.
            await RunProcessWithOutputAsync(cli, "status", ct, timeoutMs: 15_000);
            await Task.Delay(1000, ct);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[Lemonade] Could not run status");
        }
    }

    /// <summary>
    /// Lemonade's llama.cpp binaries need the VC++ 2015–2022 x64 runtime
    /// (vcruntime140.dll / msvcp140.dll). Fresh Windows often lacks it; models then fail to load.
    /// </summary>
    private async Task EnsureVcRedistWindowsAsync(IProgress<string>? progress, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
            return;
        if (HasVcRuntime140X64())
            return;

        progress?.Report("Installing Visual C++ runtime (needed for Lemonade models)…");
        _logger.LogInformation("[Lemonade] VC++ runtime DLLs missing; installing Microsoft VC++ redistributable x64.");

        var exePath = Path.Combine(Path.GetTempPath(), $"vc_redist.x64-{Guid.NewGuid():N}.exe");
        try
        {
            await using (var remote = await _http.GetStreamAsync(VcRedistX64Url, ct))
            await using (var file = File.Create(exePath))
                await remote.CopyToAsync(file, ct);

            var ok = await RunProcessAsync(
                exePath,
                "/install /quiet /norestart",
                elevate: true,
                ct,
                timeoutMs: 10 * 60 * 1000);

            if (ok && HasVcRuntime140X64())
            {
                progress?.Report("Visual C++ runtime installed.");
                return;
            }

            progress?.Report(
                "Visual C++ runtime is still missing. Lemonade models may fail to load until you install " +
                "Microsoft Visual C++ 2015–2022 Redistributable (x64).");
            _logger.LogWarning("[Lemonade] VC++ redist install did not place vcruntime140.dll / msvcp140.dll.");
        }
        catch (Exception ex)
        {
            progress?.Report(
                "Could not install the Visual C++ runtime automatically. Lemonade models may fail to load " +
                "(missing MSVCP140.dll / VCRUNTIME140.dll).");
            _logger.LogWarning(ex, "[Lemonade] VC++ redist download/install failed");
        }
        finally
        {
            try { File.Delete(exePath); } catch { /* ignore */ }
        }
    }

    private static bool HasVcRuntime140X64()
    {
        var system32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
        return File.Exists(Path.Combine(system32, "vcruntime140.dll"))
            && File.Exists(Path.Combine(system32, "msvcp140.dll"));
    }

    private static bool CudaPackageAlreadyInstalled(string? state) =>
        state is "installed" or "update_available" or "update_required";

    /// <summary>
    /// Explicit <c>llamacpp.backend</c> from Lemonade config, or null when the file
    /// is missing (Lemonade treats that as auto).
    /// </summary>
    private static string? ReadPinnedLlamaCppBackend()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var path in new[]
                 {
                     Path.Combine(home, ".config", "lemonade", "config.json"),
                     Path.Combine(home, ".cache", "lemonade", "config.json")
                 })
        {
            if (!File.Exists(path))
                continue;

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return null;

                if (root.TryGetProperty("llamacpp", out var llama)
                    && llama.ValueKind == JsonValueKind.Object
                    && llama.TryGetProperty("backend", out var backend)
                    && backend.ValueKind == JsonValueKind.String)
                    return backend.GetString();

                if (root.TryGetProperty("llamacpp.backend", out var dotted)
                    && dotted.ValueKind == JsonValueKind.String)
                    return dotted.GetString();

                return null;
            }
            catch
            {
                return null;
            }
        }

        return null;
    }

    private async Task<LlamaCppChoice?> ReadLlamaCppChoiceAsync(CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        foreach (var url in new[]
                 {
                     "http://127.0.0.1:13305/api/v1/system-info",
                     "http://127.0.0.1:13305/v1/system-info"
                 })
        {
            try
            {
                using var resp = await http.GetAsync(url, ct);
                if (!resp.IsSuccessStatusCode)
                    continue;

                await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                if (!doc.RootElement.TryGetProperty("recipes", out var recipes)
                    || !recipes.TryGetProperty("llamacpp", out var llama))
                    continue;

                string? defaultBackend = null;
                if (llama.TryGetProperty("default_backend", out var chosen)
                    && chosen.ValueKind == JsonValueKind.String)
                    defaultBackend = chosen.GetString();

                string? cudaState = null;
                if (llama.TryGetProperty("backends", out var backends)
                    && backends.TryGetProperty("cuda", out var cuda)
                    && cuda.TryGetProperty("state", out var state)
                    && state.ValueKind == JsonValueKind.String)
                    cudaState = state.GetString();

                return new LlamaCppChoice(defaultBackend, cudaState);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "[Lemonade] system-info failed for {Url}", url);
            }
        }

        return null;
    }

    private sealed record LlamaCppChoice(string? DefaultBackend, string? CudaState);

    private static bool ProbeServerRunning()
    {
        foreach (var url in new[]
                 {
                     "http://127.0.0.1:13305/api/v1/health",
                     "http://127.0.0.1:13305/v1/models"
                 })
        {
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(400) };
                var resp = http.GetAsync(url).GetAwaiter().GetResult();
                if (resp.IsSuccessStatusCode)
                    return true;
            }
            catch
            {
                // try next
            }
        }

        return false;
    }

    private static string? ResolveLemonadeCli()
    {
        foreach (var c in EnumerateCliCandidates())
        {
            if (File.Exists(c))
                return c;
        }

        return null;
    }

    private static string? FindLemonadeAppExe()
    {
        foreach (var c in EnumerateAppCandidates())
        {
            if (File.Exists(c))
                return c;
        }

        return null;
    }

    private static IEnumerable<string> FindInstallFolders()
    {
        foreach (var dir in EnumerateInstallDirs())
        {
            if (Directory.Exists(dir))
                yield return dir;
        }
    }

    private static IEnumerable<string> EnumerateInstallDirs()
    {
        if (OperatingSystem.IsLinux())
        {
            yield return "/snap/lemonade-server/current";
            yield return "/usr/share/lemonade";
            yield return "/opt/lemonade";
            yield return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".local", "share", "lemonade");
            yield break;
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        yield return Path.Combine(local, "lemonade_server");
        yield return Path.Combine(local, "lemonade");
        yield return Path.Combine(local, "Programs", "lemonade");
        yield return Path.Combine(local, "Programs", "Lemonade");
        yield return Path.Combine(roaming, "lemonade");
        yield return Path.Combine(pf, "Lemonade");
        yield return Path.Combine(pf, "Lemonade Server");
        yield return Path.Combine(pf86, "Lemonade");
        yield return Path.Combine(pf86, "Lemonade Server");
    }

    private static IEnumerable<string> EnumerateCliCandidates()
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        if (OperatingSystem.IsLinux())
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                yield return Path.Combine(dir, "lemonade");
                yield return Path.Combine(dir, "lemonade-server");
            }

            yield return "/snap/bin/lemonade-server";
            yield return "/snap/bin/lemonade";
            yield return "/usr/bin/lemonade";
            yield return "/usr/bin/lemonade-server";
            yield return "/usr/local/bin/lemonade";
            yield return "/usr/local/bin/lemonade-server";

            foreach (var dir in EnumerateInstallDirs())
            {
                yield return Path.Combine(dir, "lemonade");
                yield return Path.Combine(dir, "lemonade-server");
                yield return Path.Combine(dir, "bin", "lemonade");
            }

            yield break;
        }

        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            yield return Path.Combine(dir, "lemonade.exe");
            yield return Path.Combine(dir, "lemonade-server.exe");
        }

        foreach (var dir in EnumerateInstallDirs())
        {
            yield return Path.Combine(dir, "lemonade.exe");
            yield return Path.Combine(dir, "lemonade-server.exe");
            yield return Path.Combine(dir, "bin", "lemonade.exe");
            yield return Path.Combine(dir, "resources", "lemonade.exe");
        }
    }

    private static IEnumerable<string> EnumerateAppCandidates()
    {
        if (OperatingSystem.IsLinux())
        {
            foreach (var dir in EnumerateInstallDirs())
            {
                yield return Path.Combine(dir, "lemonade-app");
                yield return Path.Combine(dir, "lemonade");
            }

            yield break;
        }

        foreach (var dir in EnumerateInstallDirs())
        {
            yield return Path.Combine(dir, "lemonade-app.exe");
            yield return Path.Combine(dir, "LemonadeApp.exe");
            yield return Path.Combine(dir, "Lemonade Server.exe");
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Path.Combine(local, "Programs", "lemonade", "lemonade-app.exe");
    }

    private async Task<(bool Ok, string Detail)> RunElevatedShellAsync(
        string shellCommand,
        CancellationToken ct,
        int timeoutMs)
    {
        var scriptPath = Path.Combine(Path.GetTempPath(), $"app-lemonade-{Guid.NewGuid():N}.sh");
        await File.WriteAllTextAsync(scriptPath, "#!/bin/bash\n" + shellCommand + "\n", ct);
        try
        {
            await RunProcessWithOutputAsync("chmod", $"+x \"{scriptPath}\"", ct, timeoutMs: 5000);

            foreach (var (file, args) in new[]
                     {
                         ("pkexec", $"bash \"{scriptPath}\""),
                         ("sudo", $"-n bash \"{scriptPath}\""),
                         ("sudo", $"bash \"{scriptPath}\"")
                     })
            {
                if (!CommandExists(file))
                    continue;

                var result = await RunProcessWithOutputAsync(file, args, ct, timeoutMs);
                if (result.Ok)
                    return result;
            }

            return (false, "Elevation failed or cancelled.");
        }
        finally
        {
            try { File.Delete(scriptPath); } catch { /* ignore */ }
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

    // ── process helpers ──────────────────────────────────────────────────

    private static string QuoteArg(string arg) =>
        arg.Contains(' ') || arg.Contains('"')
            ? "\"" + arg.Replace("\"", "\\\"") + "\""
            : arg;

    private async Task<bool> RunProcessAsync(
        string fileName,
        string arguments,
        bool elevate,
        CancellationToken ct,
        int timeoutMs = 600_000)
    {
        var (ok, _) = await RunProcessWithOutputAsync(fileName, arguments, ct, timeoutMs, elevate);
        return ok;
    }

    private async Task<bool> RunElevatedCmdAsync(string scriptBody, CancellationToken ct, int timeoutMs)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        var marker = Path.Combine(Path.GetTempPath(), $"wizionic-elev-{Guid.NewGuid():N}.exit");
        var bat = Path.Combine(Path.GetTempPath(), $"wizionic-elev-{Guid.NewGuid():N}.cmd");
        var batBody = $"""
            @echo off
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
                return false;
            using var reg = ct.Register(() => { try { proc.Kill(true); } catch { } });
            var done = await Task.Run(() => proc.WaitForExit(timeoutMs > 0 ? timeoutMs : 600_000), ct);
            if (!done)
            {
                try { proc.Kill(true); } catch { }
                return false;
            }

            return File.Exists(marker);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
        finally
        {
            try { File.Delete(bat); } catch { /* ignore */ }
            try { File.Delete(marker); } catch { /* ignore */ }
        }
    }

    /// <summary>
    /// Runs a process and always drains stdout/stderr so redirected pipes cannot deadlock
    /// (this is what hung <c>lemonade pull</c> for 15+ minutes).
    /// </summary>
    private async Task<(bool Ok, string Detail)> RunProcessWithOutputAsync(
        string fileName,
        string arguments,
        CancellationToken ct,
        int timeoutMs,
        bool elevate = false,
        IProgress<string>? lineProgress = null,
        string? progressPrefix = null)
    {
        try
        {
            if (fileName is "lemonade" or "lemonade.exe")
            {
                var resolved = ResolveLemonadeCli();
                if (resolved is not null)
                    fileName = resolved;
            }

            if (elevate && OperatingSystem.IsWindows())
            {
                // Elevated msiexec: cannot reliably redirect; use shell + wait.
                var psiElev = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using var elev = Process.Start(psiElev);
                if (elev is null)
                    return (false, "Failed to start elevated process.");

                using var reg = ct.Register(() => { try { elev.Kill(true); } catch { } });
                var done = await Task.Run(() => elev.WaitForExit(timeoutMs > 0 ? timeoutMs : 600_000), ct);
                if (!done)
                {
                    try { elev.Kill(true); } catch { }
                    return (false, "Timed out.");
                }

                return (elev.ExitCode == 0, $"exit {elev.ExitCode}");
            }

            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                // Pulls can emit non-UTF8 progress; ignore invalid bytes.
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            using var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            proc.OutputDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                stdout.AppendLine(e.Data);
                ReportPullLine(lineProgress, progressPrefix, e.Data);
            };
            proc.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                stderr.AppendLine(e.Data);
                ReportPullLine(lineProgress, progressPrefix, e.Data);
            };

            if (!proc.Start())
                return (false, "Process failed to start.");

            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            using var reg2 = ct.Register(() => { try { proc.Kill(true); } catch { } });

            var finished = timeoutMs > 0
                ? await Task.Run(() => proc.WaitForExit(timeoutMs), ct)
                : await WaitForExitAsyncCompat(proc, ct);

            if (!finished)
            {
                try { proc.Kill(true); } catch { }
                return (false, $"Timed out after {timeoutMs / 1000}s.");
            }

            // Ensure async readers finish
            try { proc.WaitForExit(2000); } catch { }

            var code = proc.ExitCode;
            var tail = Truncate((stdout.ToString() + "\n" + stderr).Trim(), 400);
            return (code == 0, code == 0 ? "ok" : $"exit {code}: {tail}");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            // UAC denied or file not found
            return (false, ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[Lemonade] Process failed: {File} {Args}", fileName, arguments);
            return (false, ex.Message);
        }
    }

    private static async Task<bool> WaitForExitAsyncCompat(Process proc, CancellationToken ct)
    {
        await proc.WaitForExitAsync(ct);
        return true;
    }

    private static string Truncate(string s, int max) =>
        string.IsNullOrEmpty(s) ? "" : (s.Length <= max ? s : s[..max] + "…");

    private static void ReportPullLine(IProgress<string>? progress, string? prefix, string line)
    {
        if (progress is null || string.IsNullOrWhiteSpace(line))
            return;
        var pct = PullProgressParser.TryPercent(line);
        var bytes = PullProgressParser.TryByteSummary(line);
        var tail = bytes ?? PullProgressParser.TruncateLine(line);
        var head = string.IsNullOrEmpty(prefix) ? "Pulling" : prefix;
        progress.Report(pct is int p ? $"{head} — {p}% {tail}" : $"{head} — {tail}");
    }
}
