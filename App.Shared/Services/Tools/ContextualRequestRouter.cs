using System.Text.RegularExpressions;
using App.Core.Skills;
using App.Core.Storage;
using App.Core.Tools;
using App.Core.UI;

namespace App.Shared.Services.Tools;

/// <summary>
/// Rule-based tool router: wake word, browser panel, session, skill slash commands, and keyword heuristics.
/// Zero model cost. Used alone (Rules mode) or as the Hybrid fast path / AI fallback.
/// </summary>
public sealed class ContextualRequestRouter : IRequestRouter
{
    public static readonly TimeSpan SessionTtl = TimeSpan.FromMinutes(15);

    private readonly IKeyStore _keyStore;
    private readonly IRoutingSessionStore _sessions;
    private readonly IBrowserPanelState _browserPanel;
    private readonly ISkillStore? _skills;
    private readonly BuiltinToolGate _gate;

    public ContextualRequestRouter(
        IKeyStore keyStore,
        IRoutingSessionStore sessions,
        IBrowserPanelState browserPanel,
        BuiltinToolGate gate,
        ISkillStore? skills = null)
    {
        _keyStore = keyStore ?? throw new ArgumentNullException(nameof(keyStore));
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _browserPanel = browserPanel ?? throw new ArgumentNullException(nameof(browserPanel));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _skills = skills;
    }

    public Task<RequestRoute> ClassifyRequestAsync(
        string message,
        IReadOnlyList<IToolModule> activeModules,
        string? conversationId = null,
        IReadOnlyList<string>? recentTurns = null,
        ToolExposureTier tier = ToolExposureTier.Tight,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        // Direct Rules mode (when Composite is not used): keep session stickiness.
        // Rules never read recentTurns — session state is the only conversation memory here.
        return Task.FromResult(ClassifyRules(message, activeModules, conversationId, useSessionStickiness: true));
    }

    /// <summary>
    /// Synchronous rules path (also used by Hybrid / AI fallback).
    /// <paramref name="useSessionStickiness"/>: when true (Rules mode), continue HA for ~15 min after a tool call
    /// so short follow-ups work without the wake word. When false (AI / Hybrid), only wake word forces HA —
    /// AI or smart-home heuristics re-open HA on real device commands so topic switches (e.g. weather) work.
    /// </summary>
    public RequestRoute ClassifyRules(
        string message,
        IReadOnlyList<IToolModule> activeModules,
        string? conversationId = null,
        bool useSessionStickiness = true)
    {
        var route = ClassifyRulesCore(message, activeModules, conversationId, useSessionStickiness);

        // A skill-authoring request can ride alongside a device/tool intent, or stand alone.
        if (string.IsNullOrWhiteSpace(route.SkillId) && MessageSuggestsSkillAuthoring(message))
        {
            var hasSkills = activeModules.Any(m =>
                m.IsAvailable &&
                _gate.IsModuleEnabled(m.ModuleName) &&
                m.ModuleName.Equals("Skills", StringComparison.OrdinalIgnoreCase));

            if (hasSkills)
            {
                if (route.Modules.Count == 0)
                {
                    return RequestRoute.WithModules(
                        ["Skills"],
                        "skill authoring intent",
                        source: "Rules");
                }

                if (!route.Modules.Contains("Skills", StringComparer.OrdinalIgnoreCase))
                {
                    return route with
                    {
                        Modules = route.Modules.Concat(["Skills"]).ToList()
                    };
                }
            }
        }

        return route;
    }

    private RequestRoute ClassifyRulesCore(
        string message,
        IReadOnlyList<IToolModule> activeModules,
        string? conversationId,
        bool useSessionStickiness)
    {
        var available = new HashSet<string>(
            activeModules.Where(m => m.IsAvailable && _gate.IsModuleEnabled(m.ModuleName)).Select(m => m.ModuleName),
            StringComparer.OrdinalIgnoreCase);

        bool Has(string name) => available.Contains(name);
        bool HasNative(string functionName) =>
            Has("Native") && _gate.IsFunctionEnabled("Native", functionName);

        if (string.IsNullOrWhiteSpace(message))
            return RequestRoute.PureChat("empty message", "Rules");

        // Explicit skill invoke: /skill-name or "run skill skill-name"
        var skillRoute = TryMatchSkillCommand(message, available);
        if (skillRoute is not null)
            return skillRoute;

        // Natural-language trigger phrase of an enabled skill (unique match only).
        var triggerRoute = TryMatchSkillTrigger(message, available);
        if (triggerRoute is not null)
            return triggerRoute;

        // 3D reconstruction must win over image generation: "make this image 3D"
        // otherwise looks like an image intent and routes to Cloud/Lemonade image tools.
        var audioIntent = MessageSuggestsAudioTools(message);
        var speechIntent = MessageSuggestsSpeechTools(message);
        var videoIntent = MessageSuggestsVideoTools(message);
        var threeDIntent = MessageSuggests3DTools(message);
        if (threeDIntent)
        {
            var modules = new List<string> { "Lemonade3D" };
            if (Has("Gallery")) modules.Add("Gallery");
            if (Has("Native")) modules.Add("Native");
            if (audioIntent && Has("LemonadeAudio")) modules.Add("LemonadeAudio");
            if (speechIntent && Has("Speech")) modules.Add("Speech");
            if (videoIntent && Has("LemonadeVideo")) modules.Add("LemonadeVideo");
            // "create an image and make it 3D" also needs the image module for the source.
            if (MessageSuggestsImageTools(message) && AddImageModule(modules, Has) && Has("Gallery")
                && !modules.Contains("Gallery", StringComparer.OrdinalIgnoreCase))
                modules.Add("Gallery");

            return Has("Lemonade3D")
                ? RequestRoute.WithModules(modules, "3d intent", source: "Rules")
                : RequestRoute.WithModules(
                    modules.Where(m => !m.Equals("Lemonade3D", StringComparison.OrdinalIgnoreCase)),
                    "3d intent (no 3D model installed)",
                    source: "Rules");
        }

        // Hard routes: HA wake-word; optional active session (Rules mode only)
        if (Has("HomeAssistant"))
        {
            var assistantName = _keyStore.HomeAssistantAssistantName;
            var session = _sessions.Get(conversationId);
            var wake = ContainsWakeWord(message, assistantName);
            var sticky = useSessionStickiness && session.IsActive("HomeAssistant", SessionTtl);
            if (wake || sticky)
            {
                var modules = new List<string> { "HomeAssistant" };
                if (MessageSuggestsNativeUtility(message, HasNative))
                    modules.Add("Native");
                if (MessageSuggestsGalleryTools(message) && Has("Gallery"))
                    modules.Add("Gallery");
                if (MessageSuggestsCalendarTools(message) && Has("Calendar"))
                    modules.Add("Calendar");
                if (MessageSuggestsNotesTools(message) && Has("Notes"))
                    modules.Add("Notes");
                if (MessageSuggestsPdfTools(message) && Has("Pdf"))
                    modules.Add("Pdf");
                if (MessageSuggestsImageTools(message) && AddImageModule(modules, Has))
                {
                    if (Has("Gallery")) modules.Add("Gallery");
                }
                if (audioIntent && Has("LemonadeAudio")) modules.Add("LemonadeAudio");
                if (videoIntent && Has("LemonadeVideo")) modules.Add("LemonadeVideo");

                return RequestRoute.WithModules(
                    modules,
                    wake
                        ? "Home Assistant wake word"
                        : "Home Assistant active session (rules stickiness)",
                    targetModule: "HomeAssistant",
                    includeMcp: MessageSuggestsConnectorTools(message),
                    source: "Rules");
            }

            // Device-control language (play music on AVR, kitchen light, …) without repeating the wake word.
            if (MessageSuggestsHomeAssistant(message, _keyStore.HomeAssistantDeviceSummary))
            {
                var modules = new List<string> { "HomeAssistant" };
                if (MessageSuggestsNativeUtility(message, HasNative))
                    modules.Add("Native");
                if (audioIntent && Has("LemonadeAudio")) modules.Add("LemonadeAudio");
                if (videoIntent && Has("LemonadeVideo")) modules.Add("LemonadeVideo");
                return RequestRoute.WithModules(
                    modules,
                    "Home Assistant device intent",
                    targetModule: "HomeAssistant",
                    includeMcp: MessageSuggestsConnectorTools(message),
                    source: "Rules");
            }

            // Short follow-ups ("turn it off", "make it brighter", "what color is it?")
            // after a real HA action. Narrower than blanket stickiness so a weather
            // question is not stolen after a light command.
            if (session.IsActive("HomeAssistant", SessionTtl)
                && !string.IsNullOrWhiteSpace(session.LastEntityActedOn)
                && !MessageSuggestsHomeAssistant(message, _keyStore.HomeAssistantDeviceSummary)
                && MessageLooksLikeSmartHomeFollowUp(message))
            {
                var modules = new List<string> { "HomeAssistant" };
                if (MessageSuggestsNativeUtility(message, HasNative))
                    modules.Add("Native");
                if (audioIntent && Has("LemonadeAudio")) modules.Add("LemonadeAudio");
                if (videoIntent && Has("LemonadeVideo")) modules.Add("LemonadeVideo");
                return RequestRoute.WithModules(
                    modules,
                    "Home Assistant follow-up (active session)",
                    targetModule: "HomeAssistant",
                    includeMcp: MessageSuggestsConnectorTools(message),
                    source: "Rules");
            }
        }

        // Video generation is distinct from playback; “animate this image” uses the latest image.
        if (videoIntent)
        {
            var modules = new List<string> { "LemonadeVideo" };
            if (Has("Gallery")) modules.Add("Gallery");
            if (Has("Native")) modules.Add("Native");
            if (audioIntent && Has("LemonadeAudio")) modules.Add("LemonadeAudio");
            if (speechIntent && Has("Speech")) modules.Add("Speech");
            if (MessageSuggestsImageTools(message) && AddImageModule(modules, Has) && Has("Gallery"))
                modules.Add("Gallery");
            return Has("LemonadeVideo")
                ? RequestRoute.WithModules(modules, "video intent", source: "Rules")
                : RequestRoute.WithModules(
                    modules.Where(m => !m.Equals("LemonadeVideo", StringComparison.OrdinalIgnoreCase)),
                    "video intent (no video model installed)",
                    source: "Rules");
        }

        // Speech/voiceover is distinct from music/SFX generation.
        if (speechIntent && !audioIntent)
        {
            return Has("Speech")
                ? RequestRoute.WithModules(["Speech"], "speech intent", source: "Rules")
                : RequestRoute.WithModules(
                    Array.Empty<string>(),
                    "speech intent (no text-to-speech model configured)",
                    source: "Rules");
        }

        // Audio generation is distinct from HA playback (“make a song” vs “play music”).
        if (audioIntent)
        {
            var modules = new List<string> { "LemonadeAudio" };
            if (speechIntent && Has("Speech")) modules.Add("Speech");
            if (Has("Gallery")) modules.Add("Gallery");
            if (Has("Native")) modules.Add("Native");
            if (MessageSuggestsImageTools(message) && AddImageModule(modules, Has) && Has("Gallery"))
                modules.Add("Gallery");
            return Has("LemonadeAudio")
                ? RequestRoute.WithModules(modules, "audio intent", source: "Rules")
                : RequestRoute.WithModules(
                    modules.Where(m => !m.Equals("LemonadeAudio", StringComparison.OrdinalIgnoreCase)),
                    "audio intent (no audio model installed)",
                    source: "Rules");
        }

        // Hard route: browser panel open
        if (_browserPanel.IsOpen && Has("BrowserAgent"))
        {
            var modules = new List<string> { "BrowserAgent", "Native" };
            if (MessageSuggestsGalleryTools(message) && Has("Gallery"))
                modules.Add("Gallery");
            if (MessageSuggestsNotesTools(message) && Has("Notes"))
                modules.Add("Notes");
            if (MessageSuggestsPdfTools(message) && Has("Pdf"))
                modules.Add("Pdf");
            if (MessageSuggestsImageTools(message) && AddImageModule(modules, Has))
            {
                if (Has("Gallery")) modules.Add("Gallery");
            }

            return RequestRoute.WithModules(
                modules,
                "browser panel open",
                targetModule: "BrowserAgent",
                includeMcp: true,
                source: "Rules");
        }

        // Backup is a file action, not a notes/calendar edit. Check it before those intents.
        if (MessageSuggestsBackupTools(message))
        {
            return Has("Backup")
                ? RequestRoute.WithModules(["Backup"], "backup intent", source: "Rules")
                : RequestRoute.PureChat("Backup is only available in the desktop app", "Rules");
        }

        var imageIntent = MessageSuggestsImageTools(message);
        var galleryIntent = MessageSuggestsGalleryTools(message);
        var notesIntent = MessageSuggestsNotesTools(message);
        var pdfIntent = MessageSuggestsPdfTools(message);

        if (pdfIntent && Has("Pdf"))
        {
            var modules = new List<string> { "Pdf" };
            // "export this note as PDF" — attach Notes so the model can read the note first
            if (notesIntent && Has("Notes")) modules.Add("Notes");
            // "draw X and put it in a PDF" — image tools + gallery alongside Pdf
            if (imageIntent && AddImageModule(modules, Has) && Has("Gallery"))
                modules.Add("Gallery");
            return RequestRoute.WithModules(modules, "pdf intent", source: "Rules");
        }

        if (imageIntent)
        {
            var modules = new List<string> { "Native" };
            AddImageModule(modules, Has);
            if (Has("Gallery")) modules.Add("Gallery");
            // "draw X and add to my notes" — attach Notes so the model can save after generate
            if (notesIntent && Has("Notes")) modules.Add("Notes");
            return RequestRoute.WithModules(
                modules,
                galleryIntent
                    ? "create/save image intent"
                    : notesIntent
                        ? "create image + notes intent"
                        : "image intent",
                source: "Rules");
        }

        if (galleryIntent)
        {
            var modules = new List<string> { "Native" };
            if (Has("Gallery")) modules.Add("Gallery");
            return RequestRoute.WithModules(modules, "gallery intent", source: "Rules");
        }

        var calendarIntent = MessageSuggestsCalendarTools(message);
        if (calendarIntent)
        {
            var modules = new List<string> { "Native" };
            if (Has("Calendar")) modules.Add("Calendar");
            return RequestRoute.WithModules(modules, "calendar intent", source: "Rules");
        }

        if (notesIntent)
        {
            var modules = new List<string> { "Native" };
            if (Has("Notes")) modules.Add("Notes");
            return RequestRoute.WithModules(modules, "notes intent", source: "Rules");
        }

        if (MessageSuggestsNativeUtility(message, HasNative))
        {
            return RequestRoute.WithModules(
                ["Native"],
                "utility intent (search/weather/time/math)",
                source: "Rules");
        }

        if (!_gate.IsModuleEnabled("HomeAssistant") && MessageLooksLikeHomeAssistantCommand(message))
        {
            return RequestRoute.PureChat(
                "Home Assistant is disabled by the user", "Rules");
        }

        return RequestRoute.PureChat("general chat — no tools", "Rules");
    }

    public static bool ShouldEnforceHomeAssistantTools(RequestRoute? route) =>
        route?.TargetModule == "HomeAssistant";

    public static bool ShouldEnforceBrowserTools(RequestRoute? route) =>
        route?.TargetModule == "BrowserAgent";

    private RequestRoute? TryMatchSkillCommand(string message, HashSet<string> available)
    {
        if (_skills is null) return null;
        var skillName = ExtractSkillNameFromMessage(message);
        if (string.IsNullOrEmpty(skillName)) return null;

        var rec = ResolveSkillRecord(skillName);
        if (rec is null || !rec.Enabled) return null;

        try
        {
            var doc = SkillMarkdown.Parse(rec.Markdown);
            var res = SkillToolResolver.Resolve(doc.AllowedTools);
            // Degraded run: only modules the user still has enabled+available.
            var modules = res.Modules.Where(available.Contains).ToList();
            var skipped = res.Modules.Where(m => !available.Contains(m)).ToList();
            var reason = "skill /" + doc.Name
                + (skipped.Count == 0 ? "" : " (unavailable: " + string.Join(", ", skipped) + ")");
            return RequestRoute.WithModules(
                modules,
                reason: reason,
                includeMcp: res.IncludeMcp,
                source: "Rules",
                skillId: rec.Id);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// An enabled skill whose trigger phrase (or hyphenated name written as words) appears in
    /// the message. Only a unique match counts, and the skill is attached exactly like a
    /// /slash invocation — its body becomes instructions and its allowed tools are attached.
    /// </summary>
    private RequestRoute? TryMatchSkillTrigger(string message, HashSet<string> available)
    {
        if (_skills is null) return null;

        List<SkillRecord> enabled;
        try
        {
            enabled = _skills.List().Where(r => r.Enabled).ToList();
        }
        catch
        {
            return null;
        }

        if (enabled.Count == 0)
            return null;

        var inputs = new List<SkillTriggerInput>();
        foreach (var rec in enabled)
        {
            try
            {
                var parsed = SkillMarkdown.Parse(rec.Markdown);
                var triggers = (parsed.TriggerPhrases ?? "")
                    .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                inputs.Add(new SkillTriggerInput(rec.Id, parsed.Name, triggers));
            }
            catch
            {
                // A malformed skill should not break routing for the others.
            }
        }

        var match = SkillTriggerMatcher.Match(message, inputs);
        if (match is null)
            return null;

        var record = _skills.Get(match.Id) ?? ResolveSkillRecord(match.Name);
        if (record is null || !record.Enabled)
            return null;

        try
        {
            var doc = SkillMarkdown.Parse(record.Markdown);
            var res = SkillToolResolver.Resolve(doc.AllowedTools);
            var modules = res.Modules.Where(available.Contains).ToList();
            var skipped = res.Modules.Where(m => !available.Contains(m)).ToList();
            var reason = $"skill trigger \"{match.Phrase}\" → {doc.Name}"
                + (skipped.Count == 0 ? "" : " (unavailable: " + string.Join(", ", skipped) + ")");
            return RequestRoute.WithModules(
                modules,
                reason: reason,
                includeMcp: res.IncludeMcp,
                source: "Rules",
                skillId: record.Id);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Accepts: /random-house-lights, /skill random-house-lights, /skill-random-house-lights,
    /// run skill random-house-lights (optional trailing args ignored for match).
    /// </summary>
    public static string? ExtractSkillNameFromMessage(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return null;
        var m = message.Trim();

        if (m.StartsWith('/'))
        {
            var rest = m[1..].Trim();
            // /skill name  or  /skill-name  or  /name
            if (rest.StartsWith("skill ", StringComparison.OrdinalIgnoreCase))
            {
                var after = rest["skill ".Length..].Trim();
                var token = after.Split(new[] { ' ', '\t', '\n' }, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                return string.IsNullOrWhiteSpace(token) ? null : SkillMarkdown.NormalizeName(token);
            }

            var slashToken = rest.Split(new[] { ' ', '\t', '\n' }, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(slashToken)) return null;
            slashToken = SkillMarkdown.NormalizeName(slashToken);
            // /skill-random-house-lights → try full then strip skill- prefix
            return slashToken;
        }

        var run = Regex.Match(m, @"^\s*run\s+skill\s+([a-zA-Z0-9][a-zA-Z0-9\-_]*)\b", RegexOptions.IgnoreCase);
        if (run.Success)
            return SkillMarkdown.NormalizeName(run.Groups[1].Value);

        return null;
    }

    private SkillRecord? ResolveSkillRecord(string skillName)
    {
        if (_skills is null || string.IsNullOrWhiteSpace(skillName)) return null;

        // Exact
        var rec = _skills.Get(skillName);
        if (rec is not null) return rec;

        // /skill-foo when skill id is foo
        if (skillName.StartsWith("skill-", StringComparison.OrdinalIgnoreCase) && skillName.Length > 6)
        {
            rec = _skills.Get(skillName["skill-".Length..]);
            if (rec is not null) return rec;
        }

        // Prefix / contains match against enabled skills (unique hit only)
        var enabled = _skills.List().Where(s => s.Enabled).ToList();
        var hits = enabled.Where(s =>
            s.Name.Equals(skillName, StringComparison.OrdinalIgnoreCase) ||
            s.Id.Equals(skillName, StringComparison.OrdinalIgnoreCase) ||
            s.Name.StartsWith(skillName, StringComparison.OrdinalIgnoreCase) ||
            skillName.EndsWith(s.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (hits.Count == 1) return hits[0];

        return null;
    }

    /// <summary>
    /// True when the user asks to turn a workflow into a new skill, or otherwise author one.
    /// Slash skill runs are excluded; those are already skill-scoped.
    /// </summary>
    public static bool MessageSuggestsSkillAuthoring(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        var m = message.Trim().ToLowerInvariant();
        if (m.StartsWith('/'))
            return false;
        if (!Regex.IsMatch(m, @"\bskills?\b"))
            return false;

        // Authoring verbs. "generate"/"author" are the ones users actually type
        // ("can you generate a skill based on these prompts?"); the original list
        // only had create/make/save-style verbs and missed them.
        return Regex.IsMatch(m,
            @"\b(create|make|add|new|save|write|turn|convert|build|draft" +
            @"|generate|author|design|define|assemble|compose|package|capture" +
            @"|update|edit|rewrite|refactor|improve|fix)\b");
    }

    /// <summary>
    /// Heuristic: general knowledge chat should NOT get tools (matches Lemonade pure-chat quality).
    /// Only attach Native tools when the user clearly wants search, weather, time, or math.
    /// </summary>
    public static bool MessageSuggestsUtilityTools(string message) =>
        MessageSuggestsWebSearch(message)
        || MessageSuggestsWeather(message)
        || MessageSuggestsTime(message)
        || MessageSuggestsCalculator(message)
        || MessageSuggestsUrl(message);

    /// <summary>Native is attached only when an enabled function covers the matched intent.</summary>
    private static bool MessageSuggestsNativeUtility(string message, Func<string, bool> hasFunction) =>
        (MessageSuggestsWebSearch(message)
            && (hasFunction("SearchWeb") || hasFunction("SummarizeUrl")))
        || (MessageSuggestsWeather(message) && hasFunction("GetCurrentWeather"))
        || (MessageSuggestsTime(message) && hasFunction("GetCurrentTimeUtc"))
        || (MessageSuggestsCalculator(message) && hasFunction("Calculate"))
        || (MessageSuggestsUrl(message)
            && (hasFunction("SummarizeUrl") || hasFunction("SearchWeb")));

    public static bool MessageSuggestsWebSearch(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        var m = message.ToLowerInvariant();

        // Explicit search ask.
        // Avoid bare "latest" — it matches "append to the latest one" (notes) and similar.
        if (m.Contains("search") || m.Contains("look up") || m.Contains("lookup") ||
            m.Contains("google") || m.Contains("news") ||
            m.Contains("latest news") ||
            m.Contains("the latest") && (m.Contains("news") || m.Contains("score") || m.Contains("price") || m.Contains("headline")) ||
            m.Contains("current price") || m.Contains("today's") || m.Contains("todays") ||
            m.Contains("what happened") || m.Contains("who won") || m.Contains("score"))
            return true;

        // Recency / knowledge-gap signals: the answer may be newer than the model's
        // training data, so the user expects a lookup rather than a guess.
        if (Regex.IsMatch(m, @"\b(this|last|past)\s+(week|month|year|quarter)\b") ||
            Regex.IsMatch(m, @"\b(recent|recently|latest|newest|currently|announced|announcement" +
                             @"|released|release date|launched|just launched|upcoming|brand new" +
                             @"|as of|right now|so far|these days|nowadays)\b") ||
            Regex.IsMatch(m, @"\b(19|20)\d{2}\b"))
            return true;

        // "new technology", "new model", "new release" — a product the model may not know.
        return Regex.IsMatch(m, @"\bnew\s+(tech|technology|model|release|product|version|feature|chip|gpu|cpu|api)\b")
               || Regex.IsMatch(m, @"\b(version|v)\s*\d+(\.\d+)*\b");
    }

    public static bool MessageSuggestsWeather(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        var m = message.ToLowerInvariant();
        return m.Contains("weather") || m.Contains("forecast") || m.Contains("temperature");
    }

    public static bool MessageSuggestsTime(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        var m = message.ToLowerInvariant();
        return m.Contains("what time") || m.Contains("current time") || m.Contains("utc");
    }

    public static bool MessageSuggestsCalculator(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        var m = message.ToLowerInvariant();
        return m.Contains("calculate") || m.Contains("compute") ||
               m.Contains("what is ") &&
               (m.Contains("+") || m.Contains("*") || m.Contains("%") || m.Contains("divided"));
    }

    public static bool MessageSuggestsUrl(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        var m = message.ToLowerInvariant();
        return m.Contains("http://") || m.Contains("https://") || m.Contains("www.");
    }

    /// <summary>
    /// MCP / OAuth connectors (Gmail, GitHub, …). Do not attach on a pure smart-home turn.
    /// </summary>
    public static bool MessageSuggestsConnectorTools(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        var m = message.ToLowerInvariant();
        return m.Contains("github") || m.Contains("gmail") || m.Contains("inbox")
            || m.Contains("notion") || m.Contains("stripe") || m.Contains("slack")
            || m.Contains("jira") || m.Contains("linear") || m.Contains("oauth")
            || m.Contains("pull request") || m.Contains(" repo") || m.StartsWith("repo ")
            || m.Contains("my issues") || m.Contains("email ") || m.Contains(" e-mail");
    }

    /// <summary>
    /// Image generate/edit tools only from the selected <b>profile</b> slots.
    /// A raw model in the picker does not inherit Imagine or Lemonade image tools.
    /// </summary>
    /// <summary>
    /// A prompt that asks to transform an existing chat image using wording like
    /// "starting from this flat face" or "make ... for this image".
    /// </summary>
    private static bool EditsReferencedChatImage(string lowerMessage)
    {
        if (!Regex.IsMatch(lowerMessage,
                @"\b(this|the|my|uploaded|attached)\s+(?:\w+\s+){0,3}(image|picture|photo|photograph|face|character|portrait|avatar)\b"))
            return false;

        return Regex.IsMatch(lowerMessage,
            @"\b(edit|change|modify|turn|convert|transform|redraw|restyle|replace|update|fix|improve|add|remove|place|put|set|give|keep|starting from|start from|based on|from|make|create|generate|draw|render)\b");
    }

    private bool AddImageModule(List<string> modules, Func<string, bool> has)
    {
        var imageId = ModelProfileId.ResolveImageModelId(_keyStore);
        var editId = ModelProfileId.ResolveEditModelId(_keyStore);
        if ((ModelProfileId.TryCloudProvider(imageId, out _, out _)
             || ModelProfileId.TryCloudProvider(editId, out _, out _)) && has("Cloud"))
        {
            modules.Add("Cloud");
            return true;
        }

        if ((ModelProfileId.IsLemonadeCatalog(imageId) || ModelProfileId.IsLemonadeCatalog(editId)) && has("Lemonade"))
        {
            modules.Add("Lemonade");
            return true;
        }

        return false;
    }

    /// <summary>
    /// User wants image generation/editing (attach Cloud or Lemonade + Gallery tools).
    /// Also true for "create/make … and save to album" style prompts that omit the word "image".
    /// </summary>
    public static bool MessageSuggestsImageTools(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        var m = message.ToLowerInvariant();

        if (EditsReferencedChatImage(m))
            return true;

        if (m.Contains("generate") && (m.Contains("image") || m.Contains("picture") || m.Contains("photo")
                                       || m.Contains("illustration") || m.Contains("drawing") || m.Contains("artwork"))
            || m.Contains("draw ") || m.Contains("draw a") || m.Contains("draw me") || m.Contains("draw an")
            || m.Contains("illustrate") || m.Contains("paint ") || m.Contains("paint a") || m.Contains("paint me")
            || m.Contains("create an image") || m.Contains("create a picture") || m.Contains("create a photo")
            || m.Contains("create an illustration") || m.Contains("create a drawing")
            || m.Contains("make an image") || m.Contains("make a picture") || m.Contains("make a photo")
            || m.Contains("edit the image") || m.Contains("edit this image") || m.Contains("edit image")
            || m.Contains("img2img") || m.Contains("text-to-image") || m.Contains("text to image")
            || m.Contains("render an image") || m.Contains("render a picture")
            || m.Contains("generate an image") || m.Contains("generate a picture") || m.Contains("generate a photo")
            || m.Contains("generate me") && (m.Contains("image") || m.Contains("picture") || m.Contains("photo")))
            return true;

        if (MessageSuggestsGalleryTools(message) && MessageSuggestsCreateMake(m))
            return true;

        return false;
    }

    private static bool MessageSuggestsCreateMake(string mLower) =>
        mLower.Contains("create a ") || mLower.Contains("create an ") || mLower.Contains("create me ")
        || mLower.Contains("create some ") || mLower.Contains("can you create")
        || mLower.Contains("make a ") || mLower.Contains("make an ") || mLower.Contains("make me ")
        || mLower.Contains("make some ") || mLower.Contains("can you make")
        || mLower.Contains("generate a ") || mLower.Contains("generate an ") || mLower.Contains("generate me ")
        || mLower.Contains("generate some ") || mLower.Contains("can you generate")
        || mLower.Contains("draw a ") || mLower.Contains("draw an ") || mLower.Contains("draw me ")
        || mLower.Contains("paint a ") || mLower.Contains("paint an ") || mLower.Contains("paint me ");

    /// <summary>
    /// User wants an image turned into a 3D model or mesh ("make this image 3D",
    /// "turn it into a 3D model", "export a GLB"). Kept ahead of image intent.
    /// </summary>
    public static bool MessageSuggests3DTools(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        var m = message.ToLowerInvariant().Trim();
        if (m is "3d" or "3-d" or "three d")
            return true;

        if (m.Contains("image to 3d") || m.Contains("image-to-3d"))
            return true;

        // Whole-word only and with an export/model context: pasted terminal logs often
        // contain "stl"/"glb" inside paths or ordinary words like "mostly"/"postlogin".
        if (Regex.IsMatch(m, @"\b(export|save|download|convert|turn|make|create|generate|render)\b[^.\n]{0,80}\b(glb|stl)\b")
            || Regex.IsMatch(m, @"\b(glb|stl)\b[^.\n]{0,40}\b(model|mesh|export|download)\b"))
            return true;

        var has3D = Regex.IsMatch(m, @"\b3[- ]?d\b")
                    || m.Contains("three-dimensional")
                    || m.Contains("three dimensional");

        if (!has3D)
        {
            return m.Contains("mesh")
                   && (m.Contains("model") || m.Contains("create") || m.Contains("make")
                       || m.Contains("generate") || m.Contains("reconstruct"));
        }

        // Creation asks such as "make a really cool 3D character" (not just fixed target phrases).
        if (Regex.IsMatch(m,
                @"\b(make|create|generate|build|turn|convert|render|reconstruct|design|draw|sculpt|model)\b[^.\n]{0,80}\b3[- ]?d\b[^.\n]{0,40}\b(character|model|mesh|object|scene|asset|figure|creature|person|avatar|statue|design|render)\b"))
            return true;

        // Target phrases, not a passing mention ("a note about 3D printing").
        return m.Contains("make it 3d") || m.Contains("make this 3d") || m.Contains("make that 3d")
               || m.Contains("make this image 3d") || m.Contains("make the image 3d")
               || m.Contains("make this picture 3d") || m.Contains("make the picture 3d")
               || m.Contains("turn it into 3d") || m.Contains("turn this into 3d")
               || m.Contains("turn that into 3d") || m.Contains("turn this image into 3d")
               || m.Contains("convert to 3d") || m.Contains("convert it to 3d")
               || m.Contains("convert this to 3d") || m.Contains("into a 3d model")
               || m.Contains("into 3d") || m.Contains("3d model of") || m.Contains("3d mesh of")
               || m.Contains("3d object of") || m.Contains("a 3d model") || m.Contains("a 3d mesh")
               || m.Contains("3d version of") || m.Contains("3d-ify") || m.Contains("3dify")
               || m.Contains("3d reconstruction")
               || (m.Contains("reconstruct") && m.Contains("3d"))
               || Regex.IsMatch(m, @"\b3[- ]?d\s+(this|the|my|that)\s+(image|picture|photo)");
    }

    /// <summary>
    /// User wants a spoken voiceover/narration clip generated from text ("text to speech",
    /// "voiceover", "generate an audio file that says …"). Keep this distinct from music/SFX.
    /// </summary>
    public static bool MessageSuggestsSpeechTools(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        var m = message.ToLowerInvariant().Trim();
        if (m.Contains("voice call") || m.Contains("voice mode") || m.Contains("voice chat")
            || m.Contains("voicemail") || m.Contains("voice message"))
            return false;

        if (m.Contains("text to speech") || m.Contains("text-to-speech") || m.Contains("tts")
            || m.Contains("voiceover") || m.Contains("voice over") || m.Contains("voice-over")
            || m.Contains("narrat") || m.Contains("voice clip") || m.Contains("voice recording")
            || m.Contains("spoken audio") || m.Contains("speech clip") || m.Contains("speech audio")
            || m.Contains("spoken clip"))
            return true;

        var audioWords = m.Contains("audio") || m.Contains("voice") || m.Contains("mp3")
                         || m.Contains("wav") || m.Contains("sound file");
        var speechVerbs = m.Contains("say ") || m.Contains("says ") || m.Contains("saying ")
                          || m.Contains("speak") || m.Contains("spoken") || m.Contains("read ")
                          || m.Contains("aloud");
        var createVerbs = m.Contains("generate") || m.Contains("create") || m.Contains("make")
                          || m.Contains("produce") || m.Contains("record") || m.Contains("turn ")
                          || m.Contains("convert") || m.Contains("use ") || m.Contains("with ");
        return audioWords && speechVerbs && createVerbs;
    }

    /// <summary>
    /// User wants new music or a sound effect generated ("make a song", "compose a jingle",
    /// "generate a sound effect"). HA playback ("play music") stays on HomeAssistant.
    /// </summary>
    public static bool MessageSuggestsAudioTools(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        var m = message.ToLowerInvariant().Trim();

        // Playback and volume commands belong to Home Assistant, not generation.
        if (m.Contains("volume") || m.Contains("louder") || m.Contains("quieter") || m.Contains("softer")
            || m.Contains("mute") || m.Contains("unmute") || m.Contains("pause") || m.Contains("resume")
            || m.Contains("playlist") || m.Contains("turn it up") || m.Contains("turn it down")
            || m.Contains("turn up the") || m.Contains("turn down the"))
            return false;

        // Narrative/report requests that merely mention music are not audio generation,
        // unless the request clearly targets a song/soundtrack.
        if ((m.Contains("poem") || m.Contains("essay") || m.Contains("story")
             || m.Contains("article") || m.Contains("report") || m.Contains("homework"))
            && !m.Contains("song") && !m.Contains("soundtrack") && !m.Contains("music track"))
            return false;

        // A spoken voiceover request that mentions "audio clip" is still speech, not music/SFX,
        // unless it explicitly asks for music or a sound effect too. Explicit speech phrasing
        // (TTS, voiceover, "audio file that says …") wins even when the quoted script mentions
        // words like "music generation".
        if (MessageSuggestsSpeechTools(m))
        {
            var explicitSpeech = m.Contains("audio file") || m.Contains("voiceover")
                || m.Contains("voice over") || m.Contains("voice-over")
                || m.Contains("text to speech") || m.Contains("text-to-speech") || m.Contains("tts")
                || m.Contains("narrat") || m.Contains("voice clip") || m.Contains("voice recording")
                || m.Contains("speech clip") || m.Contains("spoken audio");
            if (explicitSpeech)
                return false;
            if (!Regex.IsMatch(m, @"\b(song|music|soundtrack|jingle|melody|tune|beat|sound effect|sfx|foley|ambience|ambiance|soundscape)\b"))
                return false;
        }

        // Explicit sound-effect requests often omit a verb.
        if (m.StartsWith("sound effect of ") || m.StartsWith("sound effect for ")
            || m.Contains("sfx") || m.Contains("foley")
            || m.Contains("make the sound of") || m.Contains("create the sound of")
            || m.Contains("generate the sound of"))
            return true;

        var target = @"(?:song|music|soundtrack|jingle|melody|tune|beat|sound effect|sfx|ambience|ambiance|soundscape|audio clip|audio track|track)";
        var verb = @"(?:make|create|generate|compose|write|produce|give me|come up with)";
        return Regex.IsMatch(m, $@"\b{verb}\b(?:\s+\w+){{0,3}}\s+{target}\b");
    }

    /// <summary>
    /// User wants a new video/animation generated ("make a video", "animate this image").
    /// Plain playback and “video game/call” talk stay out.
    /// </summary>
    public static bool MessageSuggestsVideoTools(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        var m = message.ToLowerInvariant().Trim();

        if (m.Contains("video game") || m.Contains("video call") || m.Contains("video player")
            || m.Contains("video quality") || m.Contains("video settings") || m.Contains("video editing"))
            return false;

        if (MessageSuggestsImageToVideo(m))
            return true;

        if (m.StartsWith("video of ") || m.Contains(" video of ")
            || m.StartsWith("clip of ") || m.Contains(" clip of "))
            return true;

        var target = @"(?:video|clip|movie|animation)";
        var verb = @"(?:make|create|generate|produce|render)";
        return Regex.IsMatch(m, $@"\b{verb}\b(?:\s+\w+){{0,3}}\s+{target}\b");
    }

    /// <summary>Strong language for animating an existing image rather than text-to-video.</summary>
    public static bool MessageSuggestsImageToVideo(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        var m = message.ToLowerInvariant();
        return m.Contains("image to video") || m.Contains("image-to-video") || m.Contains("i2v")
               || m.Contains("animate this image") || m.Contains("animate the image")
               || m.Contains("animate that image") || m.Contains("animate this picture")
               || m.Contains("animate the picture") || m.Contains("animate this photo")
               || m.Contains("animate the photo") || m.Contains("animate it")
               || m.Contains("animate the latest image") || m.Contains("animate the attached image")
               || m.Contains("make this image move") || m.Contains("make the image move")
               || m.Contains("make it move") || m.Contains("make this move")
               || m.Contains("bring this image to life") || m.Contains("bring the image to life")
               || m.Contains("this image into a video") || m.Contains("the image into a video")
               || m.Contains("this image into a clip") || m.Contains("the image into a clip")
               || m.Contains("latest image into a video") || m.Contains("latest image into a clip")
               || m.Contains("from this image") || m.Contains("from the image")
               || m.Contains("from this photo") || m.Contains("from the photo")
               || m.Contains("from this picture") || m.Contains("from the picture")
               || m.Contains("use this image") || m.Contains("use the image")
               || m.Contains("use this photo") || m.Contains("use this picture")
               || m.Contains("into a video") || m.Contains("into a clip");
    }

    /// <summary>
    /// User wants a PDF document created/exported ("make a PDF", "export as pdf", ".pdf").
    /// </summary>
    public static bool MessageSuggestsPdfTools(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        var m = message.ToLowerInvariant();
        return m.Contains("pdf") || m.Contains(".pdf")
               || m.Contains("document library") || m.Contains("documents library")
               || m.Contains("save to documents") || m.Contains("saved documents");
    }

    public static bool MessageSuggestsGalleryTools(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        var m = message.ToLowerInvariant();
        return m.Contains("gallery") || m.Contains("album")
               || m.Contains("save to gallery") || m.Contains("save it to") || m.Contains("save that to")
               || m.Contains("save the image") || m.Contains("save this image") || m.Contains("save image")
               || m.Contains("save the picture") || m.Contains("save this picture")
               || m.Contains("add to gallery") || m.Contains("add to album")
               || m.Contains("put it in") && (m.Contains("gallery") || m.Contains("album"))
               || m.Contains("save to the") || m.Contains("save into");
    }

    /// <summary>
    /// User wants to create or inspect a local backup. Deliberately narrow so ordinary
    /// "back up a claim" or "restore my strength" language does not attach file tools.
    /// </summary>
    public static bool MessageSuggestsBackupTools(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        var m = message.ToLowerInvariant();
        if (m.Contains("backup") || m.Contains("back up") || m.Contains("backups"))
            return true;

        return (m.Contains("save a copy") || m.Contains("archive my"))
               && (m.Contains("notes") || m.Contains("notebook") || m.Contains("calendar") || m.Contains("data"));
    }

    /// <summary>
    /// User wants calendar list/add/update/delete or schedule language.
    /// </summary>
    public static bool MessageSuggestsCalendarTools(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        var m = message.ToLowerInvariant();

        if (m.Contains("calendar") || m.Contains("calendars")
            || m.Contains("schedule") || m.Contains("reschedule")
            || m.Contains("appointment") || m.Contains("meeting")
            || m.Contains("add an event") || m.Contains("add a event")
            || m.Contains("add event") || m.Contains("create an event") || m.Contains("create event")
            || m.Contains("book a") || m.Contains("put on my calendar")
            || m.Contains("add to my calendar") || m.Contains("add to the calendar")
            || m.Contains("add to calendar") || m.Contains("on my calendar")
            || m.Contains("to my calendar") || m.Contains("into my calendar")
            || m.Contains("repeating event") || m.Contains("recurring event")
            || m.Contains("what's on my") || m.Contains("whats on my")
            || m.Contains("what is on my") || m.Contains("am i free")
            || m.Contains("free on") || m.Contains("busy on")
            || m.Contains("list events") || m.Contains("show events")
            || m.Contains("delete the event") || m.Contains("cancel the event")
            || m.Contains("update the event") || m.Contains("move the event"))
            return true;

        // "every Wednesday" + add/play sports-style scheduling without saying "calendar"
        if ((m.Contains("every ") || m.Contains("each ") || m.Contains("repeating") || m.Contains("recurring"))
            && (m.Contains("wednesday") || m.Contains("monday") || m.Contains("tuesday")
                || m.Contains("thursday") || m.Contains("friday") || m.Contains("saturday")
                || m.Contains("sunday") || m.Contains("weekday") || m.Contains("week")))
        {
            if (m.Contains("add") || m.Contains("schedule") || m.Contains("create")
                || m.Contains("book") || m.Contains("set up") || m.Contains("setup")
                || m.Contains("put") || m.Contains("playing") || m.Contains("practice"))
                return true;
        }

        return false;
    }

    /// <summary>
    /// User wants notebook create/list or add/append note entries (text and/or images).
    /// </summary>
    public static bool MessageSuggestsNotesTools(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        var m = message.ToLowerInvariant();

        // Explicit notebook product language
        if (m.Contains("notebook") || m.Contains("notebooks")
            || m.Contains("list notebooks") || m.Contains("show notebooks")
            || m.Contains("create a notebook") || m.Contains("create notebook")
            || m.Contains("new notebook") || m.Contains("make a notebook")
            || m.Contains("list_note") || m.Contains("add_note") || m.Contains("append_to_note")
            || m.Contains("list_notebooks") || m.Contains("create_notebook")
            || m.Contains("search_notes") || m.Contains("search notes")
            || m.Contains("find in my notes") || m.Contains("look up in notes")
            || m.Contains("what did i write") || m.Contains("what did i note"))
            return true;

        // List / show entries (often omits the word "note" — e.g. "list entries in Travel Journal")
        if (m.Contains("list entries") || m.Contains("show entries") || m.Contains("list note entries")
            || m.Contains("show note entries") || m.Contains("entries in ")
            || m.Contains("note entries") || m.Contains("note entry")
            || m.Contains("notebook entries") || m.Contains("journal entries"))
            return true;

        // Append / update existing entry language
        // "append '…' to the latest one" (no "note"/"notebook" in the sentence)
        if (m.Contains("append ") || m.Contains("append to") || m.Contains("append '") || m.Contains("append \"")
            || m.Contains("to the latest one") || m.Contains("to the latest entry")
            || m.Contains("to the last one") || m.Contains("to the last entry")
            || m.Contains("to that entry") || m.Contains("to the entry")
            || m.Contains("update the entry") || m.Contains("edit the entry")
            || m.Contains("add to the latest") || m.Contains("add to the last")
            || m.Contains("update_note_entry") || m.Contains("save it back")
            || m.Contains("save back") || m.Contains("this note") || m.Contains("the note"))
            return true;

        // "journal" as notebook synonym only with action verbs (avoids "journal article")
        if (m.Contains("journal")
            && (m.Contains("list ") || m.Contains("show ") || m.Contains("add ") || m.Contains("create ")
                || m.Contains("append ") || m.Contains("save ") || m.Contains("write ") || m.Contains("put ")
                || m.Contains("entries") || m.Contains("entry") || m.Contains("my journal")))
            return true;

        // "notes" alone is noisy (e.g. "take note of that"); require action phrasing
        if (m.Contains("add to notes") || m.Contains("add to my notes") || m.Contains("add to the notes")
            || m.Contains("add to notebook") || m.Contains("add to my notebook")
            || m.Contains("add to a note") || m.Contains("add to the note")
            || m.Contains("save to notes") || m.Contains("save to my notes") || m.Contains("save to notebook")
            || m.Contains("save in notes") || m.Contains("save into notes") || m.Contains("save into notebook")
            || m.Contains("put in notes") || m.Contains("put into notes") || m.Contains("put in my notes")
            || m.Contains("put in notebook") || m.Contains("write in notes") || m.Contains("write to notes")
            || m.Contains("append to note") || m.Contains("append to the note") || m.Contains("append to my note")
            || m.Contains("add a note") || m.Contains("add note entry") || m.Contains("add an entry")
            || m.Contains("create a note") || m.Contains("create note") || m.Contains("new note entry")
            || m.Contains("add this to notes") || m.Contains("add that to notes")
            || m.Contains("add this to my notes") || m.Contains("add that to my notes")
            || m.Contains("add this image to notes") || m.Contains("add the image to notes")
            || m.Contains("add this image to my notes") || m.Contains("save image to notes")
            || m.Contains("save the image to notes") || m.Contains("save picture to notes")
            || m.Contains("into my notes") || m.Contains("in my notes") || m.Contains("to my notebook")
            || m.Contains("into my notebook") || m.Contains("in my notebook")
            || m.Contains("to my journal") || m.Contains("in my journal") || m.Contains("into my journal")
            || m.Contains("add to journal") || m.Contains("save to journal"))
            return true;

        // "add … to the Travel notebook" style without the word "notes"
        if ((m.Contains("notebook") || m.Contains("journal") || m.Contains(" note ") || m.Contains(" note.") || m.EndsWith(" note"))
            && (m.Contains("add ") || m.Contains("create ") || m.Contains("write ") || m.Contains("append ")
                || m.Contains("save ") || m.Contains("put ") || m.Contains("list ")))
            return true;

        return false;
    }

    /// <summary>
    /// Smart-home control language without requiring the HA wake word.
    /// Used by Rules (device intent). Deliberately conservative for media words
    /// ("mute", "volume", "cover", "switch", "speaker"): those appear constantly in
    /// video/audio editing, so they only count with house or device context.
    /// </summary>
    public static bool MessageSuggestsHomeAssistant(string message) =>
        MessageSuggestsHomeAssistant(message, deviceCatalog: null);

    /// <summary>
    /// Catalog-aware overload: matches the household's own device and area names from the
    /// cached Home Assistant summary, so "turn on the espresso machine" works without
    /// "espresso" being hardcoded.
    /// </summary>
    public static bool MessageSuggestsHomeAssistant(string message, string? deviceCatalog)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        var m = message.ToLowerInvariant();

        // Unambiguous devices and integrations.
        if (m.Contains("light") || m.Contains("lamp") || m.Contains("outlet") || m.Contains("plug")
            || m.Contains("thermostat") || m.Contains("climate") || m.Contains("hvac")
            || m.Contains("temperature set") || m.Contains("set temperature")
            || m.Contains("media player") || m.Contains("media_player")
            || m.Contains("blinds") || m.Contains("garage")
            || m.Contains("lock the") || m.Contains("unlock") || m.Contains("door lock")
            || m.Contains("vacuum") || m.Contains("activate scene") || m.Contains("scene ")
            || m.Contains("home assistant") || m.Contains("smart home")
            || m.Contains("avr") || m.Contains("receiver") || m.Contains("soundbar")
            || m.Contains("sound bar") || m.Contains("denon") || m.Contains("sonos")
            || m.Contains("yamaha") || m.Contains("heos") || m.Contains("chromecast"))
            return true;

        // Media-production wording wins over the ambiguous verbs below. A concise
        // "turn it off" still reaches the follow-up path (session state) instead.
        if (MessageLooksLikeMediaEditing(m))
            return false;

        // The household's own devices and areas (from the cached catalog).
        if (MessageMatchesCatalogDevice(m, deviceCatalog))
            return true;

        // Ambiguous words: require house/device context or an explicit media action.
        var ambiguous = m.Contains("switch") || m.Contains("cover")
                        || m.Contains("volume") || m.Contains("mute") || m.Contains("unmute")
                        || m.Contains("speaker") || m.Contains("stereo")
                        || ContainsWord(m, "tv");

        if (ambiguous)
        {
            if (MessageHasHouseContext(m)
                || m.Contains("turn on") || m.Contains("turn off")
                || m.Contains("turn up") || m.Contains("turn down")
                || m.Contains("play ") || m.Contains("pause ") || m.Contains("resume "))
                return true;

            return false;
        }

        // Play/pause/stop media on a house device.
        // "on the" / "on my" are not devices ("stop limits on the trade").
        if ((ContainsWord(m, "play") || ContainsWord(m, "pause") || ContainsWord(m, "resume") || ContainsWord(m, "stop"))
            && (m.Contains("music") || m.Contains("song") || m.Contains("media")
                || m.Contains("playback") || m.Contains("spotify") || m.Contains("plex")))
            return true;

        // Actions commonly paired with HA
        if ((m.Contains("turn on") || m.Contains("turn off") || m.Contains("turn the")
             || m.Contains("dim ") || m.Contains("brighten") || m.Contains("brightness")
             || m.Contains("set the") && (m.Contains("%") || m.Contains("percent") || m.Contains("color") || m.Contains("colour")))
            && MessageHasHouseContext(m))
            return true;

        if (m.Contains("brightness") || m.Contains("color to") || m.Contains("colour to")
            || m.Contains("purple") && (m.Contains("light") || m.Contains("lamp") || m.Contains("%")))
            return true;

        return false;
    }

    /// <summary>
    /// True when the message names one of the household's own devices or areas and contains
    /// a control verb. Data-driven, so it works for devices this app has never seen.
    /// </summary>
    private static bool MessageMatchesCatalogDevice(string m, string? deviceCatalog)
    {
        if (string.IsNullOrWhiteSpace(deviceCatalog) || !HasControlVerb(m))
            return false;

        var seen = 0;
        foreach (var raw in deviceCatalog.Split('\n'))
        {
            if (++seen > 400)
                break;

            var arrow = raw.IndexOf('→');
            if (arrow <= 0)
                continue;

            var label = raw[..arrow].Replace("•", " ").Trim();

            var area = "";
            var bracket = label.IndexOf('[');
            if (bracket > 0)
            {
                area = label[(bracket + 1)..].TrimEnd(']', ' ').Trim();
                label = label[..bracket].Trim();
            }

            var lowerLabel = label.ToLowerInvariant();
            if (lowerLabel.Length >= 4 && m.Contains(lowerLabel))
                return true;

            foreach (var token in lowerLabel.Split([' ', '-', '_', '/', ','], StringSplitOptions.RemoveEmptyEntries))
            {
                if (token.Length < 4 || GenericDeviceTokens.Contains(token))
                    continue;
                if (ContainsWord(m, token))
                    return true;
            }

            // Entity id object tokens catch devices whose friendly name is unrelated
            // ("Shopping List" is todo.shopping_list; "hall_hall" carries the room).
            var right = raw[(arrow + 1)..].Trim();
            var paren = right.IndexOf('(');
            if (paren > 0)
                right = right[..paren].Trim();
            var dot = right.IndexOf('.');
            var objectId = dot >= 0 ? right[(dot + 1)..] : right;
            foreach (var token in objectId.Split(['_', '-', '?'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (token.Length < 4 || GenericDeviceTokens.Contains(token))
                    continue;
                if (ContainsWord(m, token))
                    return true;
            }

            if (area.Length >= 4 && ContainsWord(m, area.ToLowerInvariant()))
                return true;
        }

        return false;
    }

    private static readonly string[] ControlVerbs =
    [
        "turn", "set", "dim", "brighten", "open", "close", "lock", "unlock", "toggle",
        "start", "stop", "play", "pause", "mute", "unmute", "activate", "run", "press",
        "raise", "lower", "increase", "decrease", "switch",
        "add", "remove", "append", "complete", "clear",
        "flash", "blink", "identify", "ring", "locate"
    ];

    /// <summary>Name words that are too generic to identify a device on their own.</summary>
    private static readonly HashSet<string> GenericDeviceTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "light", "lights", "lamp", "color", "colour", "theme", "device", "media", "player",
        "switch", "sensor", "button", "scene", "script", "identify", "restart", "remote",
        "cover", "vacuum", "number", "select", "todo", "group", "zone", "power", "state",
        "list", "item", "items"
    };

    private static bool HasControlVerb(string m) =>
        ControlVerbs.Any(v => ContainsWord(m, v));

    /// <summary>
    /// Room / house / device words that make an ambiguous verb a smart-home command.
    /// </summary>
    private static bool MessageHasHouseContext(string m) =>
        m.Contains("room") || m.Contains("kitchen") || m.Contains("living") || m.Contains("bedroom")
        || m.Contains("hallway") || m.Contains("office") || m.Contains("den") || m.Contains("bath")
        || m.Contains("ceiling") || m.Contains("fan") || m.Contains("bulb")
        || m.Contains("home") || m.Contains("house") || m.Contains("device")
        || m.Contains("avr") || m.Contains("denon") || m.Contains("sonos")
        || m.Contains("soundbar") || m.Contains("sound bar") || m.Contains("receiver")
        || m.Contains("speaker") || m.Contains("stereo") || m.Contains("chromecast")
        || ContainsWord(m, "tv");

    /// <summary>
    /// Video/audio editing context ("mute that section", "volume keyframes",
    /// "album cover", "switch to the next clip"). These must not be read as device
    /// commands; the wake word path is checked before this in the rules router.
    /// </summary>
    private static bool MessageLooksLikeMediaEditing(string m) =>
        m.Contains("timeline") || m.Contains("keyframe") || m.Contains("render")
        || m.Contains("subtitle") || m.Contains("footage") || m.Contains("export")
        || m.Contains("clip") || m.Contains("sequence") || m.Contains("codec")
        || m.Contains("framerate") || m.Contains("frame rate") || m.Contains("b-roll")
        || m.Contains("crossfade") || m.Contains("waveform") || m.Contains("audio track")
        || m.Contains("video track") || m.Contains("kdenlive") || m.Contains("davinci")
        || m.Contains("shotcut") || m.Contains("audacity") || m.Contains("premiere")
        || m.Contains("after effects");

    /// <summary>
    /// A short follow-up that refers to the active smart-home session, e.g.
    /// "turn it off", "make it brighter", "what color is it?". Deliberately narrow:
    /// messages that clearly need another tool are excluded so follow-up routing does
    /// not steal weather, notes, or calendar turns.
    /// </summary>
    public static bool MessageLooksLikeSmartHomeFollowUp(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        var m = message.ToLowerInvariant().Trim();

        if (MessageSuggestsNotesTools(m) || MessageSuggestsCalendarTools(m) ||
            MessageSuggestsGalleryTools(m) || MessageSuggestsPdfTools(m) ||
            MessageSuggestsImageTools(m) || MessageSuggests3DTools(m) || MessageSuggestsAudioTools(m) ||
            MessageSuggestsVideoTools(m) || MessageSuggestsUtilityTools(m) ||
            MessageSuggestsBackupTools(m) ||
            MessageSuggestsConnectorTools(m))
            return false;

        if (m.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 10)
            return false;

        return m.Contains("turn it") || m.Contains("turn that") ||
               m.Contains("switch it") || m.Contains("switch that") ||
               m.Contains("make it") || m.Contains("set it") ||
               m.Contains("dim it") || m.Contains("brighten it") ||
               m.Contains("what color") || m.Contains("how bright") ||
               m.Contains("is it on") || m.Contains("is it off") ||
               m.Contains("the light") || m.Contains("the lights") ||
               m.Contains("the volume") || m.Contains("the tv") ||
               m.Contains("the thermostat") || m.Contains("the blinds") ||
               m.Contains("the cover") || m.Contains("brighter") ||
               m.Contains("dimmer") || m.Contains("warmer") ||
               m.Contains("cooler") || m.Contains("again") ||
               m.Contains("same") || m == "on" || m == "off";
    }

    /// <summary>
    /// A clear request to change a house device, not just a question that mentions one.
    /// Used to avoid labeling "what's on TV?" as a disabled Home Assistant command.
    /// </summary>
    public static bool MessageLooksLikeHomeAssistantCommand(string message)
    {
        if (string.IsNullOrWhiteSpace(message) || !MessageSuggestsHomeAssistant(message))
            return false;

        var m = message.ToLowerInvariant();
        return m.Contains("turn ") || m.Contains("switch ") || m.Contains("set ") ||
               m.Contains("dim ") || m.Contains("brighten") || m.Contains("mute") ||
               m.Contains("unmute") || m.Contains("play ") || m.Contains("pause") ||
               m.Contains("resume") || m.Contains("stop ") || m.Contains("open ") ||
               m.Contains("close ") || m.Contains("lock") || m.Contains("unlock") ||
               m.Contains("activate ") || m.Contains("run ") || m.Contains("volume") ||
               m.Contains("temperature");
    }

    private static bool ContainsWord(string lowerMessage, string word) =>
        Regex.IsMatch(lowerMessage, $@"\b{Regex.Escape(word)}\b", RegexOptions.CultureInvariant);

    public static string? TryExtractAlbumName(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return null;

        var m = Regex.Match(
            message,
            @"(?:save|add|put|store|move)\s+(?:it|this|that|the\s+image|the\s+picture|them)?\s*" +
            @"(?:to|into|in)\s+(?:the\s+|my\s+)?[""']?([A-Za-z0-9][\w\s\-]{0,40}?)[""']?\s*(?:album|gallery)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (m.Success)
            return CleanAlbumExtract(m.Groups[1].Value);

        m = Regex.Match(
            message,
            @"(?:to|into|in)\s+(?:the\s+|my\s+)?[""']?([A-Za-z0-9][\w\s\-]{0,40}?)[""']?\s*(?:album|gallery)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (m.Success)
            return CleanAlbumExtract(m.Groups[1].Value);

        m = Regex.Match(
            message,
            @"(?:album|gallery)\s+(?:named|called)\s+[""']?([A-Za-z0-9][\w\s\-]{0,40}?)[""']?\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (m.Success)
            return CleanAlbumExtract(m.Groups[1].Value);

        m = Regex.Match(
            message,
            @"\b([A-Za-z0-9][\w\-]{0,30})\s+(?:album|gallery)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (m.Success)
            return CleanAlbumExtract(m.Groups[1].Value);

        return null;
    }

    private static string? CleanAlbumExtract(string raw)
    {
        var t = raw.Trim().Trim('"', '\'', ',', '.', '!');
        if (t.Length == 0 || t.Length > 48)
            return null;
        if (t.Equals("the", StringComparison.OrdinalIgnoreCase)
            || t.Equals("my", StringComparison.OrdinalIgnoreCase)
            || t.Equals("a", StringComparison.OrdinalIgnoreCase)
            || t.Equals("an", StringComparison.OrdinalIgnoreCase)
            || t.Equals("new", StringComparison.OrdinalIgnoreCase)
            || t.Equals("photo", StringComparison.OrdinalIgnoreCase)
            || t.Equals("image", StringComparison.OrdinalIgnoreCase)
            || t.Equals("picture", StringComparison.OrdinalIgnoreCase))
            return null;
        return t;
    }

    public static bool ContainsWakeWord(string message, string assistantName)
    {
        if (string.IsNullOrWhiteSpace(message) || string.IsNullOrWhiteSpace(assistantName))
            return false;

        var name = assistantName.Trim();
        if (name.Contains(' '))
            return message.Contains(name, StringComparison.OrdinalIgnoreCase);

        return WakeWordRegex(name).IsMatch(message);
    }

    private static Regex WakeWordRegex(string name)
    {
        var escaped = Regex.Escape(name);
        return new Regex($@"(?<!\w){escaped}(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
