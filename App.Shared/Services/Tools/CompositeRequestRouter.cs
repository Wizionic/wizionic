using App.Core.Storage;
using App.Core.Tools;

namespace App.Shared.Services.Tools;

/// <summary>
/// Settings-driven router: Rules, AI, or Hybrid (rules first; AI when rules are weak).
/// Registered as the app-wide <see cref="IRequestRouter"/>.
/// </summary>
public sealed class CompositeRequestRouter : IRequestRouter
{
    private readonly ContextualRequestRouter _rules;
    private readonly AiRequestRouter _ai;
    private readonly IKeyStore _keyStore;
    private readonly BuiltinToolGate _gate;

    public CompositeRequestRouter(
        ContextualRequestRouter rules,
        AiRequestRouter ai,
        IKeyStore keyStore,
        BuiltinToolGate gate)
    {
        _rules = rules ?? throw new ArgumentNullException(nameof(rules));
        _ai = ai ?? throw new ArgumentNullException(nameof(ai));
        _keyStore = keyStore ?? throw new ArgumentNullException(nameof(keyStore));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
    }

    public async Task<RequestRoute> ClassifyRequestAsync(
        string message,
        IReadOnlyList<IToolModule> activeModules,
        string? conversationId = null,
        IReadOnlyList<string>? recentTurns = null,
        ToolExposureTier tier = ToolExposureTier.Tight,
        CancellationToken ct = default)
    {
        var mode = _keyStore.ToolRoutingMode;
        var routingModelId = ModelProfileId.ResolveRoutingModelIdOrDefault(_keyStore);
        var hasModel = !string.IsNullOrWhiteSpace(routingModelId);

        // No model configured → always rules (the default resolver normally supplies
        // wizionic/router, but keep this guard if that changes).
        if (mode is ToolRoutingMode.Ai or ToolRoutingMode.Hybrid && !hasModel)
            mode = ToolRoutingMode.Rules;

        // Rules-only: session stickiness helps "make it brighter" without the wake word.
        // AI/Hybrid: no sticky HA session — re-classify every turn so weather after lights works.
        // Roomy: there is no router to recover a follow-up, so keep rules stickiness.
        // Picking the AI mode explicitly on a Roomy model double-asks for the router,
        // which is also the A/B switch for measuring whether it still earns its round trip.
        var rulesOnly = tier == ToolExposureTier.Roomy && mode != ToolRoutingMode.Ai;
        var useStickiness = mode == ToolRoutingMode.Rules || rulesOnly;
        var rulesRoute = _rules.ClassifyRules(
            message, activeModules, conversationId, useSessionStickiness: useStickiness);

        // Explicit skill invoke (/name, /skill name, run skill …) always wins over AI router.
        if (!string.IsNullOrWhiteSpace(rulesRoute.SkillId))
            return rulesRoute with { Source = mode == ToolRoutingMode.Rules ? "Rules" : $"{mode}→Skill" };

        // Wake word, device command, or open browser panel. These rules routes are
        // deterministic, and Home Assistant / the browser are deliberately not loadable
        // through load_tools, so the router must never discard them. Without this guard,
        // "Hey bro, turn on the kitchen light" fell to pure chat in AI mode.
        if (rulesRoute.TargetModule is "HomeAssistant" or "BrowserAgent")
            return rulesRoute with
            {
                Source = tier == ToolExposureTier.Roomy
                    ? "Roomy→Rules (device)"
                    : mode == ToolRoutingMode.Rules ? "Rules" : $"{mode}→Rules (device)"
            };

        // Roomy with any mode except explicit AI: the router is skipped entirely. A large
        // context window can afford the pinned set and on-demand loading recovers the rest.
        if (rulesOnly)
            return rulesRoute with { Source = "Roomy→Rules" };

        // 3D reconstruction is deterministic; do not let an AI router turn it into image generation.
        if (ContextualRequestRouter.MessageSuggests3DTools(message))
            return rulesRoute with { Source = mode == ToolRoutingMode.Rules ? "Rules" : $"{mode}→Rules (3D)" };

        // Audio generation is deterministic; keep it out of HA playback / image routing.
        if (ContextualRequestRouter.MessageSuggestsAudioTools(message))
            return rulesRoute with { Source = mode == ToolRoutingMode.Rules ? "Rules" : $"{mode}→Rules (audio)" };

        // Video generation is deterministic; keep it out of playback and image routing.
        if (ContextualRequestRouter.MessageSuggestsVideoTools(message))
            return rulesRoute with { Source = mode == ToolRoutingMode.Rules ? "Rules" : $"{mode}→Rules (video)" };

        // Spoken voiceover/narration is deterministic; keep it out of music/SFX routing.
        if (ContextualRequestRouter.MessageSuggestsSpeechTools(message))
            return rulesRoute with { Source = mode == ToolRoutingMode.Rules ? "Rules" : $"{mode}→Rules (speech)" };

        // Clear Home Assistant action with HA turned off: no router call can add a tool.
        if (!rulesRoute.HasTools
            && !_gate.IsModuleEnabled("HomeAssistant")
            && ContextualRequestRouter.MessageLooksLikeHomeAssistantCommand(message))
            return rulesRoute with { Source = "Rules (Home Assistant disabled)" };

        // Everything the user could enable is off: chat with no tool overhead at all.
        if (!activeModules.Any(m => m.IsAvailable && _gate.IsModuleEnabled(m.ModuleName)))
            return RequestRoute.PureChat("no built-in tools enabled", "Rules");

        if (mode == ToolRoutingMode.Rules)
            return rulesRoute;

        if (mode == ToolRoutingMode.Ai)
            return await _ai.ClassifyAsync(message, activeModules, conversationId, "AI", recentTurns, ct);

        // Hybrid: when only predictable tools are enabled, a router-model call cannot
        // add useful discrimination — keep the zero-cost rules result.
        if (!_gate.HasContextualToolsEnabled(activeModules
                .Where(m => m.IsAvailable && _gate.IsModuleEnabled(m.ModuleName))
                .Select(m => m.ModuleName)))
            return rulesRoute with { Source = "Hybrid→Rules (predictable tools)" };

        // Hybrid: wake-word HA / browser panel / clear Lemonade stay on rules (TTFT).
        // PureChat, Gallery-only, Native-only, or smart-home without wake word → AI.
        if (IsStrongRulesRoute(rulesRoute))
            return rulesRoute with { Source = "Hybrid→Rules" };

        return await _ai.ClassifyAsync(message, activeModules, conversationId, "Hybrid", recentTurns, ct);
    }

    /// <summary>
    /// Strong enough that Hybrid should not pay for an AI call.
    /// Wake-word HA is strong; PureChat is not (AI / heuristic may open HA without wake word).
    /// </summary>
    internal static bool IsStrongRulesRoute(RequestRoute route)
    {
        // Explicit skill slash / run skill …
        if (!string.IsNullOrWhiteSpace(route.SkillId))
            return true;

        // A 3D request must not be re-routed into image generation when no 3D model is installed.
        if (route.Reason?.StartsWith("3d intent", StringComparison.OrdinalIgnoreCase) == true)
            return true;

        // Same for audio: do not let the AI router reinterpret it as HA playback.
        if (route.Reason?.StartsWith("audio intent", StringComparison.OrdinalIgnoreCase) == true)
            return true;

        // And video: keep it off playback/image routing.
        if (route.Reason?.StartsWith("video intent", StringComparison.OrdinalIgnoreCase) == true)
            return true;

        // Speech/voiceover: keep it off music/SFX and generic chat.
        if (route.Reason?.StartsWith("speech intent", StringComparison.OrdinalIgnoreCase) == true)
            return true;

        // Wake word or browser panel (not sticky session — stickiness disabled for Hybrid).
        if (route.TargetModule is "HomeAssistant" or "BrowserAgent")
            return true;

        var mods = route.Modules;
        if (mods.Count == 0)
            return false; // PureChat → try AI (incl. smart-home without wake word)

        if (mods.Any(m =>
                m.Equals("Cloud", StringComparison.OrdinalIgnoreCase) ||
                m.Equals("Lemonade", StringComparison.OrdinalIgnoreCase) ||
                m.Equals("Lemonade3D", StringComparison.OrdinalIgnoreCase) ||
                m.Equals("LemonadeAudio", StringComparison.OrdinalIgnoreCase) ||
                m.Equals("LemonadeVideo", StringComparison.OrdinalIgnoreCase)))
            return true; // clear image, 3D, audio, or video path

        // Gallery-only or Native-only can miss multi-intent → AI
        return false;
    }
}
