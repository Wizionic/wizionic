using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using App.Core.Auth;
using App.Core.DataCollection;
using App.Core.Sync;
using App.Core.Update;

namespace App.Shared.Services;

/// <summary>
/// Opt-in feedback / tool-trace submission through the Wizionic host's authenticated
/// /api/data-collection proxy. Settings and receipts stay device-local (per-user prefix)
/// via <see cref="ISyncPreferencesStore"/>.
/// </summary>
public sealed class DataCollectionService : IDataCollectionService
{
    public const string SettingsStorageKey = "app-data-collection-settings-v1";
    public const string ReceiptsStorageKey = "app-data-collection-receipts-v1";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly ISyncPreferencesStore _prefs;
    private readonly IClientDeviceId _deviceId;
    private readonly IUpdateService _updates;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _receiptGate = new(1, 1);

    public event Action? Changed;

    public DataCollectionService(
        ISyncPreferencesStore prefs,
        IClientDeviceId deviceId,
        IUpdateService updates,
        HttpClient http)
    {
        _prefs = prefs ?? throw new ArgumentNullException(nameof(prefs));
        _deviceId = deviceId ?? throw new ArgumentNullException(nameof(deviceId));
        _updates = updates ?? throw new ArgumentNullException(nameof(updates));
        _http = http ?? throw new ArgumentNullException(nameof(http));
    }

    public async Task<bool> IsAvailableAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.GetAsync("api/data-collection/status", ct);
            if (!resp.IsSuccessStatusCode)
                return false;
            var body = await resp.Content.ReadAsStringAsync(ct);
            return DataCollectionPayloads.ParseAvailability(body);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    public async Task<DataCollectionSettings> GetSettingsAsync(CancellationToken ct = default)
    {
        try
        {
            var json = await _prefs.GetStringAsync(SettingsStorageKey, ct);
            if (!string.IsNullOrWhiteSpace(json))
            {
                var loaded = JsonSerializer.Deserialize<DataCollectionSettings>(json, JsonOpts);
                if (loaded is not null)
                    return loaded;
            }
        }
        catch
        {
            // Corrupt/unavailable local preferences fall back to defaults (off).
        }
        return new DataCollectionSettings();
    }

    public async Task SetTrainingConsentAsync(bool enabled, CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct);
        if (enabled)
        {
            if (!DataCollectionPayloads.IsTrainingConsentActive(settings))
            {
                settings.TrainingConsentEnabled = true;
                settings.TrainingConsentAtUtc = DateTimeOffset.UtcNow;
                settings.TrainingConsentPolicyVersion = DataCollectionDefaults.ConsentPolicyVersion;
            }
        }
        else
        {
            settings.TrainingConsentEnabled = false;
            settings.TrainingConsentAtUtc = null;
            settings.TrainingConsentPolicyVersion = null;
        }

        var json = JsonSerializer.Serialize(settings);
        await _prefs.SetStringAsync(SettingsStorageKey, json, ct);
        Changed?.Invoke();
    }

    public async Task<bool> IsTrainingConsentActiveAsync(CancellationToken ct = default) =>
        DataCollectionPayloads.IsTrainingConsentActive(await GetSettingsAsync(ct));

    public async Task<IReadOnlyList<DataCollectionReceipt>> GetReceiptsAsync(CancellationToken ct = default)
    {
        await _receiptGate.WaitAsync(ct);
        try
        {
            return await ReadReceiptsCoreAsync(ct);
        }
        finally
        {
            _receiptGate.Release();
        }
    }

    public async Task<DataCollectionResult> SubmitFeedbackAsync(
        FeedbackReport report,
        IReadOnlyList<DataCollectionAttachment>? attachments = null,
        CancellationToken ct = default)
    {
        var attachmentError = DataCollectionPayloads.ValidateAttachments(attachments);
        if (attachmentError is not null)
            return DataCollectionResult.Failed(attachmentError);

        string installId;
        try
        {
            installId = (await _deviceId.GetOrCreateAsync()).Trim();
        }
        catch
        {
            return DataCollectionResult.Failed("Could not read this device's install id.");
        }

        var prepared = report with
        {
            AppVersion = string.IsNullOrWhiteSpace(report.AppVersion) ? GetAppVersion() : report.AppVersion,
            Platform = string.IsNullOrWhiteSpace(report.Platform) ? DescribePlatform() : report.Platform,
            Locale = string.IsNullOrWhiteSpace(report.Locale) ? CurrentLocale() : report.Locale
        };

        if (!DataCollectionPayloads.TryBuildFeedbackJson(
                prepared, installId, DateTimeOffset.UtcNow, out var json, out var error))
        {
            return DataCollectionResult.Failed(error);
        }

        var result = await PostAsync("api/data-collection/reports", json, ct, expectReceipt: true);
        if (!result.Success)
            return result;

        if (result.Duplicate)
        {
            return attachments is { Count: > 0 }
                ? result.WithWarnings(["This report matched an earlier one, so its screenshots/attachments were not uploaded."])
                : result;
        }

        if (!string.IsNullOrWhiteSpace(result.Id) && !string.IsNullOrWhiteSpace(result.ReceiptToken))
        {
            await SaveReceiptAsync(new DataCollectionReceipt(
                result.Id!,
                result.ReceiptToken!,
                prepared.Kind,
                DataCollectionPayloads.ShortReceiptTitle(prepared.Title),
                result.CreatedAtUtc ?? DateTimeOffset.UtcNow), ct);

            if (attachments is { Count: > 0 })
            {
                var warnings = await UploadAttachmentsAsync(
                    result.Id!, result.ReceiptToken!, attachments, ct);
                return result.WithWarnings(warnings);
            }
        }
        return result;
    }

    public async Task<DataCollectionResult> SubmitTrainingAsync(
        DataCollectionTrainingTrace trace,
        CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct);
        if (!DataCollectionPayloads.IsTrainingConsentActive(settings))
            return DataCollectionResult.Failed("Tool-calling trace sharing is off.");
        var consentedAt = settings.TrainingConsentAtUtc ?? DateTimeOffset.UtcNow;

        string installId;
        try
        {
            installId = (await _deviceId.GetOrCreateAsync()).Trim();
        }
        catch
        {
            return DataCollectionResult.Failed("Could not read this device's install id.");
        }

        var prepared = trace with
        {
            AppVersion = string.IsNullOrWhiteSpace(trace.AppVersion) ? GetAppVersion() : trace.AppVersion,
            Platform = string.IsNullOrWhiteSpace(trace.Platform) ? DescribePlatform() : trace.Platform
        };

        if (!DataCollectionPayloads.TryBuildTrainingJson(
                prepared, installId, consentedAt, out var json, out var error))
        {
            return DataCollectionResult.Failed(error);
        }

        return await PostAsync("api/data-collection/training/examples", json, ct, expectReceipt: false);
    }

    public async Task<(bool Success, string? Error)> DeleteSubmissionAsync(
        DataCollectionReceipt receipt,
        CancellationToken ct = default)
    {
        if (receipt is null || string.IsNullOrWhiteSpace(receipt.Id) || string.IsNullOrWhiteSpace(receipt.ReceiptToken))
            return (false, "This submission has no local receipt.");

        try
        {
            using var req = new HttpRequestMessage(
                HttpMethod.Delete,
                "api/data-collection/submissions/" + Uri.EscapeDataString(receipt.Id));
            req.Headers.TryAddWithoutValidation("X-Receipt-Token", receipt.ReceiptToken);
            using var resp = await _http.SendAsync(req, ct);
            var status = (int)resp.StatusCode;
            if (status is 200 or 204 or 404)
            {
                await RemoveReceiptAsync(receipt.Id, ct);
                return (true, null);
            }
            return (false, status switch
            {
                401 or 403 => "Your sign-in expired. Sign in again, then try deleting.",
                429 => "Too many requests right now. Try again in a minute.",
                503 => "Feedback is not configured on this Wizionic server yet.",
                _ => $"Could not delete right now (HTTP {status}). Try again later."
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return (false, "Could not reach Wizionic. Check your connection.");
        }
    }


    private async Task<List<string>> UploadAttachmentsAsync(
        string submissionId,
        string receiptToken,
        IReadOnlyList<DataCollectionAttachment> attachments,
        CancellationToken ct)
    {
        var warnings = new List<string>();
        foreach (var attachment in attachments)
        {
            var fileName = DataCollectionPayloads.SafeAttachmentFileName(
                attachment.FileName, attachment.ContentType);
            try
            {
                var path = "api/data-collection/submissions/"
                           + Uri.EscapeDataString(submissionId)
                           + "/attachments?filename="
                           + Uri.EscapeDataString(fileName);
                using var request = new HttpRequestMessage(HttpMethod.Post, path);
                request.Headers.TryAddWithoutValidation("X-Receipt-Token", receiptToken);
                var content = new ByteArrayContent(attachment.Content);
                var contentType = attachment.ContentType.Split(';', 2)[0].Trim().ToLowerInvariant();
                content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
                request.Content = content;
                using var response = await _http.SendAsync(request, ct);
                if (!response.IsSuccessStatusCode)
                {
                    var mapped = MapFailure(response.StatusCode);
                    warnings.Add($"Could not attach “{fileName}”: {mapped.Error}");
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (TaskCanceledException)
            {
                warnings.Add($"Could not attach “{fileName}”: the upload timed out.");
            }
            catch (HttpRequestException)
            {
                warnings.Add($"Could not attach “{fileName}”: could not reach Wizionic.");
            }
            catch (Exception)
            {
                warnings.Add($"Could not attach “{fileName}”: upload failed.");
            }
        }
        return warnings;
    }

    private async Task<DataCollectionResult> PostAsync(
        string path,
        string json,
        CancellationToken ct,
        bool expectReceipt)
    {
        try
        {
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync(path, content, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (resp.IsSuccessStatusCode)
                return DataCollectionPayloads.ParseSubmissionResult(body, expectReceipt);
            return MapFailure(resp.StatusCode);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException)
        {
            return DataCollectionResult.Failed("The request timed out. Try again.");
        }
        catch (HttpRequestException)
        {
            return DataCollectionResult.Failed("Could not reach Wizionic. Check your connection.");
        }
        catch (Exception)
        {
            return DataCollectionResult.Failed("Could not send right now. Try again later.");
        }
    }

    private static DataCollectionResult MapFailure(System.Net.HttpStatusCode status) =>
        DataCollectionResult.Failed((int)status switch
        {
            401 or 403 => "Your sign-in expired. Sign in again, then try sending.",
            404 => "This Wizionic server does not support feedback yet.",
            413 => "That report is too large to send.",
            422 => "The server could not validate that submission.",
            429 => "Too many submissions right now. Try again in a minute.",
            503 => "Feedback is not configured on this Wizionic server yet.",
            var code => $"Could not send right now (HTTP {code}). Try again later."
        });

    private async Task<List<DataCollectionReceipt>> ReadReceiptsCoreAsync(CancellationToken ct)
    {
        try
        {
            var json = await _prefs.GetStringAsync(ReceiptsStorageKey, ct);
            if (string.IsNullOrWhiteSpace(json))
                return new List<DataCollectionReceipt>();
            return JsonSerializer.Deserialize<List<DataCollectionReceipt>>(json, JsonOpts)
                   ?? new List<DataCollectionReceipt>();
        }
        catch
        {
            return new List<DataCollectionReceipt>();
        }
    }

    private async Task SaveReceiptAsync(DataCollectionReceipt receipt, CancellationToken ct)
    {
        await _receiptGate.WaitAsync(ct);
        try
        {
            var existing = await ReadReceiptsCoreAsync(ct);
            var updated = DataCollectionPayloads.AddReceipt(existing, receipt);
            await _prefs.SetStringAsync(ReceiptsStorageKey, JsonSerializer.Serialize(updated), ct);
        }
        finally
        {
            _receiptGate.Release();
        }
        Changed?.Invoke();
    }

    private async Task RemoveReceiptAsync(string id, CancellationToken ct)
    {
        await _receiptGate.WaitAsync(ct);
        try
        {
            var existing = await ReadReceiptsCoreAsync(ct);
            var updated = DataCollectionPayloads.RemoveReceipt(existing, id);
            await _prefs.SetStringAsync(ReceiptsStorageKey, JsonSerializer.Serialize(updated), ct);
        }
        finally
        {
            _receiptGate.Release();
        }
        Changed?.Invoke();
    }

    private string GetAppVersion()
    {
        var version = _updates.GetInstalledVersion();
        if (!string.IsNullOrWhiteSpace(version))
        {
            version = version.Trim();
            return version.Length > DataCollectionDefaults.MaxAppVersionLength
                ? version[..DataCollectionDefaults.MaxAppVersionLength]
                : version;
        }
        var assemblyVersion = typeof(DataCollectionService).Assembly.GetName().Version?.ToString();
        return string.IsNullOrWhiteSpace(assemblyVersion) ? "unknown" : assemblyVersion;
    }

    private static string DescribePlatform() =>
        DataCollectionPayloads.DescribePlatform(
            OperatingSystem.IsBrowser(),
            OperatingSystem.IsWindows(),
            OperatingSystem.IsLinux(),
            OperatingSystem.IsMacOS(),
            OperatingSystem.IsAndroid(),
            OperatingSystem.IsIOS() || OperatingSystem.IsMacCatalyst());

    private static string CurrentLocale()
    {
        var name = CultureInfo.CurrentUICulture.Name;
        return name.Length > DataCollectionDefaults.MaxLocaleLength
            ? name[..DataCollectionDefaults.MaxLocaleLength]
            : name;
    }
}
