namespace App.Shared.Services.Skills;

/// <summary>
/// Prompts for turning a finished chat turn into a reviewed skill draft. Used by the
/// chat "Save as skill" menu action, so the user does not have to ask the model.
/// </summary>
public static class SkillSaveFromChatPrompts
{
    /// <summary>Model-facing instruction: return one JSON object, no prose.</summary>
    public static string BuildSystem() =>
        """
        You turn a completed chat turn into a reusable skill.

        Reply with ONLY one JSON object, no markdown fence, no prose:
        {"name":"lowercase-hyphenated","description":"what it does and when to use it",
         "body_markdown":"## Purpose\n...\n## Steps\n1. ...\n## Notes\n...",
         "allowed_tools":"Space separated module or tool names","trigger_phrases":"comma, separated",
         "reason":"one sentence"}

        Rules:
        - name: lowercase letters, digits, and hyphens, at most 64 characters.
        - description: under 1024 characters.
        - body_markdown: the complete SKILL.md body WITHOUT YAML frontmatter. Use ## Purpose,
          numbered ## Steps, and ## Notes where useful. Steps must be general procedure, not a
          transcript: "find the light with ListEntities" rather than "call light.turn_on on
          light.kitchen_ceiling". Keep user-specific values (entity ids, colors, room names) in
          examples, not in the steps.
        - allowed_tools: only tools that actually appear in the evidence, plus the module name if
          it is used (for example "HomeAssistant CallService ListEntities").
        - trigger_phrases: short phrases a user would type to invoke this skill.
        - If the evidence contains no tool call worth reusing, reply {"name":"","description":"",
          "body_markdown":"","allowed_tools":"","trigger_phrases":"","reason":"no repeatable workflow"}.
        """;

    /// <summary>The turn being converted: user request, final answer, and the tool trace.</summary>
    public static string BuildUser(string userMessage, string assistantMessage, string toolTrace)
    {
        var trace = Truncate(toolTrace, 6000);
        var answer = Truncate(assistantMessage, 2000);
        var request = Truncate(userMessage, 800);

        return $"""
            User request:
            {request}

            Assistant answer:
            {answer}

            Tool calls this turn (authoritative evidence):
            {(string.IsNullOrWhiteSpace(trace) ? "(none)" : trace)}
            """;
    }

    /// <summary>
    /// Improvement instruction: keep the skill's name and identity, fold in what this turn
    /// proved, and return the complete updated SKILL.md (not a diff).
    /// </summary>
    public static string BuildImproveSystem() =>
        """
        You improve an existing skill using the evidence of a completed chat turn.

        Reply with ONLY one JSON object, no markdown fence, no prose:
        {"name":"the existing skill name","description":"updated description",
         "body_markdown":"complete updated SKILL.md body","allowed_tools":"space separated",
         "trigger_phrases":"comma, separated","reason":"what changed and why"}

        Rules:
        - Keep the existing name exactly.
        - Return the COMPLETE body, not only the changed part. Preserve steps that are still
          correct; add or correct the ones this turn proved.
        - General procedure only: no entity ids, room names, or one-off values in the steps
          (those belong in examples).
        - allowed_tools: union of what the skill already lists and the tools actually used in
          this turn. Never add a tool the skill does not need.
        - If this turn teaches nothing new, reply {"name":"","description":"",
          "body_markdown":"","allowed_tools":"","trigger_phrases":"","reason":"no new procedure"}.
        """;

    public static string BuildImproveUser(string skillName, string currentMarkdown, string userMessage, string assistantMessage, string toolTrace)
    {
        var current = Truncate(currentMarkdown, 8000);
        var trace = Truncate(toolTrace, 6000);
        var answer = Truncate(assistantMessage, 2000);
        var request = Truncate(userMessage, 800);

        return $"""
            Existing skill '{skillName}':

            {current}

            This turn:
            User request:
            {request}

            Assistant answer:
            {answer}

            Tool calls this turn (authoritative evidence):
            {(string.IsNullOrWhiteSpace(trace) ? "(none)" : trace)}
            """;
    }

    private static string Truncate(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";
        var trimmed = text.Trim();
        return trimmed.Length <= max ? trimmed : trimmed[..max] + "…";
    }
}
