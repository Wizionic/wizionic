namespace App.Core.Skills;

/// <summary>
/// Maps official <c>allowed-tools</c> tokens to Wizionic <see cref="IToolModule"/> names
/// and whether to include MCP / OpenAPI connector tools.
/// </summary>
public static class SkillToolResolver
{
    public sealed record Resolution(
        IReadOnlyList<string> Modules,
        bool IncludeMcp,
        IReadOnlyList<string> UnknownTokens);

    private static readonly Dictionary<string, string> TokenToModule = new(StringComparer.OrdinalIgnoreCase)
    {
        // Modules
        ["gallery"] = "Gallery",
        ["notes"] = "Notes",
        ["calendar"] = "Calendar",
        ["lemonade"] = "Lemonade",
        ["cloud"] = "Cloud",
        ["generate_image"] = "Cloud",
        ["edit_image"] = "Cloud",
        ["lemonade_generate_image"] = "Lemonade",
        ["lemonade_edit_image"] = "Lemonade",
        ["speech"] = "Speech",
        ["voiceover"] = "Speech",
        ["text_to_speech"] = "Speech",
        ["lemonade_text_to_speech"] = "Speech",
        ["lemonade3d"] = "Lemonade3D",
        ["lemonade-3d"] = "Lemonade3D",
        ["lemonade_generate_3d"] = "Lemonade3D",
        ["3d"] = "Lemonade3D",
        ["lemonadeaudio"] = "LemonadeAudio",
        ["lemonade-audio"] = "LemonadeAudio",
        ["lemonade_generate_music"] = "LemonadeAudio",
        ["lemonade_generate_sound_effect"] = "LemonadeAudio",
        ["generate_music"] = "LemonadeAudio",
        ["generate_sound_effect"] = "LemonadeAudio",
        ["music"] = "LemonadeAudio",
        ["sfx"] = "LemonadeAudio",
        ["lemonadevideo"] = "LemonadeVideo",
        ["lemonade-video"] = "LemonadeVideo",
        ["lemonade_generate_video"] = "LemonadeVideo",
        ["generate_video"] = "LemonadeVideo",
        ["video"] = "LemonadeVideo",
        ["animate"] = "LemonadeVideo",
        ["native"] = "Native",
        ["pdf"] = "Pdf",
        ["generate_pdf"] = "Pdf",
        ["save_pdf_to_library"] = "Pdf",
        ["list_library_documents"] = "Pdf",
        ["homeassistant"] = "HomeAssistant",
        ["home-assistant"] = "HomeAssistant",
        ["ha"] = "HomeAssistant",
        ["browser"] = "BrowserAgent",
        ["browseragent"] = "BrowserAgent",
        ["skills"] = "Skills",
        ["skill-edit"] = "Skills",
        ["record_skill_fact"] = "Skills",
        ["create_skill"] = "Skills",
        ["backup"] = "Backup",
        ["backup_now"] = "Backup",
        ["list_backups"] = "Backup",
        ["backup_status"] = "Backup",

        // Gallery functions
        ["list_gallery_albums"] = "Gallery",
        ["list_recent_chat_images"] = "Gallery",
        ["save_to_gallery"] = "Gallery",

        // Notes functions
        ["list_notebooks"] = "Notes",
        ["list_note_entries"] = "Notes",
        ["create_notebook"] = "Notes",
        ["add_note_entry"] = "Notes",
        ["append_to_note_entry"] = "Notes",
        ["update_note_entry"] = "Notes",
        ["add_note"] = "Notes",
        ["list_notes"] = "Notes",

        // Calendar functions
        ["list_calendars"] = "Calendar",
        ["list_events"] = "Calendar",
        ["add_calendar_event"] = "Calendar",
        ["update_calendar_event"] = "Calendar",
        ["delete_calendar_event"] = "Calendar",

        // Native
        ["search_web"] = "Native",
        ["summarize_url"] = "Native",
        ["get_time"] = "Native",
        ["calculate"] = "Native",
        ["get_current_weather"] = "Native",

        // HA (common tool names)
        ["listentities"] = "HomeAssistant",
        ["listlights"] = "HomeAssistant",
        ["controllight"] = "HomeAssistant",
        ["controlmediaplayer"] = "HomeAssistant",
        ["getentitystate"] = "HomeAssistant",
        ["callservice"] = "HomeAssistant",
        ["listservices"] = "HomeAssistant",
        ["processconversation"] = "HomeAssistant",
    };

    /// <summary>
    /// When allowed-tools is empty: all common client modules + MCP (flexible default).
    /// </summary>
    public static readonly string[] DefaultModules =
    [
        "Native", "Gallery", "Notes", "Calendar", "Cloud", "Lemonade", "Lemonade3D", "LemonadeAudio", "Speech", "LemonadeVideo", "Pdf", "HomeAssistant", "BrowserAgent"
    ];

    public static Resolution Resolve(string? allowedTools)
    {
        if (string.IsNullOrWhiteSpace(allowedTools))
            return new Resolution(DefaultModules, IncludeMcp: true, Array.Empty<string>());

        var modules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unknown = new List<string>();
        var includeMcp = false;

        foreach (var raw in allowedTools.Split(new[] { ' ', '\t', '\r', '\n', ',' },
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var token = raw.Trim();
            if (token is "*" or "all" or "mcp" or "MCP" or "connectors" or "oauth")
            {
                includeMcp = true;
                continue;
            }

            // GitHub (and other) OpenAPI connector tool names ride the MCP/connector bag.
            if (token.Equals("github", StringComparison.OrdinalIgnoreCase) ||
                token.StartsWith("github_", StringComparison.OrdinalIgnoreCase))
            {
                includeMcp = true;
                continue;
            }

            if (TokenToModule.TryGetValue(token, out var mod) ||
                TokenToModule.TryGetValue(token.Replace("-", ""), out mod))
            {
                modules.Add(mod);
                continue;
            }

            // Pascal/camel module names as-is
            if (token is "Gallery" or "Notes" or "Calendar" or "Cloud" or "Lemonade" or "Lemonade3D"
                or "LemonadeAudio" or "Speech" or "LemonadeVideo" or "Native" or "Pdf"
                or "HomeAssistant" or "BrowserAgent" or "Skills" or "Backup")
            {
                modules.Add(token);
                continue;
            }

            // Unknown → treat as MCP/connector tool name
            includeMcp = true;
            unknown.Add(token);
        }

        if (modules.Count == 0 && includeMcp)
            return new Resolution(Array.Empty<string>(), true, unknown);

        if (modules.Count == 0)
            return new Resolution(DefaultModules, IncludeMcp: true, unknown);

        return new Resolution(modules.ToList(), includeMcp, unknown);
    }

    /// <summary>Known tokens for the Skill Creator multi-select.</summary>
    public static IReadOnlyList<(string Token, string Label, string Group)> Catalog { get; } =
    [
        ("Gallery", "Gallery (all)", "Gallery"),
        ("list_gallery_albums", "list_gallery_albums", "Gallery"),
        ("save_to_gallery", "save_to_gallery", "Gallery"),
        ("list_recent_chat_images", "list_recent_chat_images", "Gallery"),
        ("Notes", "Notes (all)", "Notes"),
        ("list_notebooks", "list_notebooks", "Notes"),
        ("create_notebook", "create_notebook", "Notes"),
        ("add_note_entry", "add_note_entry", "Notes"),
        ("append_to_note_entry", "append_to_note_entry", "Notes"),
        ("update_note_entry", "update_note_entry", "Notes"),
        ("list_note_entries", "list_note_entries", "Notes"),
        ("Calendar", "Calendar (all)", "Calendar"),
        ("list_calendars", "list_calendars", "Calendar"),
        ("list_events", "list_events", "Calendar"),
        ("add_calendar_event", "add_calendar_event", "Calendar"),
        ("update_calendar_event", "update_calendar_event", "Calendar"),
        ("delete_calendar_event", "delete_calendar_event", "Calendar"),
        ("Cloud", "Cloud (generate/edit image)", "Cloud"),
        ("Lemonade", "Lemonade (local image generation/editing)", "Local AI"),
        ("Lemonade3D", "Lemonade 3D (image → GLB)", "Local AI"),
        ("lemonade_generate_3d", "lemonade_generate_3d", "Local AI"),
        ("LemonadeAudio", "Lemonade audio (music/SFX)", "Local AI"),
        ("lemonade_generate_music", "lemonade_generate_music", "Local AI"),
        ("lemonade_generate_sound_effect", "lemonade_generate_sound_effect", "Local AI"),
        ("Speech", "Speech (voiceover/narration)", "Audio"),
        ("text_to_speech", "text_to_speech", "Audio"),
        ("LemonadeVideo", "Lemonade video (text/image → video)", "Local AI"),
        ("lemonade_generate_video", "lemonade_generate_video", "Local AI"),
        ("Native", "Native (search, weather, time)", "Native"),
        ("search_web", "search_web", "Native"),
        ("get_current_weather", "get_current_weather", "Native"),
        ("Pdf", "Pdf (generate PDF documents)", "Pdf"),
        ("generate_pdf", "generate_pdf", "Pdf"),
        ("save_pdf_to_library", "save_pdf_to_library", "Pdf"),
        ("list_library_documents", "list_library_documents", "Pdf"),
        ("record_skill_fact", "record_skill_fact (propose skill facts)", "Skills"),
        ("create_skill", "create_skill (draft a new skill)", "Skills"),
        ("Backup", "Backup (save notes and calendar)", "Backup"),
        ("backup_now", "backup_now", "Backup"),
        ("list_backups", "list_backups", "Backup"),
        ("backup_status", "backup_status", "Backup"),
        ("HomeAssistant", "Home Assistant (all)", "Home Assistant"),
        ("ListEntities", "ListEntities", "Home Assistant"),
        ("ControlLight", "ControlLight", "Home Assistant"),
        ("CallService", "CallService", "Home Assistant"),
        ("BrowserAgent", "Embedded browser", "Browser"),
        ("MCP", "MCP + OAuth connectors (enabled)", "MCP"),
        ("github_get_user", "github_get_user", "GitHub"),
        ("github_list_repos", "github_list_repos", "GitHub"),
        ("github_list_issues", "github_list_issues", "GitHub"),
        ("github_create_issue", "github_create_issue", "GitHub"),
    ];
}
