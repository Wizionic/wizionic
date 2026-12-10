using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using App.Core.Storage;
using App.Core.Tools;
using App.Shared.Services.Help;
using Microsoft.Extensions.AI;
using AiChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace App.Shared.Services.Tools;

/// <summary>
/// Classifies which tool modules to attach using a small/fast chat model (no tools on the router call).
/// Falls back to rules / smart-home heuristics on timeout, empty reply, or unparseable output.
/// </summary>
public sealed class AiRequestRouter
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(20);
    /// <summary>With thinking off, a short JSON object is enough.</summary>
    private const int MaxOutputTokens = 256;

    private static readonly HashSet<string> KnownModules = new(StringComparer.OrdinalIgnoreCase)
    {
        "Native", "Cloud", "Lemonade", "Lemonade3D", "LemonadeAudio", "LemonadeVideo", "Gallery", "Calendar", "Notes", "Pdf", "HomeAssistant", "BrowserAgent", "Skills"
    };

    private readonly ChatModelCatalogService _catalog;
    private readonly IKeyStore _keyStore;
    private readonly ContextualRequestRouter _rules;
    private readonly HelpEmbeddingClient _localComplete;
    private readonly BuiltinToolGate _gate;
    private readonly IRoutingSessionStore _sessions;

    public AiRequestRouter(
        ChatModelCatalogService catalog,
        IKeyStore keyStore,
        ContextualRequestRouter rules,
        HelpEmbeddingClient localComplete,
        BuiltinToolGate gate,
        IRoutingSessionStore sessions)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _keyStore = keyStore ?? throw new ArgumentNullException(nameof(keyStore));
        _rules = rules ?? throw new ArgumentNullException(nameof(rules));
        _localComplete = localComplete ?? throw new ArgumentNullException(nameof(localComplete));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
    }

    public async Task<RequestRoute> ClassifyAsync(
        string message,
        IReadOnlyList<IToolModule> activeModules,
        string? conversationId,
        string sourceLabel,
        IReadOnlyList<string>? recentTurns = null,
        CancellationToken ct = default)
    {
        // No HA session stickiness on the AI path — sticky sessions steal weather/etc. after a light command.
        var fallback = _rules.ClassifyRules(
            message, activeModules, conversationId, useSessionStickiness: false);

        var modelId = ModelProfileId.ResolveRoutingModelIdOrDefault(_keyStore);
        if (string.IsNullOrEmpty(modelId))
            return Relabel(fallback, sourceLabel + "→Rules", "no routing model");

        var availableModels = _catalog.GetAvailableModels();
        if (string.Equals(modelId, WizionicRouterModel.HostedModelId, StringComparison.OrdinalIgnoreCase) &&
            !availableModels.Any(m => string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase)))
        {
            return Relabel(
                fallback,
                sourceLabel + "→Rules",
                "hosted routing model unavailable: " + modelId);
        }

        var available = activeModules
            .Where(m => m.IsAvailable && _gate.IsModuleEnabled(m.ModuleName))
            .Select(m => m.ModuleName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (available.Count == 0)
            return RequestRoute.PureChat("no modules available", sourceLabel + "→Rules");

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(DefaultTimeout);

            var session = _sessions.Get(conversationId);
            var prompt = BuildPrompt(message, available, session, recentTurns);
            var systemPrompt = BuildSystemPrompt(available, _gate, session);
            string text;
            if (_localComplete.SupportsDirectChat(modelId))
            {
                // Raw Lemonade/Ollama HTTP with enable_thinking=false. ME.AI leaves
                // ChatResponse.Text empty on Qwen thinking models (0.8B/4B).
                text = await _localComplete.CompleteRouterAsync(
                    modelId, systemPrompt, prompt, timeoutCts.Token);
            }
            else
            {
                var client = _catalog.GetChatClientForModel(modelId);
                var history = new List<AiChatMessage>
                {
                    new(ChatRole.System, systemPrompt),
                    new(ChatRole.User, prompt)
                };
                var options = new ChatOptions
                {
                    MaxOutputTokens = MaxOutputTokens,
                    Temperature = 0,
                    ResponseFormat = ChatResponseFormat.Json
                };
                options.AdditionalProperties ??= new();
                options.AdditionalProperties["enable_thinking"] = false;
                options.AdditionalProperties["chat_template_kwargs"] =
                    new Dictionary<string, object?> { ["enable_thinking"] = false };

                var response = await client.GetResponseAsync(history, options, timeoutCts.Token);
                text = ExtractText(response);
            }

            var parsed = TryParseRoute(text, available, sourceLabel, message);
            if (parsed != null)
            {
                var merged = MergeHardConstraints(parsed, fallback, available, sourceLabel, message);
                return DropImplausibleHomeAssistant(merged, message);
            }

            // AI empty / non-JSON: prefer rules if strong; else smart-home heuristic without wake word.
            var soft = TrySoftHomeAssistant(message, available, sourceLabel);
            if (soft != null && !fallback.HasTools)
                return soft;

            if (fallback.HasTools || fallback.TargetModule != null)
                return Relabel(
                    fallback,
                    sourceLabel + "→Rules",
                    string.IsNullOrWhiteSpace(text)
                        ? "AI empty reply; used rules"
                        : "AI reply not JSON: " + Truncate(text, 200) + "; used rules");

            if (soft != null)
                return soft;

            return Relabel(
                fallback,
                sourceLabel + "→Rules",
                string.IsNullOrWhiteSpace(text)
                    ? "AI empty reply"
                    : "AI reply not JSON: " + Truncate(text, 200));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            var soft = TrySoftHomeAssistant(message, available, sourceLabel);
            if (soft != null && !fallback.HasTools)
                return soft;
            return Relabel(fallback, sourceLabel + "→Rules", "AI timeout");
        }
        catch (Exception ex)
        {
            var soft = TrySoftHomeAssistant(message, available, sourceLabel);
            if (soft != null && !fallback.HasTools)
                return soft;
            return Relabel(fallback, sourceLabel + "→Rules", "AI error: " + Truncate(ex.Message, 50));
        }
    }

    private static RequestRoute Relabel(RequestRoute route, string source, string note)
    {
        var reason = string.IsNullOrWhiteSpace(route.Reason)
            ? note
            : route.Reason + " · " + note;
        return route with { Source = source, Reason = reason };
    }

    /// <summary>
    /// When AI fails to return JSON, still route obvious smart-home requests without requiring a wake word.
    /// (Wake word remains the rules-only gate.)
    /// </summary>
    private static RequestRoute? TrySoftHomeAssistant(
        string message,
        IReadOnlyList<string> available,
        string sourceLabel)
    {
        if (!available.Contains("HomeAssistant", StringComparer.OrdinalIgnoreCase))
            return null;
        if (!ContextualRequestRouter.MessageSuggestsHomeAssistant(message))
            return null;

        var modules = new List<string> { "HomeAssistant" };
        if (ContextualRequestRouter.MessageSuggestsUtilityTools(message)
            && available.Contains("Native", StringComparer.OrdinalIgnoreCase))
            modules.Add("Native");

        return RequestRoute.WithModules(
            modules,
            "smart-home intent (AI fallback heuristic)",
            targetModule: "HomeAssistant",
            includeMcp: ContextualRequestRouter.MessageSuggestsConnectorTools(message),
            source: sourceLabel + "→HA-heuristic");
    }

    /// <summary>
    /// Keep the AI classification, but never drop a clear rule-detected tool intent
    /// (Notes, Pdf, Calendar, Gallery, Native, wake-word HA / open browser). The small
    /// router sometimes labels a multi-intent message as PureChat; the rules signal rescues it.
    /// </summary>
    private static RequestRoute MergeHardConstraints(
        RequestRoute ai,
        RequestRoute rules,
        IReadOnlyList<string> available,
        string sourceLabel,
        string message)
    {
        var modules = new List<string>(ai.Modules);
        foreach (var m in rules.Modules)
        {
            if (available.Contains(m, StringComparer.OrdinalIgnoreCase)
                && !modules.Contains(m, StringComparer.OrdinalIgnoreCase))
                modules.Add(m);
        }

        var target = ai.TargetModule ?? rules.TargetModule;
        if (target != null
            && available.Contains(target, StringComparer.OrdinalIgnoreCase)
            && !modules.Contains(target, StringComparer.OrdinalIgnoreCase))
            modules.Insert(0, target);

        if (modules.Count == 0)
            return ai; // both PureChat

        var reason = ai.Reason ?? rules.Reason ?? "AI classification";
        if (ai.Modules.Count == 0 && rules.Modules.Count > 0)
            reason = (string.IsNullOrWhiteSpace(reason) ? "" : reason + " · ") + "kept rules tool intent";

        return RequestRoute.WithModules(
            modules,
            reason,
            targetModule: target,
            includeMcp: ai.IncludeMcp
                || rules.IncludeMcp
                || ContextualRequestRouter.MessageSuggestsConnectorTools(message),
            source: sourceLabel + "→AI");
    }

    /// <summary>
    /// A small routing model often names Home Assistant for ordinary questions.
    /// Keep that module only for a wake word or a real device command.
    /// </summary>
    private RequestRoute DropImplausibleHomeAssistant(RequestRoute route, string message)
    {
        var hasHa = string.Equals(route.TargetModule, "HomeAssistant", StringComparison.OrdinalIgnoreCase)
            || route.Modules.Any(m => m.Equals("HomeAssistant", StringComparison.OrdinalIgnoreCase));
        if (!hasHa)
            return route;

        if (ContextualRequestRouter.ContainsWakeWord(message, _keyStore.HomeAssistantAssistantName)
            || ContextualRequestRouter.MessageSuggestsHomeAssistant(message))
            return route;

        var modules = route.Modules
            .Where(m => !m.Equals("HomeAssistant", StringComparison.OrdinalIgnoreCase))
            .ToList();

        const string note = "dropped HomeAssistant (not a device command)";
        var reason = string.IsNullOrWhiteSpace(route.Reason) ? note : route.Reason + " · " + note;
        var source = string.IsNullOrWhiteSpace(route.Source) ? "AI→AI" : route.Source;

        if (modules.Count == 0 && string.IsNullOrWhiteSpace(route.SkillId))
            return RequestRoute.PureChat(reason, source);

        return RequestRoute.WithModules(
            modules,
            reason,
            targetModule: string.Equals(route.TargetModule, "HomeAssistant", StringComparison.OrdinalIgnoreCase)
                ? null
                : route.TargetModule,
            includeMcp: route.IncludeMcp,
            source: source,
            skillId: route.SkillId);
    }

    private static string BuildSystemPrompt(
        IReadOnlyList<string> available,
        BuiltinToolGate gate,
        RoutingSession session)
    {
        bool Has(string module) => available.Any(m => m.Equals(module, StringComparison.OrdinalIgnoreCase));
        var haSessionActive = Has("HomeAssistant") &&
                              session.IsActive("HomeAssistant", ContextualRequestRouter.SessionTtl);

        var sb = new StringBuilder();
        sb.Append("You are a tool router. Reply with ONLY one JSON object. No markdown, no prose, no thinking tags. ");
        sb.Append("Schema: {\"modules\":[\"...\"],\"pure_chat\":false,\"target_module\":null,\"reason\":\"short\"}. ");
        sb.Append("modules must be from the available list only. ");
        sb.Append("Include a module when its tools could carry out the request. A missing tool makes the assistant fail " +
                 "and deny it has the capability; an extra attached tool only costs a little context, so prefer including " +
                 "cheap read-only modules (Native, Notes, Calendar, Gallery, Pdf) when the request plausibly needs them. ");
        sb.Append("pure_chat=true only when the answer is general knowledge or opinion you can give directly: " +
                 "explaining concepts, coding, advice, chit-chat. ");
        sb.Append("Use Native for anything that may have changed after training: product names, releases, versions, " +
                 "news, prices, sports, or a question about a technology you do not recognise. Do not guess new products. ");
        sb.Append("HomeAssistant and BrowserAgent are strict: include them only for a real device command or browser control. ");

        if (haSessionActive)
        {
            sb.Append("An active smart-home session exists. Short follow-ups that refer to it/that/them ");
            sb.Append("(\"turn it off\", \"make it brighter\", \"what color is it?\") map to HomeAssistant, even without a device noun. ");
        }

        if (Has("HomeAssistant"))
        {
            sb.Append("HomeAssistant only controls house devices: lights, switches, climate, media players, covers, scenes, locks, vacuum, ");
            sb.Append("brightness, color, turn on/off, volume, thermostat. It cannot trade, look up stocks, or answer questions. ");
            sb.Append("When using HomeAssistant set target_module to \"HomeAssistant\" and include it in modules. ");
        }
        if (Has("Cloud"))
            sb.Append("Cloud: generate/edit images with the selected cloud provider (use instead of Lemonade when Cloud is listed). ");
        if (Has("Lemonade"))
            sb.Append("Lemonade: local draw/generate images, edit images, or speak text. ");
        if (Has("Lemonade3D"))
            sb.Append("Lemonade3D: reconstruct a 3D model (GLB) from an image in the chat. Use for 3D, mesh, GLB, or \"make this image 3D\". ");
        if (Has("LemonadeAudio"))
            sb.Append("LemonadeAudio: generate new music or sound effects (WAV). Use for songs, jingles, soundtracks, SFX, or ambience; not for playing existing music on a device. ");
        if (Has("LemonadeVideo"))
            sb.Append("LemonadeVideo: generate a short video from text or animate an image. Use for video, clip, movie, animation, or \"animate this image\"; not for playing videos. ");
        if (Has("Gallery"))
            sb.Append("Gallery: albums/save photos. ");
        if (Has("Calendar"))
            sb.Append("Calendar: schedule/add/list/update/delete calendar events and appointments. ");
        if (Has("Notes"))
            sb.Append("Notes: create notebooks, add/append note entries, attach chat images to notes. ");
        if (Has("Pdf"))
            sb.Append("Pdf: create/generate PDF documents from markdown, save PDFs to the device Documents library, list saved documents. ");
        if (Has("Native"))
        {
            var caps = gate.EnabledNativeCapabilities();
            if (caps.Count > 0)
                sb.Append("Native: ").Append(string.Join(", ", caps)).Append(". ");
            if (gate.IsFunctionEnabled("Native", "SearchWeb"))
                sb.Append("Search the web when the user asks about a product, technology, or event you may not know " +
                          "or that may have changed; do not answer from memory and do not claim you cannot search. ");
        }
        if (Has("BrowserAgent"))
            sb.Append("BrowserAgent: control embedded browser only. ");
        if (Has("Skills"))
            sb.Append("Skills: create a new skill from the user's request (create_skill). Use when the user asks to create, make, generate, author, draft, save, or turn a workflow into a skill.");

        return sb.ToString().TrimEnd();
    }

    private static string BuildPrompt(
        string message,
        IReadOnlyList<string> available,
        RoutingSession session,
        IReadOnlyList<string>? recentTurns)
    {
        bool Has(string module) => available.Any(m => m.Equals(module, StringComparison.OrdinalIgnoreCase));
        var haSessionActive = Has("HomeAssistant") &&
                              session.IsActive("HomeAssistant", ContextualRequestRouter.SessionTtl);

        var sb = new StringBuilder();
        sb.AppendLine("Available modules: " + string.Join(", ", available));
        sb.AppendLine("Example chat: {\"modules\":[],\"pure_chat\":true,\"target_module\":null,\"reason\":\"chit-chat\"}");
        sb.AppendLine("Example concept: {\"modules\":[],\"pure_chat\":true,\"target_module\":null,\"reason\":\"explain a known concept\"}");
        sb.AppendLine("Example unknown product: {\"modules\":[\"Native\"],\"pure_chat\":false,\"target_module\":null,\"reason\":\"new product name; needs web search\"}");
        if (Has("HomeAssistant"))
            sb.AppendLine("Example HomeAssistant: {\"modules\":[\"HomeAssistant\"],\"pure_chat\":false,\"target_module\":\"HomeAssistant\",\"reason\":\"kitchen light\"}");
        if (haSessionActive)
        {
            var last = string.IsNullOrWhiteSpace(session.LastEntityActedOn)
                ? "unknown"
                : session.LastEntityActedOn;
            sb.AppendLine($"Active smart-home session: last entity {last}; last action {session.LastAction ?? "unknown"}.");
            sb.AppendLine("Example follow-up: {\"modules\":[\"HomeAssistant\"],\"pure_chat\":false,\"target_module\":\"HomeAssistant\",\"reason\":\"follow-up to active light session\"}");
        }
        if (Has("Native"))
            sb.AppendLine("Example utility: {\"modules\":[\"Native\"],\"pure_chat\":false,\"target_module\":null,\"reason\":\"weather or current facts\"}");
        if (Has("Lemonade3D"))
            sb.AppendLine("Example 3D: {\"modules\":[\"Lemonade3D\",\"Gallery\"],\"pure_chat\":false,\"target_module\":null,\"reason\":\"make this image 3D\"}");
        if (Has("LemonadeAudio"))
            sb.AppendLine("Example audio: {\"modules\":[\"LemonadeAudio\",\"Gallery\"],\"pure_chat\":false,\"target_module\":null,\"reason\":\"generate a song\"}");
        if (Has("LemonadeVideo"))
            sb.AppendLine("Example video: {\"modules\":[\"LemonadeVideo\",\"Gallery\"],\"pure_chat\":false,\"target_module\":null,\"reason\":\"animate this image\"}");
        if (Has("Skills"))
            sb.AppendLine("Example skill authoring: {\"modules\":[\"Skills\"],\"pure_chat\":false,\"target_module\":null,\"reason\":\"generate a skill from these prompts\"}");
        if (session.HasRecentModules(ContextualRequestRouter.SessionTtl))
            sb.AppendLine("Recently used modules in this chat: " + string.Join(", ", session.LastModules) +
                          " (hint only; a short follow-up often continues that work).");
        sb.AppendLine();
        if (recentTurns is { Count: > 0 })
        {
            sb.AppendLine("Recent turns in this chat (oldest first):");
            var budget = 1200;
            foreach (var turn in recentTurns.TakeLast(4))
            {
                var line = turn.Length <= 320 ? turn : turn[..320] + "…";
                if (line.Length > budget)
                    break;
                budget -= line.Length;
                sb.AppendLine(line);
            }
            sb.AppendLine();
        }
        sb.AppendLine("User message:");
        sb.AppendLine(message.Length > 1500 ? message[..1500] : message);
        sb.AppendLine();
        sb.AppendLine("JSON only:");
        return sb.ToString();
    }

    private static RequestRoute? TryParseRoute(string? text, IReadOnlyList<string> available, string sourceLabel, string message)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var json = ExtractJsonObject(text);
        if (json == null)
            return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var pureChat = root.TryGetProperty("pure_chat", out var pc) &&
                           (pc.ValueKind == JsonValueKind.True
                            || (pc.ValueKind == JsonValueKind.String
                                && bool.TryParse(pc.GetString(), out var b) && b));

            string? reason = null;
            if (root.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String)
                reason = r.GetString();

            string? target = null;
            if (root.TryGetProperty("target_module", out var t) && t.ValueKind == JsonValueKind.String)
            {
                var ts = t.GetString()?.Trim();
                if (string.Equals(ts, "HomeAssistant", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ts, "BrowserAgent", StringComparison.OrdinalIgnoreCase))
                    target = string.Equals(ts, "HomeAssistant", StringComparison.OrdinalIgnoreCase)
                        ? "HomeAssistant"
                        : "BrowserAgent";
                else if (string.Equals(ts, "null", StringComparison.OrdinalIgnoreCase)
                         || string.IsNullOrWhiteSpace(ts))
                    target = null;
            }

            var modules = new List<string>();
            if (!pureChat && root.TryGetProperty("modules", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in arr.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String) continue;
                    var name = NormalizeModuleName(item.GetString());
                    if (string.IsNullOrEmpty(name)) continue;
                    if (!available.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                    if (!modules.Contains(name, StringComparer.OrdinalIgnoreCase))
                        modules.Add(name);
                }
            }

            // Infer target from modules when model forgot target_module
            if (target == null)
            {
                if (modules.Any(m => m.Equals("HomeAssistant", StringComparison.OrdinalIgnoreCase)))
                    target = "HomeAssistant";
                else if (modules.Any(m => m.Equals("BrowserAgent", StringComparison.OrdinalIgnoreCase)))
                    target = "BrowserAgent";
            }

            // Ensure target module is in the list
            if (target != null
                && available.Contains(target, StringComparer.OrdinalIgnoreCase)
                && !modules.Contains(target, StringComparer.OrdinalIgnoreCase))
                modules.Insert(0, target);

            if (modules.Count > 0
                && ContextualRequestRouter.MessageSuggestsUtilityTools(message)
                && available.Contains("Native", StringComparer.OrdinalIgnoreCase)
                && !modules.Contains("Native", StringComparer.OrdinalIgnoreCase))
                modules.Add("Native");

            if (pureChat || modules.Count == 0)
                return RequestRoute.PureChat(reason ?? "AI pure chat", sourceLabel + "→AI");

            var includeMcp = ContextualRequestRouter.MessageSuggestsConnectorTools(message);
            return RequestRoute.WithModules(
                modules,
                reason ?? "AI classification",
                targetModule: target,
                includeMcp: includeMcp,
                source: sourceLabel + "→AI");
        }
        catch
        {
            return null;
        }
    }

    private static string? NormalizeModuleName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var n = raw.Trim().Trim('"', '\'');
        // Tolerate snake_case / spaced names from weak models
        n = n.Replace(" ", "").Replace("_", "");
        foreach (var known in KnownModules)
        {
            if (string.Equals(known.Replace("_", ""), n, StringComparison.OrdinalIgnoreCase)
                || string.Equals(known, raw.Trim(), StringComparison.OrdinalIgnoreCase))
                return known;
        }
        // Pass through if it matches available casing later
        return raw.Trim();
    }

    private static string? ExtractJsonObject(string text)
    {
        var t = text.Trim();

        // Prefer visible content after thinking, not the chain-of-thought.
        var thinkEnd = t.LastIndexOf("</think>", StringComparison.OrdinalIgnoreCase);
        if (thinkEnd >= 0)
            t = t[(thinkEnd + "</think>".Length)..].Trim();
        var reasonEnd = t.LastIndexOf("</reasoning>", StringComparison.OrdinalIgnoreCase);
        if (reasonEnd >= 0)
            t = t[(reasonEnd + "</reasoning>".Length)..].Trim();

        if (t.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNl = t.IndexOf('\n');
            if (firstNl > 0) t = t[(firstNl + 1)..];
            var fence = t.LastIndexOf("```", StringComparison.Ordinal);
            if (fence >= 0) t = t[..fence];
            t = t.Trim();
        }

        var start = t.IndexOf('{');
        if (start >= 0)
        {
            var end = FindJsonObjectEnd(t, start);
            if (end > start)
                return t[start..(end + 1)];
        }

        // JSON lived only inside <think>…</think>, or content was duplicated.
        start = text.IndexOf('{');
        if (start >= 0)
        {
            var end = FindJsonObjectEnd(text, start);
            if (end > start)
                return text[start..(end + 1)];
        }

        return null;
    }

    /// <summary>
    /// Finds the closing brace of the first JSON object, respecting strings/escapes.
    /// Small models sometimes emit two JSON objects (content + reasoning) or extra prose.
    /// </summary>
    private static int FindJsonObjectEnd(string text, int start)
    {
        var depth = 0;
        var inString = false;
        var escape = false;

        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (escape)
                    escape = false;
                else if (c == '\\')
                    escape = true;
                else if (c == '"')
                    inString = false;
                continue;
            }

            if (c == '"')
            {
                inString = true;
                continue;
            }

            if (c == '{')
            {
                depth++;
            }
            else if (c == '}')
            {
                depth--;
                if (depth == 0)
                    return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Small thinking models often put the only useful text in reasoning fields with empty content.
    /// Prefer visible content; never concatenate content and reasoning into two JSON objects.
    /// </summary>
    private static string ExtractText(ChatResponse response)
    {
        var visible = new List<string>();

        if (response.Messages != null)
        {
            foreach (var msg in response.Messages)
            {
                foreach (var c in msg.Contents)
                {
                    if (c is TextContent tc && !string.IsNullOrWhiteSpace(tc.Text))
                        visible.Add(tc.Text);
                }
            }
        }

        if (visible.Count == 0 && !string.IsNullOrWhiteSpace(response.Text))
            visible.Add(response.Text);

        if (visible.Count == 0 && response.Messages != null)
        {
            foreach (var msg in response.Messages)
            {
                if (msg.AdditionalProperties != null)
                {
                    foreach (var key in new[] { "reasoning", "reasoning_content", "reasoning_text" })
                    {
                        if (msg.AdditionalProperties.TryGetValue(key, out var val) && val != null)
                        {
                            var s = val as string ?? val.ToString();
                            if (!string.IsNullOrWhiteSpace(s))
                                visible.Add(s);
                        }
                    }
                }

                var rawReasoning = new StringBuilder();
                TryAppendRawReasoning(msg.RawRepresentation, rawReasoning);
                if (!string.IsNullOrWhiteSpace(rawReasoning.ToString()))
                    visible.Add(rawReasoning.ToString());
            }
        }

        return string.Join("\n", visible
            .Select(v => v.Trim())
            .Where(v => v.Length > 0)
            .Distinct(StringComparer.Ordinal))
            .Trim();
    }

    private static void TryAppendRawReasoning(object? raw, StringBuilder sb)
    {
        if (raw is null) return;
        try
        {
            if (raw is JsonElement el)
            {
                AppendReasoningFromJson(el, sb, 0);
                return;
            }

            var json = JsonSerializer.Serialize(raw);
            using var doc = JsonDocument.Parse(json);
            AppendReasoningFromJson(doc.RootElement, sb, 0);
        }
        catch { /* ignore */ }
    }

    private static void AppendReasoningFromJson(JsonElement el, StringBuilder sb, int depth)
    {
        if (depth > 8) return;
        switch (el.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var p in el.EnumerateObject())
                {
                    if (p.Name.Contains("reasoning", StringComparison.OrdinalIgnoreCase)
                        || p.Name.Equals("content", StringComparison.OrdinalIgnoreCase)
                        || p.Name.Equals("text", StringComparison.OrdinalIgnoreCase))
                    {
                        if (p.Value.ValueKind == JsonValueKind.String)
                        {
                            var s = p.Value.GetString();
                            if (!string.IsNullOrWhiteSpace(s))
                                sb.AppendLine(s);
                        }
                    }
                    AppendReasoningFromJson(p.Value, sb, depth + 1);
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in el.EnumerateArray())
                    AppendReasoningFromJson(item, sb, depth + 1);
                break;
        }
    }

    private static string Truncate(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = s.Replace('\n', ' ').Trim();
        return s.Length <= max ? s : s[..max] + "…";
    }
}
