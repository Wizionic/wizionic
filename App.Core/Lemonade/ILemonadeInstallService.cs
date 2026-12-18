namespace App.Core.Lemonade;

public interface ILemonadeInstallService
{
    bool IsSupported { get; }

    /// <summary>
    /// True when Lemonade is already on this PC (running process, CLI executable, or app
    /// executable on disk). A leftover settings folder is not an installation.
    /// When true, <see cref="InstallServerAsync"/> must not re-download/reinstall the MSI.
    /// </summary>
    bool IsInstalled { get; }

    /// <summary>Short explanation of how Lemonade was detected (for setup UI).</summary>
    string GetInstalledStatusDescription();

    string DefaultBaseUrl { get; }

    IReadOnlyList<LemonadeInstallModelChoice> AvailableInstallModels { get; }

    Task<LemonadeInstallResult> InstallServerAsync(
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default);

    Task<LemonadeInstallResult> PullModelsAsync(
        IEnumerable<string> modelIds,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Windows only: if Lemonade would auto-install the NVIDIA CUDA llama.cpp package,
    /// install and select Vulkan instead. AMD ROCm, CPU-only, an already-installed CUDA
    /// package, and an explicit backend choice are left alone.
    /// </summary>
    Task<LemonadeInstallResult> EnsureChatBackendAsync(
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>Set KeyStore base URL and refresh model list from the running server.</summary>
    Task<LemonadeInstallResult> ConfigureAppAsync(
        HttpClient http,
        App.Core.Storage.IKeyStore keyStore,
        CancellationToken cancellationToken = default);
}

public sealed class LemonadeInstallModelChoice
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public required string Description { get; init; }
    public bool DefaultSelected { get; init; }
    /// <summary>Larger optional pull; shown in a second group, off by default.</summary>
    public bool Larger { get; init; }
}

public sealed class LemonadeInstallResult
{
    public bool Success { get; init; }
    public string Message { get; init; } = "";

    public static LemonadeInstallResult Ok(string message) => new() { Success = true, Message = message };
    public static LemonadeInstallResult Fail(string message) => new() { Success = false, Message = message };
}
