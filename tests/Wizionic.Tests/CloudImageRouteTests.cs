using System.Text.Json;
using App.Shared.Services.Cloud;

namespace Wizionic.Tests;

public class CloudImageRouteTests
{
    [Theory]
    [InlineData("https://api.cometapi.com/v1", "flux-3.1-image", CloudImageApiRoute.CometFlux)]
    [InlineData("https://api.cometapi.com", "flux-3.1-image", CloudImageApiRoute.CometFlux)]
    [InlineData("https://api.cometapi.com/v1", "cloud/comet/flux-3.1-image", CloudImageApiRoute.CometFlux)]
    [InlineData("https://api.cometapi.com/v1", "flux-3-image", CloudImageApiRoute.CometFlux)]
    [InlineData("https://api.cometapi.com/v1", "gemini-nano-banana-3", CloudImageApiRoute.CometGemini)]
    [InlineData("https://api.cometapi.com/v1", "gemini-3.1-flash-image-preview", CloudImageApiRoute.CometGemini)]
    [InlineData("https://api.cometapi.com/v1", "gpt-image-2", CloudImageApiRoute.OpenAi)]
    [InlineData("https://api.cometapi.com/v1", "qwen-image-edit", CloudImageApiRoute.OpenAi)]
    [InlineData("https://api.openai.com/v1", "flux-3.1-image", CloudImageApiRoute.OpenAi)]
    [InlineData("https://api.x.ai/v1", "grok-imagine-image", CloudImageApiRoute.OpenAi)]
    public void Resolve_selects_the_provider_route(string baseUrl, string model, CloudImageApiRoute expected)
    {
        Assert.Equal(expected, CloudImageRoutes.Resolve(baseUrl, model));
    }

    [Fact]
    public void Origin_strips_the_openai_v1_suffix()
    {
        Assert.Equal("https://api.cometapi.com", CloudImageRoutes.Origin("https://api.cometapi.com/v1"));
        Assert.Equal("https://api.cometapi.com", CloudImageRoutes.Origin("api.cometapi.com"));
    }

    [Fact]
    public void Gemini_generation_request_has_text_only()
    {
        using var doc = JsonDocument.Parse(CloudImageRoutes.BuildGeminiRequestJson("A glass teapot"));
        var parts = doc.RootElement.GetProperty("contents")[0].GetProperty("parts");
        Assert.Equal(1, parts.GetArrayLength());
        Assert.Equal("A glass teapot", parts[0].GetProperty("text").GetString());
        Assert.Equal("IMAGE",
            doc.RootElement.GetProperty("generationConfig").GetProperty("responseModalities")[1].GetString());
    }

    [Fact]
    public void Gemini_edit_request_includes_inline_image()
    {
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        using var doc = JsonDocument.Parse(
            CloudImageRoutes.BuildGeminiRequestJson("Add a hat", png, "image/png"));
        var parts = doc.RootElement.GetProperty("contents")[0].GetProperty("parts");
        Assert.Equal(2, parts.GetArrayLength());
        var inline = parts[1].GetProperty("inline_data");
        Assert.Equal("image/png", inline.GetProperty("mime_type").GetString());
        Assert.Equal(Convert.ToBase64String(png), inline.GetProperty("data").GetString());
    }

    [Fact]
    public void Gemini_response_skips_thought_images_and_takes_the_last_final_image()
    {
        const string json = """
            {
              "candidates": [{
                "content": {
                  "role": "model",
                  "parts": [
                    { "thought": true, "inlineData": { "mimeType": "image/png", "data": "THOUGHT" } },
                    { "text": "Here is the edit." },
                    { "inlineData": { "mimeType": "image/png", "data": "FIRST" } },
                    { "inlineData": { "mimeType": "image/png", "data": "FINAL" } }
                  ]
                }
              }]
            }
            """;
        Assert.True(CloudImageRoutes.TryParseGeminiImage(json, out var base64, out var error));
        Assert.Null(error);
        Assert.Equal("FINAL", base64);
    }

    [Fact]
    public void Gemini_parser_accepts_snake_case_parts()
    {
        const string json = """
            { "candidates": [{ "content": { "parts": [
              { "inline_data": { "mime_type": "image/jpeg", "data": "SNAKE" } }
            ] } }] }
            """;
        Assert.True(CloudImageRoutes.TryParseGeminiImage(json, out var base64, out _));
        Assert.Equal("SNAKE", base64);
    }

    [Fact]
    public void Gemini_parser_reports_missing_images()
    {
        const string json = """
            { "candidates": [{ "content": { "parts": [{ "text": "No image" }] } }] }
            """;
        Assert.False(CloudImageRoutes.TryParseGeminiImage(json, out var base64, out var error));
        Assert.Null(base64);
        Assert.Contains("no image", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Flux_request_submits_async_and_includes_images_only_for_edits()
    {
        using var gen = JsonDocument.Parse(CloudImageRoutes.BuildFluxRequestJson("A castle"));
        Assert.True(gen.RootElement.GetProperty("async").GetBoolean());
        Assert.Equal("png", gen.RootElement.GetProperty("output_format").GetString());
        Assert.False(gen.RootElement.TryGetProperty("images", out _));

        var bytes = new byte[] { 1, 2, 3 };
        using var edit = JsonDocument.Parse(CloudImageRoutes.BuildFluxRequestJson("Make it night", bytes));
        Assert.Equal(Convert.ToBase64String(bytes), edit.RootElement.GetProperty("images")[0].GetString());
    }

    [Fact]
    public void Flux_task_id_is_recovered_from_a_sync_timeout_error_body()
    {
        const string body = "flux sync timed out after 200 polis (~200s): task=f7eefc2a-5bdb-442a-8ef2-4d6145200900";
        Assert.Equal("f7eefc2a-5bdb-442a-8ef2-4d6145200900", CloudImageRoutes.TryExtractFluxTaskId(body));
        Assert.Null(CloudImageRoutes.TryExtractFluxTaskId("{\"error\":{\"message\":\"bad key\"}}"));
        Assert.Null(CloudImageRoutes.TryExtractFluxTaskId(""));
    }

    [Fact]
    public void Flux_parser_reads_ready_pending_and_error_responses()
    {
        var ready = CloudImageRoutes.ParseFluxResult("""
            { "id": "task-1", "status": "Ready", "result": { "sample": "https://cdn.example.com/x.png" } }
            """);
        Assert.True(ready.Ready);
        Assert.Equal("https://cdn.example.com/x.png", ready.ImageUrl);
        Assert.Null(ready.Error);

        var pending = CloudImageRoutes.ParseFluxResult("""
            { "id": "task-2", "status": "Pending", "result": {} }
            """);
        Assert.False(pending.Ready);
        Assert.Equal("task-2", pending.TaskId);
        Assert.Null(pending.Error);

        var failed = CloudImageRoutes.ParseFluxResult("""
            { "id": "task-3", "status": "Request Moderated", "details": "safety" }
            """);
        Assert.False(failed.Ready);
        Assert.Contains("Request Moderated", failed.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("safety", failed.Error, StringComparison.OrdinalIgnoreCase);

        var providerError = CloudImageRoutes.ParseFluxResult("""
            { "error": { "message": "Invalid model" } }
            """);
        Assert.False(providerError.Ready);
        Assert.Contains("Invalid model", providerError.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Image_mime_detection_handles_common_formats()
    {
        Assert.Equal("image/jpeg", CloudImageRoutes.DetectImageMime(new byte[] { 0xFF, 0xD8, 0xFF }));
        Assert.Equal("image/png", CloudImageRoutes.DetectImageMime(new byte[] { 0x89, 0x50, 0x4E, 0x47 }));
        Assert.Equal("image/webp", CloudImageRoutes.DetectImageMime(
            new byte[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F', 0, 0, 0, 0, (byte)'W', (byte)'E', (byte)'B', (byte)'P' }));
        Assert.Equal("image/gif", CloudImageRoutes.DetectImageMime(new byte[] { 1, 2 }, "image/gif"));
    }
}
