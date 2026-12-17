using App.Core.Speech;
using App.Core.Tools;
using Microsoft.Extensions.DependencyInjection;

namespace App.Shared.Services.Tools;

/// <summary>
/// Shared delivery for generated audio: save into Creations → Audio, then buffer
/// the clip as a chat artifact so ChatCompletionService attaches it to the turn.
/// </summary>
internal static class GeneratedAudioPublisher
{
    public static async Task<GeneratedAudioDelivery> PublishAsync(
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
        string savedNote;
        string? galleryAlbumId = null;
        string? galleryImageId = null;

        try
        {
            // WASM uses the app scope so the Gallery sync bridge is the live instance.
            // MAUI's tool modules are singletons, so resolve the scoped Gallery store in its own scope.
            using var scope = AppEnvironment.IsMaui
                ? scopeFactory.CreateScope()
                : null;
            var provider = scope?.ServiceProvider ?? services;
            var store = provider.GetRequiredService<IGeneratedAudioStore>();
            var saved = await store.SaveAsync(new GeneratedAudioSaveRequest(
                AudioBytes: audioBytes,
                FileName: fileName,
                ContentType: contentType,
                Model: model,
                Prompt: prompt,
                Kind: kind), ct);

            if (saved.Success)
            {
                galleryAlbumId = saved.AlbumId;
                galleryImageId = saved.ImageId;
            }

            savedNote = saved.Success
                ? "Saved to Creations → Audio."
                : "Could not save to Creations: " + (saved.Error ?? "unknown error") + ".";
        }
        catch (Exception ex)
        {
            savedNote = "Could not save to Creations: " + ex.Message + ".";
        }

        var artifactId = media.AddArtifact(
            conversationId,
            Convert.ToBase64String(audioBytes),
            contentType,
            fileName,
            toolName,
            galleryAlbumId,
            galleryImageId);

        trace.Record($"   ✅ Audio ready → artifact_id={artifactId}. {savedNote}");
        return new GeneratedAudioDelivery(
            artifactId,
            galleryAlbumId is not null && galleryImageId is not null,
            savedNote);
    }
}

internal sealed record GeneratedAudioDelivery(
    string ArtifactId,
    bool SavedToCreations,
    string SavedNote);
