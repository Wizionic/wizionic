using System.Text.Json;
using App.Core.DataCollection;

namespace Wizionic.Tests;

public class DataCollectionPayloadTests
{
    private const string InstallId = "11111111-2222-3333-4444-555555555555";
    private static readonly DateTimeOffset ConsentTime = new(2026, 12, 24, 15, 30, 0, TimeSpan.Zero);

    [Fact]
    public void Training_consent_requires_enabled_timestamp_and_current_policy()
    {
        var settings = new DataCollectionSettings
        {
            TrainingConsentEnabled = true,
            TrainingConsentAtUtc = ConsentTime,
            TrainingConsentPolicyVersion = DataCollectionDefaults.ConsentPolicyVersion
        };
        Assert.True(DataCollectionPayloads.IsTrainingConsentActive(settings));

        settings.TrainingConsentPolicyVersion = "older-policy";
        Assert.False(DataCollectionPayloads.IsTrainingConsentActive(settings));

        settings.TrainingConsentPolicyVersion = DataCollectionDefaults.ConsentPolicyVersion;
        settings.TrainingConsentAtUtc = null;
        Assert.False(DataCollectionPayloads.IsTrainingConsentActive(settings));

        settings.TrainingConsentAtUtc = ConsentTime;
        settings.TrainingConsentEnabled = false;
        Assert.False(DataCollectionPayloads.IsTrainingConsentActive(settings));
        Assert.False(DataCollectionPayloads.IsTrainingConsentActive(null));
    }

    [Fact]
    public void DescribePlatform_maps_flags()
    {
        Assert.Equal("browser", DataCollectionPayloads.DescribePlatform(true, false, false, false, false, false));
        Assert.Equal("windows", DataCollectionPayloads.DescribePlatform(false, true, false, false, false, false));
        Assert.Equal("linux", DataCollectionPayloads.DescribePlatform(false, false, true, false, false, false));
        Assert.Equal("macos", DataCollectionPayloads.DescribePlatform(false, false, false, true, false, false));
        Assert.Equal("android", DataCollectionPayloads.DescribePlatform(false, false, false, false, true, false));
        Assert.Equal("ios", DataCollectionPayloads.DescribePlatform(false, false, false, false, false, true));
        Assert.Equal("unknown", DataCollectionPayloads.DescribePlatform(false, false, false, false, false, false));
    }

    [Fact]
    public void Provider_is_derived_from_catalog_model_id()
    {
        Assert.Equal("lemonade", DataCollectionPayloads.ProviderFromModelId("lemonade/Qwen3-8B"));
        Assert.Equal("ollama", DataCollectionPayloads.ProviderFromModelId("ollama/llama3"));
        Assert.Equal("openai", DataCollectionPayloads.ProviderFromModelId("cloud/openai/gpt-4o-mini"));
        Assert.Null(DataCollectionPayloads.ProviderFromModelId("unknown/model"));
        Assert.Null(DataCollectionPayloads.ProviderFromModelId(""));
    }

    [Fact]
    public void Feedback_payload_uses_server_wire_format_and_trims()
    {
        var report = new FeedbackReport(
            "bug",
            "  Crash on launch  ",
            "  Steps to reproduce  ",
            ContactEmail: "  user@example.com ",
            AppVersion: "1.2.3",
            Platform: "linux",
            Locale: "en-US");

        Assert.True(DataCollectionPayloads.TryBuildFeedbackJson(
            report, InstallId, ConsentTime, out var json, out var error), error);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("bug", root.GetProperty("kind").GetString());
        Assert.Equal("Crash on launch", root.GetProperty("title").GetString());
        Assert.Equal("Steps to reproduce", root.GetProperty("body").GetString());
        Assert.Equal("1.2.3", root.GetProperty("app_version").GetString());
        Assert.Equal("linux", root.GetProperty("platform").GetString());
        Assert.Equal("en-US", root.GetProperty("locale").GetString());
        Assert.Equal("user@example.com", root.GetProperty("contact_email").GetString());
        Assert.Equal(DataCollectionDefaults.ConsentPolicyVersion, root.GetProperty("consent_policy_version").GetString());
        Assert.Equal("2026-12-24T15:30:00Z", root.GetProperty("consented_at").GetString());
        Assert.Equal(InstallId, root.GetProperty("install_id").GetString());
        Assert.False(root.TryGetProperty("install_id_hash", out _));
    }

    [Fact]
    public void Feedback_payload_omits_empty_optional_fields()
    {
        var report = new FeedbackReport("feature", "Dark mode", "Please add it", AppVersion: "1.2.3", Platform: "browser");
        Assert.True(DataCollectionPayloads.TryBuildFeedbackJson(
            report, InstallId, ConsentTime, out var json, out var error), error);
        using var doc = JsonDocument.Parse(json);
        Assert.False(doc.RootElement.TryGetProperty("contact_email", out _));
        Assert.False(doc.RootElement.TryGetProperty("locale", out _));
    }

    [Theory]
    [InlineData("question", "Title", "Body", null, "1.2.3", "linux", "Choose a bug report or feature request.")]
    [InlineData("bug", "   ", "Body", null, "1.2.3", "linux", "A title is required.")]
    [InlineData("bug", "Title", "   ", null, "1.2.3", "linux", "Describe what happened or what you want.")]
    [InlineData("bug", "Title", "Body", "not-an-email", "1.2.3", "linux", "Enter a valid contact email or leave it blank.")]
    [InlineData("bug", "Title", "Body", null, "", "linux", "The app version is missing or too long.")]
    [InlineData("bug", "Title", "Body", null, "1.2.3", "", "The platform is missing or too long.")]
    public void Feedback_payload_rejects_invalid_input(
        string kind,
        string title,
        string body,
        string? email,
        string appVersion,
        string platform,
        string expectedError)
    {
        var report = new FeedbackReport(kind, title, body, email, appVersion, platform);
        Assert.False(DataCollectionPayloads.TryBuildFeedbackJson(
            report, InstallId, ConsentTime, out _, out var error));
        Assert.Equal(expectedError, error);
    }

    [Fact]
    public void Feedback_payload_rejects_overlong_title_body_and_install_id()
    {
        var longTitle = new FeedbackReport("bug", new string('x', 201), "Body", AppVersion: "1", Platform: "linux");
        Assert.False(DataCollectionPayloads.TryBuildFeedbackJson(longTitle, InstallId, ConsentTime, out _, out _));

        var longBody = new FeedbackReport("bug", "Title", new string('x', 20_001), AppVersion: "1", Platform: "linux");
        Assert.False(DataCollectionPayloads.TryBuildFeedbackJson(longBody, InstallId, ConsentTime, out _, out _));

        var valid = new FeedbackReport("bug", "Title", "Body", AppVersion: "1", Platform: "linux");
        Assert.False(DataCollectionPayloads.TryBuildFeedbackJson(valid, "short", ConsentTime, out _, out var error));
        Assert.Contains("install id", error);
    }

    [Fact]
    public void Training_payload_builds_trace_with_derived_provider_and_tags()
    {
        var trace = new DataCollectionTrainingTrace(
            ModelId: "cloud/openai/gpt-4o-mini",
            Provider: null,
            AppVersion: "1.2.3",
            Platform: "linux",
            Messages:
            [
                new DataCollectionTrainingMessage("user", "What is the weather?"),
                new DataCollectionTrainingMessage("assistant", "It is sunny.")
            ],
            Tools:
            [
                new DataCollectionToolDefinition("weather.get", "Get weather", """{"type":"object"}""")
            ],
            ToolCalls:
            [
                new DataCollectionToolCall("weather.get", """{"city":"Paris"}""", "Sunny, 21C", "succeeded")
            ],
            Outcome: TrainingOutcomes.Success,
            Source: "chat");

        Assert.True(DataCollectionPayloads.TryBuildTrainingJson(
            trace, InstallId, ConsentTime, out var json, out var error), error);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("v1", root.GetProperty("schema_version").GetString());
        Assert.Equal("cloud/openai/gpt-4o-mini", root.GetProperty("model").GetString());
        Assert.Equal("openai", root.GetProperty("provider").GetString());
        Assert.Equal("1.2.3", root.GetProperty("app_version").GetString());
        Assert.Equal("success", root.GetProperty("outcome").GetString());
        Assert.Equal(2, root.GetProperty("messages").GetArrayLength());
        Assert.Equal("weather.get", root.GetProperty("tools")[0].GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Object, root.GetProperty("tools")[0].GetProperty("parameters").ValueKind);
        Assert.Equal("weather.get", root.GetProperty("tool_calls")[0].GetProperty("name").GetString());
        Assert.Equal("Paris", root.GetProperty("tool_calls")[0].GetProperty("arguments").GetProperty("city").GetString());
        Assert.Equal("Sunny, 21C", root.GetProperty("tool_calls")[0].GetProperty("result").GetString());
        Assert.Equal("succeeded", root.GetProperty("tool_calls")[0].GetProperty("status").GetString());
        Assert.Contains("chat", root.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
        Assert.Contains("platform:linux", root.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal(InstallId, root.GetProperty("install_id").GetString());
        Assert.Equal(DataCollectionDefaults.ConsentPolicyVersion, root.GetProperty("consent_policy_version").GetString());
    }

    [Fact]
    public void Training_payload_truncates_long_text_and_uses_explicit_provider()
    {
        var trace = new DataCollectionTrainingTrace(
            ModelId: "lemonade/Qwen3-8B",
            Provider: "custom-provider",
            AppVersion: "1.2.3",
            Platform: "browser",
            Messages:
            [
                new DataCollectionTrainingMessage("user", new string('u', DataCollectionDefaults.MaxMessageChars + 100)),
                new DataCollectionTrainingMessage("assistant", "Done")
            ],
            Tools: [],
            ToolCalls:
            [
                new DataCollectionToolCall("tool", "not json", new string('r', DataCollectionDefaults.MaxToolResultChars + 100), "failed")
            ],
            Outcome: TrainingOutcomes.Error);

        Assert.True(DataCollectionPayloads.TryBuildTrainingJson(
            trace, InstallId, ConsentTime, out var json, out var error), error);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("custom-provider", root.GetProperty("provider").GetString());
        Assert.True(root.GetProperty("messages")[0].GetProperty("content").GetString()!.Length <= DataCollectionDefaults.MaxMessageChars);
        Assert.True(root.GetProperty("tool_calls")[0].GetProperty("result").GetString()!.Length <= DataCollectionDefaults.MaxToolResultChars);
        Assert.Equal("not json", root.GetProperty("tool_calls")[0].GetProperty("arguments").GetString());
        Assert.Equal("failed", root.GetProperty("tool_calls")[0].GetProperty("status").GetString());
        Assert.Equal(0, root.GetProperty("tools").GetArrayLength());
        var tags = root.GetProperty("tags").EnumerateArray().Select(t => t.GetString()).ToList();
        Assert.Contains("chat", tags);
        Assert.Contains("platform:browser", tags);
    }

    [Fact]
    public void Training_payload_rejects_missing_messages_or_tool_calls()
    {
        var noMessages = new DataCollectionTrainingTrace(
            "lemonade/m", null, "1", "linux", [], [], [new DataCollectionToolCall("t", "{}", "", "succeeded")], "success");
        Assert.False(DataCollectionPayloads.TryBuildTrainingJson(noMessages, InstallId, ConsentTime, out _, out _));

        var noCalls = new DataCollectionTrainingTrace(
            "lemonade/m", null, "1", "linux", [new DataCollectionTrainingMessage("user", "hi")], [], [], "success");
        Assert.False(DataCollectionPayloads.TryBuildTrainingJson(noCalls, InstallId, ConsentTime, out _, out _));
    }

    [Fact]
    public void Submission_response_parses_create_and_duplicate()
    {
        var created = DataCollectionPayloads.ParseSubmissionResult(
            """{"id":"abc","duplicate":false,"receipt_token":"secret","created_at":"2026-12-24T15:30:00Z"}""",
            expectReceipt: true);
        Assert.True(created.Success);
        Assert.False(created.Duplicate);
        Assert.Equal("abc", created.Id);
        Assert.Equal("secret", created.ReceiptToken);
        Assert.Equal(ConsentTime, created.CreatedAtUtc);

        var duplicate = DataCollectionPayloads.ParseSubmissionResult(
            """{"id":"abc","duplicate":true,"receipt_token":null}""",
            expectReceipt: true);
        Assert.True(duplicate.Success);
        Assert.True(duplicate.Duplicate);
        Assert.Null(duplicate.ReceiptToken);

        var training = DataCollectionPayloads.ParseSubmissionResult(
            """{"id":"t1","duplicate":false,"receipt_token":"unused"}""",
            expectReceipt: false);
        Assert.True(training.Success);
        Assert.Null(training.ReceiptToken);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("not json", false)]
    [InlineData("{}", false)]
    [InlineData("""{"duplicate":true}""", false)]
    public void Submission_response_rejects_bad_payloads(string json, bool expectedSuccess)
    {
        var result = DataCollectionPayloads.ParseSubmissionResult(json, expectReceipt: true);
        Assert.Equal(expectedSuccess, result.Success);
        if (!expectedSuccess)
            Assert.NotNull(result.Error);
    }

    [Fact]
    public void Availability_parses_only_explicit_true()
    {
        Assert.True(DataCollectionPayloads.ParseAvailability("""{"available":true}"""));
        Assert.False(DataCollectionPayloads.ParseAvailability("""{"available":false}"""));
        Assert.False(DataCollectionPayloads.ParseAvailability("""{"available":"true"}"""));
        Assert.False(DataCollectionPayloads.ParseAvailability("not json"));
        Assert.False(DataCollectionPayloads.ParseAvailability(null));
    }

    [Fact]
    public void Receipts_are_newest_first_deduplicated_and_capped()
    {
        var first = new DataCollectionReceipt("1", "t1", "bug", "First", ConsentTime);
        var second = new DataCollectionReceipt("2", "t2", "feature", "Second", ConsentTime);
        var list = DataCollectionPayloads.AddReceipt(Array.Empty<DataCollectionReceipt>(), first);
        list = DataCollectionPayloads.AddReceipt(list, second);
        Assert.Equal(["2", "1"], list.Select(r => r.Id));

        var replaced = DataCollectionPayloads.AddReceipt(list, first with { ReceiptToken = "new-token" });
        Assert.Equal(["1", "2"], replaced.Select(r => r.Id));
        Assert.Equal("new-token", replaced[0].ReceiptToken);

        IReadOnlyList<DataCollectionReceipt> many = Array.Empty<DataCollectionReceipt>();
        for (var i = 0; i < DataCollectionDefaults.MaxReceipts + 5; i++)
        {
            many = DataCollectionPayloads.AddReceipt(
                many,
                new DataCollectionReceipt(i.ToString(), "t", "bug", "Item " + i, ConsentTime));
        }
        Assert.Equal(DataCollectionDefaults.MaxReceipts, many.Count);
        Assert.Equal(DataCollectionDefaults.MaxReceipts + 4, int.Parse(many[0].Id));

        var removed = DataCollectionPayloads.RemoveReceipt(replaced, "1");
        Assert.Equal(["2"], removed.Select(r => r.Id));
    }

    [Fact]
    public void Receipt_title_is_shortened()
    {
        Assert.Equal("Short", DataCollectionPayloads.ShortReceiptTitle("  Short  "));
        var shortened = DataCollectionPayloads.ShortReceiptTitle(new string('x', 120));
        Assert.True(shortened.Length <= 80);
        Assert.EndsWith("…", shortened);
    }

    [Theory]
    [InlineData("user@example.com", true)]
    [InlineData(" user@example.com ", false)]
    [InlineData("userexample.com", false)]
    [InlineData("user@example", false)]
    [InlineData("@example.com", false)]
    [InlineData("", false)]
    public void Loose_email_check(string value, bool expected)
    {
        Assert.Equal(expected, DataCollectionPayloads.IsLooseEmail(value));
    }
}
