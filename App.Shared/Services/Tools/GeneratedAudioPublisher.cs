using App.Core.Speech;
using App.Core.Tools;
using Microsoft.Extensions.DependencyInjection;

namespace App.Shared.Services.Tools;

/// <summary>
/// Shared delivery for generated audio: buffer the clip as a chat artifact so
/// ChatCompletionService attaches it and the virtual Audio view can list it.
/// </summary>
internal static class GeneratedAudioPublisher
{
    public static Task<GeneratedAudioDelivery> PublishAsync(
        IServiceProvider services,
        IServiceScopeFactory scopeFactory,
        IConversationMediaBuffer media,
        IToolExecutionTrace trace,
        string conversationId,
        byte[] audioBytes,
        string contentType,
        string fileName,
        string toolName,
        string? model,
        string? prompt,
        string? kind,
        CancellationToken ct = default)
    {
        const string savedNote = "Available in this chat and under Creations → Audio until this chat is deleted.";
        var artifactId = media.AddArtifact(
            conversationId,
            Convert.ToBase64String(audioBytes),
            contentType,
            fileName,
            toolName);

        trace.Record($"   ✅ Audio ready → artifact_id={artifactId}. {savedNote}");
        return Task.FromResult(new GeneratedAudioDelivery(
            artifactId,
            false,
            savedNote));
    }
}

internal sealed record GeneratedAudioDelivery(
    string ArtifactId,
    bool SavedToCreations,
    string SavedNote);
