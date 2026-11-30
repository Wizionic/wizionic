using System.ComponentModel;
using App.Core.Skills;
using App.Core.Tools;
using App.Shared.Services.Skills;
using Microsoft.Extensions.AI;

namespace App.Shared.Services.Tools;

/// <summary>
/// Lets a running model propose a verified fact for the current skill, or draft a
/// completely new skill for review. Nothing becomes live without the user approving it.
/// </summary>
public sealed class SkillAuthoringToolModule : IToolModule
{
    public const string CreateSkillToolName = "create_skill";

    private readonly SkillVersionService _versions;
    private readonly SkillDraftService _drafts;
    private readonly IToolConversationContext _convo;
    private readonly IToolExecutionTrace _trace;

    public SkillAuthoringToolModule(
        SkillVersionService versions,
        SkillDraftService drafts,
        IToolConversationContext convo,
        IToolExecutionTrace trace)
    {
        _versions = versions ?? throw new ArgumentNullException(nameof(versions));
        _drafts = drafts ?? throw new ArgumentNullException(nameof(drafts));
        _convo = convo ?? throw new ArgumentNullException(nameof(convo));
        _trace = trace ?? throw new ArgumentNullException(nameof(trace));
    }

    public string ModuleName => "Skills";

    public bool IsAvailable => true;

    public IReadOnlyList<AITool> GetTools() =>
    [
        AIFunctionFactory.Create(RecordSkillFactAsync,
            new AIFunctionFactoryOptions
            {
                Name = SkillImprovementPrompts.ToolName,
                Description =
                    "Record one verified fact about a device, entity, or service in the current skill " +
                    "so the next run is smoother. Use only after a tool call proved the fact " +
                    "(a failed call followed by a working one, or a read-back state). " +
                    "The user reviews the proposal before it becomes live. " +
                    "Do not use for style edits, new tools, renames, or guesses."
            }),
        AIFunctionFactory.Create(CreateSkillAsync,
            new AIFunctionFactoryOptions
            {
                Name = CreateSkillToolName,
                Description =
                    "Draft a completely new skill from the user's request or from a workflow they just completed. " +
                    "Provide a complete SKILL.md body, allowed tools, and one sentence of evidence. " +
                    "The draft is reviewed in Tools → Skills → Drafts; nothing is added until the user creates it. " +
                    "Use when the user says create/make/save this as a skill."
            })
    ];

    private async Task<string> RecordSkillFactAsync(
        [Description("The verified fact, one or two sentences. Example: Kelvin range is 1500K–9000K; use color_temp_kelvin.")]
        string fact,
        [Description("The tool call evidence that proves it. Example: CallService(color_temp=6500) succeeded but state stayed 2700K; CallService(color_temp_kelvin=6500) held.")]
        string evidence)
    {
        var ctx = SkillExecutionContext.Current;
        if (ctx is null || string.IsNullOrWhiteSpace(ctx.SkillId))
            return "No skill is running. Facts can only be recorded during a skill run.";

        if (string.Equals(
                SkillEditPolicy.NormalizeLegacy(ctx.EditPolicy),
                SkillEditPolicy.Off,
                StringComparison.OrdinalIgnoreCase))
        {
            return "Self-improvement is off for this skill. Turn it on from the skill card in Tools → Skills.";
        }

        if (string.IsNullOrWhiteSpace(fact) || fact.Trim().Length < 8)
            return "A fact is required (one or two sentences).";

        if (string.IsNullOrWhiteSpace(evidence))
            return "Evidence is required: cite the tool call that proved the fact.";

        if (ctx.ProposalCount >= 1)
            return "Already proposed a fact this run. Stop and let the user review it.";

        try
        {
            var proposal = await _versions.ProposeFactAsync(
                ctx.SkillId,
                fact,
                evidence,
                ctx.ModelId,
                ctx.Source,
                ctx.RunLogId);

            if (proposal.AlreadyPresent)
                return proposal.Message;

            if (string.Equals(proposal.Status, "pending", StringComparison.OrdinalIgnoreCase))
            {
                ctx.ProposalCount++;
                _trace.Record(
                    $"📝 Proposed skill fact v{proposal.VersionLabel} — review in Tools → Skills");
            }

            return proposal.Message;
        }
        catch (Exception ex)
        {
            return "Could not propose the fact: " + ex.Message;
        }
    }

    private async Task<string> CreateSkillAsync(
        [Description("Lowercase hyphenated skill name, 1–64 characters. Example: kitchen-light-on-preserve.")]
        string name,
        [Description("What the skill does and when to use it. Keep it under 1024 characters.")]
        string description,
        [Description("The complete SKILL.md body with ## Purpose, ## Steps, ## Examples, ## Notes as needed. Do not include YAML frontmatter.")]
        string body_markdown,
        [Description("Space-separated tools/modules the skill needs. Example: HomeAssistant CallService GetEntityState.")]
        string allowed_tools,
        [Description("Optional trigger phrases, comma-separated.")]
        string trigger_phrases,
        [Description("One sentence explaining why this skill is being created.")]
        string reason,
        [Description("The tool calls or steps that proved the workflow.")]
        string evidence)
    {
        try
        {
            var result = await _drafts.ProposeAsync(new SkillDraftRequest
            {
                Name = name,
                Description = description,
                BodyMarkdown = body_markdown,
                AllowedTools = allowed_tools,
                TriggerPhrases = trigger_phrases,
                Reason = reason,
                Evidence = evidence,
                ModelId = _convo.ModelId,
                Source = _convo.Source,
                RunLogId = _convo.RunLogId
            });

            if (string.Equals(result.Status, "pending", StringComparison.OrdinalIgnoreCase) &&
                !result.AlreadyPending)
            {
                _trace.Record($"📝 Draft skill '{result.Name}' — review in Tools → Skills → Drafts");
            }

            return result.Message;
        }
        catch (Exception ex)
        {
            return "Could not create the skill draft: " + ex.Message;
        }
    }
}
