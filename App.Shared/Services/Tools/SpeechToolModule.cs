using System.ComponentModel;
using App.Core.Speech;
using App.Core.Tools;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace App.Shared.Services.Tools;

/// <summary>
/// Provider-neutral <c>text_to_speech</c> tool. Uses the active model profile's
/// Text-to-speech provider/model and Voice (Lemonade or cloud), attaches the clip
/// to chat as a download/play artifact, and lists it in virtual Creations → Audio
/// while the chat exists (Save to album materializes a durable copy).
/// </summary>
public sealed class SpeechToolModule : IToolModule
{
    private readonly ISpeechSynthesisService _speech;
    private readonly IConversationMediaBuffer _media;
    private readonly IToolConversationContext _convoCtx;
    private readonly IToolExecutionTrace _trace;
    private readonly IServiceProvider _services;
    private readonly IServiceScopeFactory _scopeFactory;

    public SpeechToolModule(
        ISpeechSynthesisService speech,
        IConversationMediaBuffer media,
        IToolConversationContext convoCtx,
        IToolExecutionTrace trace,
        IServiceProvider services,
        IServiceScopeFactory scopeFactory)
    {
        _speech = speech;
        _media = media;
        _convoCtx = convoCtx;
        _trace = trace;
        _services = services;
        _scopeFactory = scopeFactory;
    }

    public string ModuleName => "Speech";

    public bool IsAvailable => _speech.IsTtsAvailable;

    public IReadOnlyList<AITool> GetTools()
    {
        if (!IsAvailable)
            return Array.Empty<AITool>();

        return
        [
            AIFunctionFactory.Create(TextToSpeechAsync,
                new AIFunctionFactoryOptions
                {
                    Name = "text_to_speech",
                    Description =
                        "Generate a spoken voiceover or narration audio clip from text using the voice selected " +
                        "in the active model profile. The clip is shown in chat with a player and download button " +
                        "and listed under Creations → Audio while this chat exists. Use for voiceovers, narration, or text-to-speech; " +
                        "not for songs or sound effects. Reports the real file name and saved status " +
                        "(never re-output audio data); report that exact file name when describing the saved file."
                })
        ];
    }

    [Description("Generate a voiceover/narration audio clip using the active profile's selected voice.")]
    private async Task<string> TextToSpeechAsync(
        [Description("The narration text to speak.")] string text,
        [Description("Optional speaking speed from 0.5 to 2.0 (default 1.0).")] double? speed = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "I need text to turn into a voiceover.";
        if (text.Trim().Length > SpeechSynthesisLimits.MaxCharacters)
        {
            return $"That narration is too long for one clip (limit about {SpeechSynthesisLimits.MaxCharacters} characters). " +
                   "Split it into shorter clips; each clip will keep the same voice from the active profile.";
        }

        var selection = _speech.ResolveSelection();
        if (selection is null)
        {
            return "No text-to-speech model is available for the active profile. Pick a Text-to-speech provider " +
                   "under Model profiles (or Lemonade TTS under Local AI), then try again.";
        }

        var requestedSpeed = speed is > 0 ? speed.Value : 1.0;
        requestedSpeed = Math.Clamp(requestedSpeed, 0.5, 2.0);
        var input = text.Trim();

        _trace.Record(
            $"🗣️ text_to_speech({selection.Label}, speed={requestedSpeed:0.##}, chars={input.Length})");

        SpeechSynthesisResult result;
        try
        {
            result = await _speech.SynthesizeAsync(new SpeechSynthesisRequest(
                Input: input,
                Selection: selection,
                Speed: requestedSpeed,
                ResponseFormat: "wav"), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _trace.Record("   ⏹ Text-to-speech cancelled");
            return "Text-to-speech was cancelled.";
        }
        catch (Exception ex)
        {
            _trace.Record("   ❌ " + ex.Message);
            return "Text-to-speech failed: " + ex.Message;
        }

        if (!result.Success || result.AudioBytes is not { Length: > 0 })
        {
            var error = result.Error ?? "unknown error";
            _trace.Record("   ❌ " + error);
            return "Text-to-speech failed: " + error;
        }

        var contentType = AudioFileFormats.NormalizeContentType(result.ContentType, "wav");
        var fileName = AudioFileFormats.BuildVoiceoverFileName(
            result.Voice ?? selection.Voice,
            result.Model ?? selection.Model,
            contentType,
            DateTime.UtcNow);

        var delivery = await GeneratedAudioPublisher.PublishAsync(
            _services,
            _scopeFactory,
            _media,
            _trace,
            _convoCtx.ConversationId ?? "_default",
            result.AudioBytes,
            contentType,
            fileName,
            "text_to_speech",
            $"{selection.Provider}:{result.Model ?? selection.Model}",
            input,
            "speech",
            ct);

        return AudioFileFormats.BuildVoiceoverResultText(selection.Label, fileName, delivery.SavedNote);
    }
}
