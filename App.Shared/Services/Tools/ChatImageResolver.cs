using App.Core.Tools;

namespace App.Shared.Services.Tools;

/// <summary>
/// Resolves the source image for chat image-edit/3D/video tools. Models never see image
/// bytes, so tools resolve a prior generation_id or the latest chat image (uploads included)
/// from the conversation media buffer instead of requiring base64 in tool arguments.
/// </summary>
public static class ChatImageResolver
{
    public sealed record Result(string? Base64, string? SourceNote, string? Error);

    public static Result Resolve(
        IConversationMediaBuffer media,
        string? conversationId,
        string? imageBase64,
        string? generationId)
    {
        var convoId = string.IsNullOrWhiteSpace(conversationId) ? "_default" : conversationId.Trim();

        if (!string.IsNullOrWhiteSpace(imageBase64))
        {
            var b64 = imageBase64.Trim();
            var comma = b64.IndexOf(',');
            if (b64.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma > 0)
                b64 = b64[(comma + 1)..];
            return new Result(b64, "source=explicit base64", null);
        }

        if (!string.IsNullOrWhiteSpace(generationId))
        {
            if (media.TryGetImage(convoId, generationId, out var byId) && byId is not null
                && !string.IsNullOrWhiteSpace(byId.Base64))
            {
                return new Result(
                    byId.Base64,
                    $"source=chat_image:{byId.GenerationId} ({byId.Name ?? "image"})",
                    null);
            }

            // Chat history can name an image from an earlier session; use the newest one.
            if (media.TryGetLatestImage(convoId, out var latest) && latest is not null
                && !string.IsNullOrWhiteSpace(latest.Base64))
            {
                return new Result(
                    latest.Base64,
                    $"⚠️ generation_id={generationId} not in this session; using latest {latest.GenerationId} ({latest.Name ?? "image"})",
                    null);
            }

            return new Result(
                null,
                null,
                $"No image with generation_id={generationId} was found in this chat. " +
                "Attach an image or generate one first, then try again.");
        }

        if (media.TryGetLatestImage(convoId, out var source) && source is not null
            && !string.IsNullOrWhiteSpace(source.Base64))
        {
            return new Result(
                source.Base64,
                $"source=latest chat image:{source.GenerationId} ({source.Name ?? "image"})",
                null);
        }

        return new Result(
            null,
            null,
            "No image is available in this chat. Attach or generate an image first, " +
            "or pass image_base64 if you already have the raw image.");
    }
}
