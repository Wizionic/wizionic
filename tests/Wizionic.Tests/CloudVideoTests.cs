using System.Text.Json;
using App.Core.Cloud;
using App.Core.Lemonade;
using App.Core.ModelsDev;
using App.Core.Skills;
using App.Core.Storage;
using App.Core.Tools;
using App.Shared.Services.Cloud;
using App.Shared.Services.Tools;

namespace Wizionic.Tests;

public class CloudVideoTests
{
    [Theory]
    [InlineData("https://api.cometapi.com/v1", "https://api.cometapi.com/v1/videos")]
    [InlineData("https://api.cometapi.com", "https://api.cometapi.com/v1/videos")]
    [InlineData("https://api.cometapi.com/v1/", "https://api.cometapi.com/v1/videos")]
    [InlineData("https://api.example.com/openai/v1", "https://api.example.com/openai/v1/videos")]
    public void Video_urls_append_to_the_normalized_base(string baseUrl, string expected)
    {
        Assert.Equal(expected, CloudVideoRoutes.VideosUrl(baseUrl));
    }

    [Fact]
    public void Poll_content_and_cancel_urls_escape_the_job_id()
    {
        const string root = "https://api.cometapi.com/v1";
        Assert.Equal(root + "/videos/job%201", CloudVideoRoutes.VideoUrl(root, "job 1"));
        Assert.Equal(root + "/videos/job%201/content", CloudVideoRoutes.ContentUrl(root, "job 1"));
        Assert.Equal(root + "/videos/job%201/cancel", CloudVideoRoutes.CancelUrl(root, "job 1"));
    }

    [Fact]
    public void Start_fields_include_required_model_prompt_seconds_and_size()
    {
        var fields = CloudVideoRoutes.BuildStartFields("wan3.0", "  A paper boat  ", 5, "720x1280");
        Assert.Equal("wan3.0", fields["model"]);
        Assert.Equal("A paper boat", fields["prompt"]);
        Assert.Equal("5", fields["seconds"]);
        Assert.Equal("720x1280", fields["size"]);

        var defaults = CloudVideoRoutes.BuildStartFields("wan3.0", "Prompt", 0, "bad");
        Assert.Equal("4", defaults["seconds"]);
        Assert.Equal(CloudVideoRoutes.DefaultSize, defaults["size"]);

        Assert.Equal("1280x720", CloudVideoRoutes.NormalizeSize("1280×720"));
        Assert.Equal(CloudVideoRoutes.DefaultSize, CloudVideoRoutes.NormalizeSize(""));
    }

    [Fact]
    public void Start_response_accepts_id_or_task_id_and_reports_errors()
    {
        var id = CloudVideoRoutes.ParseStartResponse(
            """{ "id": "vid_1", "status": "queued", "model": "wan3.0" }""", "fallback");
        Assert.True(id.Success);
        Assert.Equal("vid_1", id.Id);
        Assert.Equal("queued", id.Status);
        Assert.Equal("wan3.0", id.Model);

        var task = CloudVideoRoutes.ParseStartResponse(
            """{ "task_id": "task_2", "status": "in_progress" }""", "wan3.0");
        Assert.True(task.Success);
        Assert.Equal("task_2", task.Id);
        Assert.Equal("wan3.0", task.Model);

        var error = CloudVideoRoutes.ParseStartResponse(
            """{ "error": { "message": "Invalid model" } }""", "wan3.0");
        Assert.False(error.Success);
        Assert.Contains("Invalid model", error.Error, StringComparison.OrdinalIgnoreCase);

        var missing = CloudVideoRoutes.ParseStartResponse("{}", "wan3.0");
        Assert.False(missing.Success);
        Assert.Contains("job id", missing.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Status_parser_reads_progress_video_url_and_failure_states()
    {
        var running = CloudVideoRoutes.ParseStatus(
            """{ "id": "vid_1", "status": "in_progress", "progress": "45%", "model": "wan3.0" }""",
            "fallback");
        Assert.Equal("vid_1", running.Id);
        Assert.Equal("in_progress", running.Status);
        Assert.Equal(45, running.Progress);
        Assert.False(running.IsTerminal);

        var completed = CloudVideoRoutes.ParseStatus(
            """{ "id": "vid_1", "status": "completed", "progress": 100, "video_url": "https://cdn.example.test/v.mp4" }""",
            "fallback");
        Assert.Equal("completed", completed.Status);
        Assert.Equal(100, completed.Progress);
        Assert.Equal("https://cdn.example.test/v.mp4", completed.VideoUrl);
        Assert.True(completed.IsTerminal);
        Assert.False(completed.IsFailure);

        var nestedUrl = CloudVideoRoutes.ParseStatus(
            """{ "id": "vid_2", "status": "completed", "result": { "video_url": "https://cdn.example.test/nested.mp4" } }""",
            "fallback");
        Assert.Equal("https://cdn.example.test/nested.mp4", nestedUrl.VideoUrl);

        var failed = CloudVideoRoutes.ParseStatus(
            """{ "id": "vid_3", "status": "error", "error": { "message": "safety filter" } }""",
            "fallback");
        Assert.Equal("failed", failed.Status);
        Assert.True(failed.IsFailure);
        Assert.Contains("safety filter", failed.Error, StringComparison.OrdinalIgnoreCase);

        var errorOnly = CloudVideoRoutes.ParseStatus(
            """{ "task_id": "vid_4", "error": "provider failed" }""", "fallback");
        Assert.Equal("vid_4", errorOnly.Id);
        Assert.Equal("failed", errorOnly.Status);
        Assert.Contains("provider failed", errorOnly.Error, StringComparison.OrdinalIgnoreCase);

        var cancelled = CloudVideoRoutes.ParseStatus(
            """{ "id": "vid_5", "status": "cancelled" }""", "fallback");
        Assert.Equal("canceled", cancelled.Status);
        Assert.True(cancelled.IsFailure);
    }

    [Theory]
    [InlineData("queued", "queued")]
    [InlineData("In Progress", "in_progress")]
    [InlineData("processing", "in_progress")]
    [InlineData("SUCCEEDED", "completed")]
    [InlineData("failure", "failed")]
    [InlineData("cancelled", "canceled")]
    public void Status_names_are_normalized(string raw, string expected)
    {
        Assert.Equal(expected, CloudVideoRoutes.NormalizeStatus(raw));
    }

    [Theory]
    [InlineData("video/mp4", null, "mp4")]
    [InlineData("video/webm", null, "webm")]
    [InlineData("application/octet-stream", "https://cdn.example.test/clip.webm", "webm")]
    [InlineData(null, "https://cdn.example.test/clip.mov", "mov")]
    public void Extension_detection_prefers_content_type_and_url(string? contentType, string? url, string expected)
    {
        Assert.Equal(expected, CloudVideoRoutes.ExtensionFor(contentType, url));
    }

    [Theory]
    [InlineData("wan3.0", true)]
    [InlineData("wan3.0-prime", true)]
    [InlineData("happywan", true)]
    [InlineData("flux-3", true)]
    [InlineData("flux-3.1-image", false)]
    [InlineData("gemini-3.1-flash-image-preview", false)]
    [InlineData("gpt-image-2", false)]
    [InlineData("grok-2-vision", false)]
    [InlineData("veo-3.0-generate-preview", true)]
    [InlineData("seedance-1-0-pro", true)]
    [InlineData("cloud/comet/wan3.0", true)]
    [InlineData("kling_video", true)]
    [InlineData("kling_omni_video", true)]
    [InlineData("kling_tts", false)]
    [InlineData("kling_image", false)]
    [InlineData("kling_omni_image", false)]
    [InlineData("kling_lip_sync", true)]
    public void Video_model_name_classifier_handles_video_and_image_families(string model, bool expected)
    {
        Assert.Equal(expected, CloudVideoModelKind.IsLikelyVideoName(model));
    }

    [Theory]
    [InlineData("kling_tts", false, true, false)]
    [InlineData("kling_image", false, false, true)]
    [InlineData("kling_omni_image", false, false, true)]
    [InlineData("kling_video", true, false, false)]
    [InlineData("kling_omni_video", true, false, false)]
    [InlineData("wan3.0", true, false, false)]
    [InlineData("flux-3", true, false, false)]
    [InlineData("flux-3.1-image", false, false, true)]
    [InlineData("gemini-3.1-flash-image-preview", false, false, true)]
    public void Cloud_model_classifier_assigns_roles_independently(
        string model,
        bool isVideo,
        bool isTts,
        bool isImage)
    {
        var classified = CloudModelCatalogResolver.ClassifyOpenAiModel(model);
        Assert.NotNull(classified);
        Assert.Equal(isVideo, classified!.IsVideo);
        Assert.Equal(isTts, classified.IsTts);
        Assert.Equal(isImage, classified.IsImage);
        Assert.False(classified.IsChatEligible);
        Assert.False(classified.SupportsTools);
    }

    [Fact]
    public void Cloud_model_classifier_keeps_chat_models_chat_eligible()
    {
        var chat = CloudModelCatalogResolver.ClassifyOpenAiModel("grok-4.6");
        Assert.NotNull(chat);
        Assert.True(chat!.IsChatEligible);
        Assert.True(chat.SupportsTools);
        Assert.True(chat.SupportsVision);
        Assert.False(chat.IsVideo);
        Assert.False(chat.IsTts);
        Assert.False(chat.IsImage);
    }

    [Theory]
    [InlineData("wan3.0", true)]
    [InlineData("happywan", true)]
    [InlineData("some-t2v-model", false)]
    [InlineData("some-i2v-model", true)]
    [InlineData("wan2.1-t2v-1.3b", false)]
    public void Cloud_image_to_video_support_detects_text_only_ids(string model, bool expected)
    {
        Assert.Equal(expected, CloudVideoModelKind.SupportsImageToVideo(model));
    }

    [Fact]
    public void Video_models_are_not_chat_eligible_by_default()
    {
        var model = new CloudModelSettings { Name = "wan3.0", IsVideo = true };
        Assert.False(model.IsChatEligible);

        model.SupportsChat = true;
        Assert.True(model.IsChatEligible);
    }

    [Fact]
    public void Resolve_settings_preserves_user_video_override()
    {
        var existing = new CloudModelSettings
        {
            Name = "wan3.0",
            IsVideo = true,
            UserOverrideVideo = true,
            IsAdded = true
        };
        var discovered = new CloudModelSettings { Name = "wan3.0", IsVideo = false };

        var resolved = CloudModelCatalogResolver.ResolveSettings(discovered, existing, preserveExistingFlags: true);
        Assert.True(resolved.IsVideo);
        Assert.True(resolved.UserOverrideVideo);
    }

    [Fact]
    public void Resolve_settings_clears_old_chat_and_image_flags_when_reread_as_video()
    {
        var existing = new CloudModelSettings
        {
            Name = "wan3.0",
            SupportsChat = true,
            SupportsTools = true,
            IsImage = true,
            IsAdded = true
        };
        var discovered = new CloudModelSettings
        {
            Name = "wan3.0",
            SupportsChat = false,
            SupportsTools = false,
            IsVideo = true
        };

        var resolved = CloudModelCatalogResolver.ResolveSettings(discovered, existing, preserveExistingFlags: true);
        Assert.True(resolved.IsVideo);
        Assert.False(resolved.SupportsChat);
        Assert.False(resolved.SupportsTools);
        Assert.False(resolved.IsImage);
        Assert.False(resolved.IsChatEligible);
    }

    [Fact]
    public void Resolve_settings_repairs_stale_auto_video_flag()
    {
        var existing = new CloudModelSettings
        {
            Name = "kling_tts",
            SupportsChat = false,
            SupportsTools = false,
            IsVideo = true,
            UserOverrideVideo = false,
            IsAdded = true
        };
        var discovered = CloudModelCatalogResolver.ClassifyOpenAiModel("kling_tts")!;

        var resolved = CloudModelCatalogResolver.ResolveSettings(discovered, existing, preserveExistingFlags: true);
        Assert.False(resolved.IsVideo);
        Assert.True(resolved.IsTts);
        Assert.False(resolved.SupportsChat);
        Assert.False(resolved.SupportsTools);
        Assert.True(resolved.IsAdded);
    }

    [Fact]
    public void Models_dev_metadata_clears_non_overridden_stale_flags_but_keeps_overrides()
    {
        var model = new CloudModelSettings
        {
            Name = "kling_tts",
            SupportsChat = false,
            SupportsTools = false,
            IsVideo = true
        };
        ModelsDevEnricher.Apply(
            model,
            new ModelCatalogMetadata("kling_tts", IsVideo: false, IsTts: true, SupportsTools: false),
            overwrite: false);
        Assert.False(model.IsVideo);
        Assert.True(model.IsTts);

        var overridden = new CloudModelSettings
        {
            Name = "kling_tts",
            IsVideo = true,
            UserOverrideVideo = true
        };
        ModelsDevEnricher.Apply(
            overridden,
            new ModelCatalogMetadata("kling_tts", IsVideo: false, IsTts: true, SupportsTools: false),
            overwrite: false);
        Assert.True(overridden.IsVideo);
        Assert.True(overridden.IsTts);
    }

    [Fact]
    public void Video_tool_catalog_uses_generate_video_with_legacy_skill_alias()
    {
        var descriptor = BuiltinToolCatalog.Find(BuiltinToolCatalog.LocalVideo);
        Assert.NotNull(descriptor);
        Assert.Contains("generate_video", descriptor!.Functions);
        Assert.DoesNotContain("lemonade_generate_video", descriptor.Functions);

        var current = SkillToolResolver.Resolve("LemonadeVideo Gallery generate_video");
        Assert.Contains("LemonadeVideo", current.Modules);
        Assert.Contains("Gallery", current.Modules);
        Assert.Empty(current.UnknownTokens);

        var legacy = SkillToolResolver.Resolve("lemonade_generate_video");
        Assert.Contains("LemonadeVideo", legacy.Modules);
        Assert.Empty(legacy.UnknownTokens);
    }

    [Fact]
    public void Models_dev_video_metadata_marks_model_video_and_non_chat()
    {
        var model = new CloudModelSettings { Name = "wan3.0", SupportsChat = true, SupportsTools = true };
        ModelsDevEnricher.Apply(
            model,
            new ModelCatalogMetadata("wan3.0", IsVideo: true, SupportsTools: false),
            overwrite: true);
        Assert.True(model.IsVideo);
        Assert.False(model.SupportsChat);
        Assert.False(model.SupportsTools);
        Assert.False(model.IsChatEligible);
    }

    [Fact]
    public void Lemonade_profile_sync_preserves_cloud_video_slot()
    {
        var existing = new ModelProfile
        {
            Id = "lemonade",
            Name = "Lemonade",
            VideoModelId = "cloud/comet/wan3.0"
        };

        var synced = LemonadeWorkspaceSync.FillProfile(existing, Array.Empty<LemonadeModelSettings>());
        Assert.Equal("cloud/comet/wan3.0", synced.VideoModelId);
    }

    [Fact]
    public void Lemonade_profile_sync_still_fills_blank_video_slot_from_local_model()
    {
        var local = new LemonadeModelSettings
        {
            Name = "ltx-2-distilled",
            Label = "LTX 2",
            IsVideo = true,
            SupportsImageToVideo = true
        };
        var synced = LemonadeWorkspaceSync.FillProfile(new ModelProfile(), [local]);
        Assert.Equal("lemonade/ltx-2-distilled", synced.VideoModelId);
    }

    [Theory]
    [InlineData("https://api.cometapi.com/v1", "grok-imagine-video-1.5", CloudVideoApiRoute.CometGrok, "grok-imagine-video-1.5")]
    [InlineData("https://api.cometapi.com", "grok-imagine-video", CloudVideoApiRoute.CometGrok, "grok-imagine-video-1.5")]
    [InlineData("https://api.cometapi.com/v1", "cloud/comet/grok-imagine-video-1.5", CloudVideoApiRoute.CometGrok, "grok-imagine-video-1.5")]
    [InlineData("https://api.cometapi.com/v1", "kling_video", CloudVideoApiRoute.CometKlingModel, "kling-4.0")]
    [InlineData("https://api.cometapi.com/v1", "kling_omni_video", CloudVideoApiRoute.CometKlingOmni, "kling-3.0-omni")]
    [InlineData("https://api.cometapi.com/v1", "kling-3.0-turbo", CloudVideoApiRoute.CometKlingModel, "kling-3.0-turbo")]
    [InlineData("https://api.cometapi.com/v1", "kling-3.0-omni", CloudVideoApiRoute.CometKlingOmni, "kling-3.0-omni")]
    [InlineData("https://api.cometapi.com/v1", "wan3.0", CloudVideoApiRoute.OpenAi, "wan3.0")]
    [InlineData("https://api.cometapi.com/v1", "flux-3", CloudVideoApiRoute.OpenAi, "flux-3")]
    [InlineData("https://api.openai.com/v1", "grok-imagine-video-1.5", CloudVideoApiRoute.OpenAi, "grok-imagine-video-1.5")]
    public void Resolve_route_selects_grok_kling_and_openai_routes(
        string baseUrl,
        string model,
        CloudVideoApiRoute expectedRoute,
        string expectedModel)
    {
        var route = CloudVideoRoutes.ResolveRoute(baseUrl, model);
        Assert.Equal(expectedRoute, route.Route);
        Assert.Equal(expectedModel, route.Model);
        Assert.Null(route.Error);
    }

    [Fact]
    public void Resolve_route_reports_unsupported_kling_task_alias()
    {
        var route = CloudVideoRoutes.ResolveRoute("https://api.cometapi.com/v1", "kling_extend");
        Assert.Equal(CloudVideoApiRoute.Unsupported, route.Route);
        Assert.Contains("not a standard", route.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Grok_and_kling_route_urls_use_comet_paths()
    {
        const string root = "https://api.cometapi.com/v1";
        Assert.Equal("https://api.cometapi.com/grok/v1/videos/generations",
            CloudVideoRoutes.GrokGenerationsUrl(root));
        Assert.Equal("https://api.cometapi.com/grok/v1/videos/req%201",
            CloudVideoRoutes.GrokStatusUrl(root, "req 1"));
        Assert.Equal("https://api.cometapi.com/text-to-video/kling-4.0",
            CloudVideoRoutes.KlingTextToVideoUrl(root, "kling-4.0"));
        Assert.Equal("https://api.cometapi.com/image-to-video/kling-4.0",
            CloudVideoRoutes.KlingImageToVideoUrl(root, "kling-4.0"));
        Assert.Equal("https://api.cometapi.com/omni-video/kling-3.0-omni",
            CloudVideoRoutes.KlingOmniVideoUrl(root, "kling-3.0-omni"));
        Assert.Equal("https://api.cometapi.com/tasks?task_ids=task_1",
            CloudVideoRoutes.KlingTasksUrl(root, "task_1"));
        Assert.Equal("https://api.cometapi.com/kling/v1/videos/image2video/task_1",
            CloudVideoRoutes.KlingLegacyQueryUrl(root, "image2video", "task_1"));
    }

    [Fact]
    public void Grok_request_builds_json_with_duration_resolution_and_image_data_uri()
    {
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        using var imageDoc = JsonDocument.Parse(CloudVideoRoutes.BuildGrokRequestJson(
            "grok-imagine-video-1.5", "Animate this", 5, "1280x720", png, "image/png"));
        var root = imageDoc.RootElement;
        Assert.Equal("grok-imagine-video-1.5", root.GetProperty("model").GetString());
        Assert.Equal("Animate this", root.GetProperty("prompt").GetString());
        Assert.Equal(5, root.GetProperty("duration").GetInt32());
        Assert.Equal("720p", root.GetProperty("resolution").GetString());
        Assert.StartsWith("data:image/png;base64,",
            root.GetProperty("image").GetProperty("url").GetString());

        using var textDoc = JsonDocument.Parse(CloudVideoRoutes.BuildGrokRequestJson(
            "grok-imagine-video-1.5", "A calm scene", 30, "1920x1080"));
        var text = textDoc.RootElement;
        Assert.Equal(15, text.GetProperty("duration").GetInt32());
        Assert.Equal("1080p", text.GetProperty("resolution").GetString());
        Assert.False(text.TryGetProperty("image", out _));
    }

    [Fact]
    public void Grok_start_and_status_parsers_follow_request_id_and_video_url_shape()
    {
        var start = CloudVideoRoutes.ParseGrokStartResponse(
            """{ "request_id": "req_1" }""", "grok-imagine-video-1.5");
        Assert.True(start.Success);
        Assert.Equal("req_1", start.Id);
        Assert.Equal("grok-imagine-video-1.5", start.Model);

        var error = CloudVideoRoutes.ParseGrokStartResponse(
            """{ "error": { "message": "bad prompt" } }""", "grok-imagine-video-1.5");
        Assert.False(error.Success);
        Assert.Contains("bad prompt", error.Error, StringComparison.OrdinalIgnoreCase);

        var pending = CloudVideoRoutes.ParseGrokStatus(
            """{ "request_id": "req_1", "status": "pending", "progress": 35 }""", "fallback");
        Assert.Equal("req_1", pending.Id);
        Assert.Equal("queued", pending.Status);
        Assert.Equal(35, pending.Progress);
        Assert.False(pending.IsTerminal);

        var done = CloudVideoRoutes.ParseGrokStatus(
            """{ "status": "done", "progress": 100, "model": "grok-imagine-video-1.5", "video": { "url": "https://cdn.example.test/grok.mp4", "duration": 5 } }""",
            "fallback");
        Assert.Equal("completed", done.Status);
        Assert.Equal("https://cdn.example.test/grok.mp4", done.VideoUrl);
        Assert.Equal(5, done.Duration);
        Assert.Equal("grok-imagine-video-1.5", done.Model);

        var expired = CloudVideoRoutes.ParseGrokStatus(
            """{ "request_id": "req_1", "status": "expired" }""", "fallback");
        Assert.Equal("failed", expired.Status);
        Assert.Contains("expired", expired.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Kling_model_route_requests_use_prompt_contents_and_settings()
    {
        using var textDoc = JsonDocument.Parse(CloudVideoRoutes.BuildKlingModelRequestJson(
            "kling-4.0", "A paper boat", 5, "1280x720", imageToVideo: false));
        var text = textDoc.RootElement;
        Assert.Equal("A paper boat", text.GetProperty("prompt").GetString());
        Assert.Equal(5, text.GetProperty("settings").GetProperty("duration").GetInt32());
        Assert.Equal("720p", text.GetProperty("settings").GetProperty("resolution").GetString());
        Assert.False(text.TryGetProperty("contents", out _));

        var bytes = new byte[] { 1, 2, 3, 4 };
        using var imageDoc = JsonDocument.Parse(CloudVideoRoutes.BuildKlingModelRequestJson(
            "kling-2.6", "Animate this", 4, "640x360", imageToVideo: true, bytes));
        var image = imageDoc.RootElement;
        var contents = image.GetProperty("contents");
        Assert.Equal("prompt", contents[0].GetProperty("type").GetString());
        Assert.Equal("Animate this", contents[0].GetProperty("text").GetString());
        Assert.Equal("first_frame", contents[1].GetProperty("type").GetString());
        Assert.Equal(Convert.ToBase64String(bytes), contents[1].GetProperty("url").GetString());
        Assert.Equal(5, image.GetProperty("settings").GetProperty("duration").GetInt32());

        using var omniDoc = JsonDocument.Parse(CloudVideoRoutes.BuildKlingOmniRequestJson(
            "kling-3.0-omni", "Animate this", 5, "1280x720", bytes));
        var omni = omniDoc.RootElement.GetProperty("settings");
        Assert.False(omni.GetProperty("multi_shot").GetBoolean());
        Assert.Equal("off", omni.GetProperty("audio").GetString());
        Assert.Equal(5, omni.GetProperty("duration").GetInt32());
    }

    [Fact]
    public void Kling_start_and_task_parsers_handle_envelopes_outputs_and_errors()
    {
        var start = CloudVideoRoutes.ParseKlingStartResponse(
            """{ "code": 0, "message": "SUCCEED", "data": { "id": "task_1", "status": "submitted" } }""",
            "kling-4.0");
        Assert.True(start.Success);
        Assert.Equal("task_1", start.Id);
        Assert.Equal("queued", start.Status);
        Assert.Equal("kling-4.0", start.Model);

        var error = CloudVideoRoutes.ParseKlingStartResponse(
            """{ "code": 104, "message": "invalid api platform" }""", "kling-4.0");
        Assert.False(error.Success);
        Assert.Contains("invalid api platform", error.Error, StringComparison.OrdinalIgnoreCase);

        var processing = CloudVideoRoutes.ParseKlingTaskStatus(
            """{ "code": 0, "message": "SUCCEED", "data": [ { "id": "task_1", "status": "processing" } ] }""",
            "fallback", "kling-4.0");
        Assert.Equal("task_1", processing.Id);
        Assert.Equal("in_progress", processing.Status);

        var done = CloudVideoRoutes.ParseKlingTaskStatus(
            """{ "code": 0, "message": "SUCCEED", "data": [ { "id": "task_1", "status": "succeeded", "outputs": [ { "type": "video", "url": "https://cdn.example.test/kling.mp4", "duration": "5.041" } ] } ] }""",
            "fallback", "kling-4.0");
        Assert.Equal("completed", done.Status);
        Assert.Equal("https://cdn.example.test/kling.mp4", done.VideoUrl);
        Assert.Equal(5.041, done.Duration!.Value, 3);

        var failed = CloudVideoRoutes.ParseKlingTaskStatus(
            """{ "code": 0, "message": "SUCCEED", "data": [ { "id": "task_1", "status": "failed", "message": "content moderated" } ] }""",
            "fallback", "kling-4.0");
        Assert.Equal("failed", failed.Status);
        Assert.Contains("content moderated", failed.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Please make a video of a paper boat sailing")]
    [InlineData("generate a 5 second clip of neon rain")]
    [InlineData("Animate this image into a video")]
    public void Video_intent_detects_explicit_video_requests(string message)
    {
        Assert.True(ContextualRequestRouter.MessageSuggestsVideoTools(message));
    }

    [Fact]
    public void Video_intent_stays_off_video_playback_questions()
    {
        Assert.False(ContextualRequestRouter.MessageSuggestsVideoTools("Why does this video player lag?"));
    }
}
