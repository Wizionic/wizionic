using System.Globalization;
using System.Text.Json;
using App.Core.Cloud;

namespace App.Core.DataCollection;

/// <summary>
/// Pure builders/parsers for the collection API contract. All JSON keys use the server's
/// snake_case wire format; nothing here performs I/O.
/// </summary>
public static class DataCollectionPayloads
{
    public static bool IsTrainingConsentActive(DataCollectionSettings? settings) =>
        settings is { TrainingConsentEnabled: true, TrainingConsentAtUtc: not null }
        && string.Equals(
            settings.TrainingConsentPolicyVersion,
            DataCollectionDefaults.ConsentPolicyVersion,
            StringComparison.Ordinal);

    public static string DescribePlatform(
        bool isBrowser,
        bool isWindows,
        bool isLinux,
        bool isMacOs,
        bool isAndroid,
        bool isIos) =>
        isBrowser ? "browser"
        : isAndroid ? "android"
        : isIos ? "ios"
        : isWindows ? "windows"
        : isLinux ? "linux"
        : isMacOs ? "macos"
        : "unknown";

    /// <summary>Maps a catalog model id to a dataset provider label.</summary>
    public static string? ProviderFromModelId(string? modelId)
    {
        var id = (modelId ?? "").Trim();
        if (id.Length == 0)
            return null;
        if (id.StartsWith("lemonade/", StringComparison.OrdinalIgnoreCase))
            return "lemonade";
        if (id.StartsWith("ollama/", StringComparison.OrdinalIgnoreCase))
            return "ollama";
        if (CloudModelId.TryParse(id, out var providerId, out _))
            return providerId;
        if (CloudModelId.IsCloud(id))
            return "cloud";
        return null;
    }

    public static bool TryBuildFeedbackJson(
        FeedbackReport report,
        string installId,
        DateTimeOffset consentedAtUtc,
        out string json,
        out string error)
    {
        json = "";
        error = "";

        var kind = (report.Kind ?? "").Trim();
        if (!FeedbackKinds.IsValid(kind))
        {
            error = "Choose a bug report or feature request.";
            return false;
        }

        var title = (report.Title ?? "").Trim();
        if (title.Length == 0)
        {
            error = "A title is required.";
            return false;
        }
        if (title.Length > DataCollectionDefaults.MaxTitleLength)
        {
            error = $"Keep the title to {DataCollectionDefaults.MaxTitleLength} characters or less.";
            return false;
        }

        var body = (report.Body ?? "").Trim();
        if (body.Length == 0)
        {
            error = "Describe what happened or what you want.";
            return false;
        }
        if (body.Length > DataCollectionDefaults.MaxBodyLength)
        {
            error = $"Keep the description to {DataCollectionDefaults.MaxBodyLength:N0} characters or less.";
            return false;
        }

        var appVersion = (report.AppVersion ?? "").Trim();
        if (appVersion.Length == 0 || appVersion.Length > DataCollectionDefaults.MaxAppVersionLength)
        {
            error = "The app version is missing or too long.";
            return false;
        }

        var platform = (report.Platform ?? "").Trim();
        if (platform.Length == 0 || platform.Length > DataCollectionDefaults.MaxPlatformLength)
        {
            error = "The platform is missing or too long.";
            return false;
        }

        var locale = (report.Locale ?? "").Trim();
        if (locale.Length > DataCollectionDefaults.MaxLocaleLength)
            locale = locale[..DataCollectionDefaults.MaxLocaleLength];

        var email = (report.ContactEmail ?? "").Trim();
        if (email.Length > 0)
        {
            if (email.Length > DataCollectionDefaults.MaxContactEmailLength
                || !IsLooseEmail(email))
            {
                error = "Enter a valid contact email or leave it blank.";
                return false;
            }
        }

        var install = (installId ?? "").Trim();
        if (install.Length < DataCollectionDefaults.MinInstallIdLength
            || install.Length > DataCollectionDefaults.MaxInstallIdLength)
        {
            error = "Could not determine this device's install id.";
            return false;
        }

        var payload = new Dictionary<string, object?>
        {
            ["kind"] = kind,
            ["title"] = title,
            ["body"] = body,
            ["app_version"] = appVersion,
            ["platform"] = platform,
            ["consent_policy_version"] = DataCollectionDefaults.ConsentPolicyVersion,
            ["consented_at"] = FormatUtc(consentedAtUtc),
            ["install_id"] = install
        };
        if (locale.Length > 0)
            payload["locale"] = locale;
        if (email.Length > 0)
            payload["contact_email"] = email;

        json = JsonSerializer.Serialize(payload);
        return true;
    }

    public static bool TryBuildTrainingJson(
        DataCollectionTrainingTrace trace,
        string installId,
        DateTimeOffset consentedAtUtc,
        out string json,
        out string error)
    {
        json = "";
        error = "";

        var model = (trace.ModelId ?? "").Trim();
        if (model.Length == 0 || model.Length > DataCollectionDefaults.MaxModelLength)
        {
            error = "The model id is missing or too long.";
            return false;
        }

        var appVersion = (trace.AppVersion ?? "").Trim();
        if (appVersion.Length == 0 || appVersion.Length > DataCollectionDefaults.MaxAppVersionLength)
        {
            error = "The app version is missing or too long.";
            return false;
        }

        var platform = (trace.Platform ?? "").Trim();
        if (platform.Length == 0 || platform.Length > DataCollectionDefaults.MaxPlatformLength)
        {
            error = "The platform is missing or too long.";
            return false;
        }

        var install = (installId ?? "").Trim();
        if (install.Length < DataCollectionDefaults.MinInstallIdLength
            || install.Length > DataCollectionDefaults.MaxInstallIdLength)
        {
            error = "Could not determine this device's install id.";
            return false;
        }

        if (trace.Messages is null || trace.Messages.Count == 0)
        {
            error = "A training trace needs at least one message.";
            return false;
        }
        if (trace.ToolCalls is null || trace.ToolCalls.Count == 0)
        {
            error = "A training trace needs at least one tool call.";
            return false;
        }

        var messages = trace.Messages
            .Where(m => m is not null && !string.IsNullOrWhiteSpace(m.Role))
            .Take(64)
            .Select(m => new Dictionary<string, object?>
            {
                ["role"] = m.Role.Trim(),
                ["content"] = Truncate((m.Content ?? "").Trim(), DataCollectionDefaults.MaxMessageChars)
            })
            .ToList();
        if (messages.Count == 0)
        {
            error = "A training trace needs at least one message.";
            return false;
        }

        var tools = (trace.Tools ?? Array.Empty<DataCollectionToolDefinition>())
            .Where(t => t is not null && !string.IsNullOrWhiteSpace(t.Name))
            .Take(DataCollectionDefaults.MaxTools)
            .Select(t => new Dictionary<string, object?>
            {
                ["name"] = t.Name.Trim(),
                ["description"] = Truncate((t.Description ?? "").Trim(), DataCollectionDefaults.MaxToolDescriptionChars),
                ["parameters"] = ParseJsonOrFallback(t.ParametersJson, DataCollectionDefaults.MaxToolSchemaChars)
            })
            .ToList();

        var toolCalls = trace.ToolCalls
            .Where(c => c is not null && !string.IsNullOrWhiteSpace(c.Name))
            .Take(DataCollectionDefaults.MaxToolCalls)
            .Select(c => new Dictionary<string, object?>
            {
                ["name"] = c.Name.Trim(),
                ["arguments"] = ParseJsonOrFallback(c.ArgumentsJson, DataCollectionDefaults.MaxToolArgumentsChars),
                ["result"] = Truncate(c.Result ?? "", DataCollectionDefaults.MaxToolResultChars),
                ["status"] = string.Equals(c.Status, "failed", StringComparison.OrdinalIgnoreCase)
                    ? "failed"
                    : "succeeded"
            })
            .ToList();
        if (toolCalls.Count == 0)
        {
            error = "A training trace needs at least one tool call.";
            return false;
        }

        var outcome = TrainingOutcomes.IsValid(trace.Outcome)
            ? trace.Outcome
            : TrainingOutcomes.Unknown;

        var source = string.IsNullOrWhiteSpace(trace.Source) ? "chat" : trace.Source.Trim();
        var tags = new List<string>();
        AddTag(tags, source);
        AddTag(tags, "platform:" + platform);

        var provider = string.IsNullOrWhiteSpace(trace.Provider)
            ? ProviderFromModelId(model)
            : trace.Provider.Trim();
        if (provider is not null && provider.Length > DataCollectionDefaults.MaxModelLength)
            provider = provider[..DataCollectionDefaults.MaxModelLength];

        var payload = new Dictionary<string, object?>
        {
            ["schema_version"] = DataCollectionDefaults.TrainingSchemaVersion,
            ["model"] = model,
            ["provider"] = provider,
            ["app_version"] = appVersion,
            ["messages"] = messages,
            ["tools"] = tools,
            ["tool_calls"] = toolCalls,
            ["outcome"] = outcome,
            ["tags"] = tags,
            ["consent_policy_version"] = DataCollectionDefaults.ConsentPolicyVersion,
            ["consented_at"] = FormatUtc(consentedAtUtc),
            ["install_id"] = install
        };

        json = JsonSerializer.Serialize(payload);
        return true;
    }

    public static DataCollectionResult ParseSubmissionResult(string? json, bool expectReceipt)
    {
        if (string.IsNullOrWhiteSpace(json))
            return DataCollectionResult.Failed("The server returned an empty response.");

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return DataCollectionResult.Failed("The server returned an unexpected response.");

            var id = GetString(root, "id");
            if (string.IsNullOrWhiteSpace(id))
                return DataCollectionResult.Failed("The server response was missing an id.");

            var duplicate = root.TryGetProperty("duplicate", out var dup)
                            && dup.ValueKind == JsonValueKind.True;
            var receipt = root.TryGetProperty("receipt_token", out var receiptElement)
                          && receiptElement.ValueKind == JsonValueKind.String
                ? receiptElement.GetString()
                : null;
            if (!expectReceipt)
                receipt = null;

            DateTimeOffset? createdAt = null;
            var created = GetString(root, "created_at");
            if (!string.IsNullOrWhiteSpace(created)
                && DateTimeOffset.TryParse(
                    created,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var parsed))
            {
                createdAt = parsed;
            }

            return DataCollectionResult.Ok(id, duplicate, receipt, createdAt);
        }
        catch (JsonException)
        {
            return DataCollectionResult.Failed("The server returned an unexpected response.");
        }
    }

    public static bool ParseAvailability(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && doc.RootElement.TryGetProperty("available", out var available)
                   && available.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Adds a receipt newest-first, replacing an existing receipt with the same id.</summary>
    public static IReadOnlyList<DataCollectionReceipt> AddReceipt(
        IReadOnlyList<DataCollectionReceipt> existing,
        DataCollectionReceipt receipt)
    {
        var list = existing
            .Where(r => r is not null && !string.IsNullOrWhiteSpace(r.Id) && !string.Equals(r.Id, receipt.Id, StringComparison.Ordinal))
            .ToList();
        list.Insert(0, receipt);
        if (list.Count > DataCollectionDefaults.MaxReceipts)
            list = list.GetRange(0, DataCollectionDefaults.MaxReceipts);
        return list;
    }

    public static IReadOnlyList<DataCollectionReceipt> RemoveReceipt(
        IReadOnlyList<DataCollectionReceipt> existing,
        string id) =>
        existing.Where(r => r is not null && !string.Equals(r.Id, id, StringComparison.Ordinal)).ToList();

    public static string ShortReceiptTitle(string? title)
    {
        var t = (title ?? "").Trim();
        if (t.Length <= 80)
            return t;
        return t[..79].TrimEnd() + "…";
    }

    public static bool IsLooseEmail(string value) =>
        value.Length is >= 3 and <= DataCollectionDefaults.MaxContactEmailLength
        && value.Count(c => c == '@') == 1
        && value.IndexOf('@') > 0
        && value.IndexOf('@') < value.Length - 1
        && value.IndexOf('.', value.IndexOf('@')) > value.IndexOf('@')
        && !value.Any(char.IsWhiteSpace);

    private static string FormatUtc(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static string GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static object? ParseJsonOrFallback(string? raw, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return new Dictionary<string, object?>();

        var text = raw.Trim();
        if (text.Length > maxChars)
            return text[..maxChars];

        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return text;
        }
    }

    private static string Truncate(string value, int maxChars)
    {
        if (value.Length <= maxChars)
            return value;
        if (maxChars <= 1)
            return value[..maxChars];
        return value[..(maxChars - 1)] + "…";
    }

    private static void AddTag(List<string> tags, string tag)
    {
        var value = (tag ?? "").Trim();
        if (value.Length == 0)
            return;
        if (value.Length > DataCollectionDefaults.MaxTagLength)
            value = value[..DataCollectionDefaults.MaxTagLength];
        if (tags.Count >= DataCollectionDefaults.MaxTags
            || tags.Contains(value, StringComparer.Ordinal))
            return;
        tags.Add(value);
    }
}
