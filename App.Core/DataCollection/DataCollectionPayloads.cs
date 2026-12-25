using System.Globalization;
using System.Text;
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
        if (report.Metadata is { Count: > 0 })
        {
            var meta = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in report.Metadata)
            {
                var key = (pair.Key ?? "").Trim();
                if (key.Length == 0 || key.Length > 64)
                    continue;
                var value = (pair.Value ?? "").Trim();
                if (value.Length > 256)
                    value = value[..256];
                meta[key] = value;
            }
            if (meta.Count > 0)
                payload["metadata"] = meta;
        }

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


    public static string? ValidateAttachments(IReadOnlyList<DataCollectionAttachment>? attachments)
    {
        if (attachments is null || attachments.Count == 0)
            return null;
        if (attachments.Count > DataCollectionDefaults.MaxAttachments)
            return $"Attach at most {DataCollectionDefaults.MaxAttachments} files.";

        foreach (var attachment in attachments)
        {
            if (attachment is null || attachment.Content is null || attachment.Content.Length == 0)
                return "An attachment is empty.";
            if (attachment.Content.Length > DataCollectionDefaults.MaxAttachmentBytes)
                return $"“{ShortAttachmentName(attachment.FileName)}” is too large (max 5 MB).";
            if (!IsAllowedAttachmentType(attachment.ContentType))
                return $"“{ShortAttachmentName(attachment.FileName)}” is not a supported attachment type.";
        }
        return null;
    }

    public static bool IsAllowedAttachmentType(string? contentType) =>
        (contentType ?? "").Trim().Split(';', 2)[0].Trim().ToLowerInvariant()
        is "image/png" or "image/jpeg" or "image/webp"
            or "text/plain" or "text/markdown" or "application/json";

    public static string SafeAttachmentFileName(string? fileName, string contentType, string fallback = "attachment")
    {
        var raw = (fileName ?? "").Replace('\\', '/');
        var slash = raw.LastIndexOf('/');
        if (slash >= 0)
            raw = raw[(slash + 1)..];
        var clean = new string(raw.Trim().Select(c =>
            char.IsLetterOrDigit(c) || c is '.' or '_' or '-' or ' ' ? c : '_').ToArray()).Trim(' ', '.');
        if (clean.Length == 0)
            clean = fallback;
        if (clean.Length > 200)
            clean = clean[..200];
        var normalized = (contentType ?? "").Split(';', 2)[0].Trim().ToLowerInvariant();
        var ext = normalized switch
        {
            "image/png" => ".png",
            "image/jpeg" => ".jpg",
            "image/webp" => ".webp",
            "text/plain" => ".txt",
            "text/markdown" => ".md",
            "application/json" => ".json",
            _ => ""
        };
        if (ext.Length > 0 && !clean.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            clean += ext;
        return clean.Length > 255 ? clean[..255] : clean;
    }

    public static bool HasToolTrace(FeedbackChatContext? context) =>
        context?.Messages is { Count: > 0 } messages
        && messages.Any(m => !string.IsNullOrWhiteSpace(m.ToolTrace) || !string.IsNullOrWhiteSpace(m.StatsLine));

    public static string BuildChatTranscript(FeedbackChatContext context)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Wizionic chat transcript");
        if (!string.IsNullOrWhiteSpace(context.ConversationTitle))
            sb.AppendLine($"Chat: {context.ConversationTitle.Trim()}");
        if (!string.IsNullOrWhiteSpace(context.ModelId))
            sb.AppendLine($"Model: {context.ModelId.Trim()}");
        sb.AppendLine($"Exported: {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine();

        var count = 0;
        foreach (var message in context.Messages ?? Array.Empty<FeedbackContextMessage>())
        {
            if (message is null)
                continue;
            if (sb.Length >= DataCollectionDefaults.MaxTranscriptChars)
            {
                sb.AppendLine("[Transcript truncated; more messages were not included.]");
                break;
            }
            count++;
            var role = string.IsNullOrWhiteSpace(message.Role) ? "unknown" : message.Role.Trim();
            sb.AppendLine($"## {count}. {role}");
            if (message.Timestamp.HasValue)
                sb.AppendLine($"- Time: {message.Timestamp.Value.ToUniversalTime():yyyy-MM-dd HH:mm:ss} UTC");
            if (!string.IsNullOrWhiteSpace(message.ModelUsed))
                sb.AppendLine($"- Model: {message.ModelUsed.Trim()}");
            if (message.AttachmentSummaries is { Count: > 0 })
                sb.AppendLine($"- Attachments: {string.Join("; ", message.AttachmentSummaries)}");
            sb.AppendLine();
            sb.AppendLine((message.Content ?? "").Trim());
            sb.AppendLine();
        }
        if (count == 0)
            sb.AppendLine("(No visible messages.)");
        return TruncateWithNote(sb.ToString(), DataCollectionDefaults.MaxTranscriptChars, "[Transcript truncated.]");
    }

    public static string BuildToolTraceLog(FeedbackChatContext context)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Wizionic tool & model trace");
        if (!string.IsNullOrWhiteSpace(context.ConversationTitle))
            sb.AppendLine($"Chat: {context.ConversationTitle.Trim()}");
        sb.AppendLine($"Exported: {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine();

        var index = 0;
        var messages = context.Messages ?? Array.Empty<FeedbackContextMessage>();
        for (var i = 0; i < messages.Count; i++)
        {
            var message = messages[i];
            if (message is null || (string.IsNullOrWhiteSpace(message.ToolTrace) && string.IsNullOrWhiteSpace(message.StatsLine)))
                continue;
            if (sb.Length >= DataCollectionDefaults.MaxToolTraceChars)
            {
                sb.AppendLine("[Tool trace truncated; more turns were not included.]");
                break;
            }
            index++;
            var role = string.IsNullOrWhiteSpace(message.Role) ? "assistant" : message.Role.Trim();
            sb.AppendLine($"=== Turn {i + 1} · {role} ===");
            if (!string.IsNullOrWhiteSpace(message.ModelUsed))
                sb.AppendLine($"Model: {message.ModelUsed.Trim()}");
            if (!string.IsNullOrWhiteSpace(message.StatsLine))
                sb.AppendLine($"Stats: {message.StatsLine.Trim()}");
            if (!string.IsNullOrWhiteSpace(message.ToolTrace))
            {
                sb.AppendLine("Trace:");
                sb.AppendLine(message.ToolTrace.Trim());
            }
            sb.AppendLine();
        }
        if (index == 0)
            sb.AppendLine("(No tool trace was recorded for this chat.)");
        return TruncateWithNote(sb.ToString(), DataCollectionDefaults.MaxToolTraceChars, "[Tool trace truncated.]");
    }

    public static DataCollectionAttachment CreateTextAttachment(
        string fileName,
        string contentType,
        string text) =>
        new(fileName, contentType, Encoding.UTF8.GetBytes(text ?? ""));

    private static string ShortAttachmentName(string? name)
    {
        var value = string.IsNullOrWhiteSpace(name) ? "attachment" : name.Trim();
        return value.Length > 60 ? value[..60] + "…" : value;
    }

    private static string TruncateWithNote(string value, int maxChars, string note)
    {
        if (value.Length <= maxChars)
            return value;
        var suffix = "\n\n" + note;
        var take = Math.Max(0, maxChars - suffix.Length);
        return value[..take] + suffix;
    }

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
