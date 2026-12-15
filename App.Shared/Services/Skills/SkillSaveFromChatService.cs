using System.Text.Json;
using App.Core.Skills;
using Microsoft.Extensions.AI;

namespace App.Shared.Services.Skills;

/// <summary>Outcome of turning a chat turn into a skill draft.</summary>
public sealed record SkillSaveResult(
    bool Ok,
    string Message,
    string? DraftName = null,
    string? DraftId = null);

/// <summary>
/// Takes the finished turn (user request, answer, tool trace) and proposes a skill draft
/// for review in Tools → Skills → Drafts. Never enables anything on its own.
/// </summary>
public sealed class SkillSaveFromChatService
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    private readonly ChatModelCatalogService _catalog;
    private readonly SkillDraftService _drafts;
    private readonly ISkillStore _skills;

    public SkillSaveFromChatService(
        ChatModelCatalogService catalog,
        SkillDraftService drafts,
        ISkillStore skills)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _drafts = drafts ?? throw new ArgumentNullException(nameof(drafts));
        _skills = skills ?? throw new ArgumentNullException(nameof(skills));
    }

    public async Task<SkillSaveResult> SaveAsync(
        string modelId,
        string userMessage,
        string assistantMessage,
        string toolTrace,
        string? conversationId = null,
        CancellationToken ct = default) =>
        await SaveAsync(modelId, userMessage, assistantMessage, toolTrace, conversationId, improveSkill: null, ct);

    /// <param name="improveSkill">
    /// Existing skill name/id to improve. Null drafts a new skill.
    /// </param>
    public async Task<SkillSaveResult> SaveAsync(
        string modelId,
        string userMessage,
        string assistantMessage,
        string toolTrace,
        string? conversationId,
        string? improveSkill,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(modelId))
            return new SkillSaveResult(false, "Choose a chat model first.");
        if (string.IsNullOrWhiteSpace(toolTrace))
            return new SkillSaveResult(false, "This reply has no tool calls, so there is no workflow to save.");
        if (string.IsNullOrWhiteSpace(userMessage))
            return new SkillSaveResult(false, "The user request for this turn was not found.");

        SkillRecord? target = null;
        if (!string.IsNullOrWhiteSpace(improveSkill))
        {
            await _skills.LoadAsync(ct);
            target = _skills.Get(improveSkill.Trim());
            if (target is null)
                return new SkillSaveResult(false, $"The skill '{improveSkill}' was not found.");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(DefaultTimeout);

        string text;
        try
        {
            var client = _catalog.GetChatClientForModel(modelId);
            var messages = new List<ChatMessage>
            {
                new(ChatRole.System, target is null
                    ? SkillSaveFromChatPrompts.BuildSystem()
                    : SkillSaveFromChatPrompts.BuildImproveSystem()),
                new(ChatRole.User, target is null
                    ? SkillSaveFromChatPrompts.BuildUser(userMessage, assistantMessage, toolTrace)
                    : SkillSaveFromChatPrompts.BuildImproveUser(
                        target.Name, target.Markdown, userMessage, assistantMessage, toolTrace))
            };
            var options = new ChatOptions
            {
                MaxOutputTokens = 1500,
                Temperature = 0
            };
            var response = await client.GetResponseAsync(messages, options, timeoutCts.Token);
            text = ExtractText(response);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new SkillSaveResult(false, "The model took too long to draft the skill. Try again.");
        }
        catch (Exception ex)
        {
            return new SkillSaveResult(false, "Could not draft the skill: " + ex.Message);
        }

        var proposal = TryParse(text);
        if (proposal is null)
            return new SkillSaveResult(false, string.IsNullOrWhiteSpace(text)
                ? "The model returned an empty draft."
                : "The model's draft was not readable JSON. Try again.");

        if (string.IsNullOrWhiteSpace(proposal.Name))
            return new SkillSaveResult(false, target is null
                ? "No repeatable workflow found in this turn."
                : "This turn teaches the skill nothing new.");

        var result = await _drafts.ProposeAsync(new SkillDraftRequest
        {
            Name = target?.Name ?? proposal.Name,
            Description = proposal.Description,
            BodyMarkdown = proposal.BodyMarkdown,
            AllowedTools = proposal.AllowedTools,
            TriggerPhrases = proposal.TriggerPhrases,
            Reason = string.IsNullOrWhiteSpace(proposal.Reason)
                ? (target is null ? "Saved from chat" : "Improved from chat")
                : proposal.Reason,
            Evidence = toolTrace,
            ModelId = modelId,
            Source = conversationId,
            Updates = target?.Name
        }, ct);

        if (string.Equals(result.Status, "pending", StringComparison.OrdinalIgnoreCase))
        {
            return new SkillSaveResult(
                true,
                target is null
                    ? $"Draft '{result.Name}' saved. Review it in Tools → Skills → Drafts."
                    : $"Improvement draft for '{result.Name}' saved. Review it in Tools → Skills → Drafts.",
                result.Name,
                result.DraftId);
        }

        return new SkillSaveResult(false, result.Message ?? "The draft could not be saved.");
    }

    private sealed record Proposal(
        string Name,
        string Description,
        string BodyMarkdown,
        string AllowedTools,
        string TriggerPhrases,
        string Reason);

    private static Proposal? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var json = ExtractJsonObject(text);
        if (json is null)
            return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string Read(string name) =>
                root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
                    ? el.GetString() ?? ""
                    : "";

            return new Proposal(
                Read("name"),
                Read("description"),
                Read("body_markdown"),
                Read("allowed_tools"),
                Read("trigger_phrases"),
                Read("reason"));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>First balanced JSON object, tolerating a fenced block or leading prose.</summary>
    private static string? ExtractJsonObject(string text)
    {
        var start = text.IndexOf('{');
        if (start < 0)
            return null;

        var depth = 0;
        var inString = false;
        var escape = false;
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (escape) escape = false;
                else if (c == '\\') escape = true;
                else if (c == '"') inString = false;
                continue;
            }

            if (c == '"') inString = true;
            else if (c == '{') depth++;
            else if (c == '}')
            {
                depth--;
                if (depth == 0)
                    return text[start..(i + 1)];
            }
        }

        return null;
    }

    private static string ExtractText(ChatResponse response)
    {
        if (!string.IsNullOrWhiteSpace(response.Text))
            return response.Text;

        var parts = new List<string>();
        foreach (var message in response.Messages)
        {
            foreach (var content in message.Contents)
            {
                if (content is TextContent tc && !string.IsNullOrWhiteSpace(tc.Text))
                    parts.Add(tc.Text);
            }
        }

        return string.Join("\n", parts).Trim();
    }
}
