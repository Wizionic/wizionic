using System.Text;
using System.Text.Json;
using App.Core.Lemonade;
using App.Core.Storage;

namespace App.Shared.Services.Lemonade;

/// <summary>
/// Calls Lemonade <c>POST /v1/3d/generations</c>. Shared by WASM and MAUI.
/// Image is sent as raw base64; the response is a binary GLB (or STL/OBJ for TheNoise).
/// </summary>
public sealed class Lemonade3DService : ILemonade3DService
{
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromMinutes(30) };

    private readonly IKeyStore _keyStore;

    public Lemonade3DService(IKeyStore keyStore)
    {
        _keyStore = keyStore ?? throw new ArgumentNullException(nameof(keyStore));
    }

    public bool IsAvailable => ModelNames.Count > 0;

    public IReadOnlyList<string> ModelNames =>
        _keyStore.LemonadeModelSettingsList
            .Where(m => m.Is3D)
            .Select(m => m.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public string? DefaultModel
    {
        get
        {
            var names = ModelNames;
            if (names.Count == 0)
                return null;

            var pinned = StripPrefix(ModelProfileId.Resolve3DModelId(_keyStore));
            if (!string.IsNullOrWhiteSpace(pinned)
                && names.Any(n => n.Equals(pinned, StringComparison.OrdinalIgnoreCase)))
                return pinned;

            return names[0];
        }
    }

    public string? GetModelLabel(string model)
    {
        if (string.IsNullOrWhiteSpace(model))
            return null;
        var settings = _keyStore.GetLemonadeModelSettings(StripPrefix(model));
        return string.IsNullOrWhiteSpace(settings?.Label) ? settings?.Name : settings.Label;
    }

    public bool SupportsGeometryExport(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
            return false;
        var settings = _keyStore.GetLemonadeModelSettings(StripPrefix(model));
        var key = (settings?.Recipe ?? "") + " " + (settings?.Name ?? "");
        return key.Contains("thenoise", StringComparison.OrdinalIgnoreCase)
               || key.Contains("hunyuan", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<Lemonade3DResult> GenerateAsync(
        Lemonade3DRequest request,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var image = NormalizeBase64(request.ImageBase64);
        if (string.IsNullOrWhiteSpace(image))
            return Lemonade3DResult.Fail("A source image is required for 3D generation.");

        var model = StripPrefix(string.IsNullOrWhiteSpace(request.Model) ? DefaultModel : request.Model.Trim());
        if (string.IsNullOrWhiteSpace(model))
        {
            return Lemonade3DResult.Fail(
                "No Lemonade 3D model is available. Install a model labeled “3d” (for example TRELLIS-3D), then refresh Lemonade models.");
        }

        var format = (request.OutputFormat ?? "glb").Trim().ToLowerInvariant();
        if (format is not ("glb" or "stl" or "obj"))
            format = "glb";
        if (format != "glb" && !SupportsGeometryExport(model))
            format = "glb";

        var origin = LemonadeModelCatalogResolver.NormalizeBaseUrl(_keyStore.LemonadeBaseUrl);
        var url = origin + "/v1/3d/generations";

        var body = new Dictionary<string, object?>
        {
            ["model"] = model,
            ["image"] = image,
            ["response_format"] = format
        };

        if (request.Resolution is > 0)
            body["resolution"] = request.Resolution.Value;
        if (!string.IsNullOrWhiteSpace(request.BgRemoval)
            && !request.BgRemoval.Equals("auto", StringComparison.OrdinalIgnoreCase))
            body["bg_removal"] = request.BgRemoval.Trim();
        if (!string.IsNullOrWhiteSpace(request.Uv)
            && !request.Uv.Equals("auto", StringComparison.OrdinalIgnoreCase))
            body["uv"] = request.Uv.Trim();
        if (request.OctreeResolution is > 0)
            body["octree_resolution"] = request.OctreeResolution.Value;
        if (request.Triangles is > 0)
            body["triangles"] = request.Triangles.Value;
        if (request.Steps is > 0)
            body["steps"] = request.Steps.Value;
        if (request.Seed is not null)
            body["seed"] = request.Seed.Value;

        try
        {
            progress?.Report($"Generating 3D model with {GetModelLabel(model) ?? model}…");
            var json = JsonSerializer.Serialize(body);
            using var req = LemonadeModelCatalogResolver.CreateRequest(HttpMethod.Post, url, _keyStore.LemonadeApiKey);
            req.Content = new StringContent(json, Encoding.UTF8, "application/json");

            using var resp = await SharedHttp.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var errBody = await resp.Content.ReadAsStringAsync(ct);
                return Lemonade3DResult.Fail(FormatHttpError(resp.StatusCode, errBody));
            }

            var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length == 0)
                return Lemonade3DResult.Fail("Lemonade returned an empty 3D model.");

            var (contentType, extension) = format switch
            {
                "stl" => ("model/stl", "stl"),
                "obj" => ("text/plain", "obj"),
                _ => ("model/gltf-binary", "glb")
            };
            var headerType = resp.Content.Headers.ContentType?.MediaType;
            if (!string.IsNullOrWhiteSpace(headerType)
                && headerType.StartsWith("model/", StringComparison.OrdinalIgnoreCase))
            {
                contentType = headerType;
            }

            progress?.Report("3D model ready.");
            return new Lemonade3DResult(
                true,
                Bytes: bytes,
                ContentType: contentType,
                Extension: extension,
                Model: model);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Lemonade3DResult.Fail("3D generation was cancelled. Lemonade may still finish the mesh in the background.");
        }
        catch (Exception ex)
        {
            return Lemonade3DResult.Fail(FriendlyNetworkError(ex));
        }
    }

    private static string StripPrefix(string? model) =>
        string.IsNullOrWhiteSpace(model)
            ? ""
            : model.StartsWith("lemonade/", StringComparison.OrdinalIgnoreCase)
                ? model.Split('/', 2)[1]
                : model.Trim();

    private static string NormalizeBase64(string? raw)
    {
        var value = (raw ?? "").Trim();
        var comma = value.IndexOf(',');
        if (value.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma > 0)
            value = value[(comma + 1)..];
        if (value.Contains('\n') || value.Contains('\r') || value.Contains(' '))
            value = value.Replace("\r", "").Replace("\n", "").Replace(" ", "");
        return value;
    }

    private static string FormatHttpError(System.Net.HttpStatusCode status, string body)
    {
        string core;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                if (err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var msg))
                    core = $"Lemonade error ({(int)status}): {msg.GetString()}";
                else if (err.ValueKind == JsonValueKind.String)
                    core = $"Lemonade error ({(int)status}): {err.GetString()}";
                else
                    core = $"Lemonade error ({(int)status}).";
            }
            else if (doc.RootElement.TryGetProperty("message", out var m))
            {
                core = $"Lemonade error ({(int)status}): {m.GetString()}";
            }
            else
            {
                var snippet = body.Length > 280 ? body[..280] + "…" : body;
                core = $"Lemonade HTTP {(int)status}: {snippet}";
            }
        }
        catch
        {
            var snippet = body.Length > 280 ? body[..280] + "…" : body;
            core = $"Lemonade HTTP {(int)status}: {snippet}";
        }

        if (core.Contains("out of memory", StringComparison.OrdinalIgnoreCase)
            || core.Contains("Vulkan", StringComparison.OrdinalIgnoreCase)
            || core.Contains("ROCm", StringComparison.OrdinalIgnoreCase))
        {
            core += "\n\nTip: 3D reconstruction is GPU-heavy. Unload other Lemonade models or choose a smaller resolution.";
        }

        return core;
    }

    private static string FriendlyNetworkError(Exception ex)
    {
        var msg = ex.Message;
        if (msg.Contains("CORS", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("Failed to fetch", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("Mixed Content", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("blocked", StringComparison.OrdinalIgnoreCase))
        {
            return "Could not reach Lemonade to generate the 3D model (network/CORS/mixed content). " +
                   "On https://wizionic.com set LEMONADE_ALLOWED_ORIGINS, or use the desktop app against your Lemonade URL.";
        }

        if (msg.Contains("refused", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("No connection", StringComparison.OrdinalIgnoreCase))
        {
            return "Could not connect to Lemonade. Is the server running and the Lemonade Base URL correct?";
        }

        return "3D generation failed: " + msg;
    }
}
