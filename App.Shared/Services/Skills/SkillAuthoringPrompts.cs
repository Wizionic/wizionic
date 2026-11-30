namespace App.Shared.Services.Skills;

/// <summary>Prompt block for chat-initiated skill creation.</summary>
public static class SkillAuthoringPrompts
{
    public const string CreateToolName = "create_skill";

    public static string BuildCreate() =>
        $"""
        ## Creating a new skill
        When the user asks you to create, make, save, or turn a workflow into a new skill, call `{CreateToolName}` once with:
        - name: lowercase letters, numbers, and hyphens
        - description: what the skill does and when to use it
        - body_markdown: the complete skill body (`## Purpose`, numbered `## Steps`, `## Examples`, `## Notes` as needed)
        - allowed_tools: space-separated tools/modules the skill needs
        - trigger_phrases: optional
        - reason: one sentence
        - evidence: the tool calls or steps that proved the workflow
        The draft is reviewed in Tools → Skills → Drafts. Do not claim the skill exists until the user creates it.
        """;
}
