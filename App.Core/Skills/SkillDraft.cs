using System.Text.Json.Serialization;

namespace App.Core.Skills;

/// <summary>Lifecycle of a chat-created skill draft.</summary>
public static class SkillDraftStatus
{
    public const string Pending = "pending";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
}

/// <summary>
/// A complete SKILL.md proposed by a model. It is not a live skill until the user
/// reviews and approves it.
/// </summary>
public sealed class SkillDraft
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Markdown { get; set; } = "";
    public string Status { get; set; } = SkillDraftStatus.Pending;
    public string? ModelId { get; set; }
    /// <summary>chat | manual | workflow | a2a.</summary>
    public string? Source { get; set; }
    public string? RunLogId { get; set; }
    public string? Evidence { get; set; }
    /// <summary>When set, this draft improves an existing skill (by name/id) instead of creating one.</summary>
    public string? UpdatesSkill { get; set; }
    public string ChangeSummary { get; set; } = "New skill from chat";
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string? ReviewedBy { get; set; }
    public DateTimeOffset? ReviewedAtUtc { get; set; }

    [JsonIgnore]
    public bool IsPending => string.Equals(Status, SkillDraftStatus.Pending, StringComparison.OrdinalIgnoreCase);

    public SkillDraft Clone() => (SkillDraft)MemberwiseClone();
}

public interface ISkillDraftStore
{
    Task LoadAsync(CancellationToken ct = default);
    IReadOnlyList<SkillDraft> List();
    SkillDraft? Get(string id);
    Task AddAsync(SkillDraft draft, CancellationToken ct = default);
    Task UpdateAsync(SkillDraft draft, CancellationToken ct = default);
    Task ReplaceAllAsync(IEnumerable<SkillDraft> drafts, CancellationToken ct = default);
    event Action? Changed;
}

/// <summary>Structured input from the create_skill tool.</summary>
public sealed class SkillDraftRequest
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string BodyMarkdown { get; set; } = "";
    public string? AllowedTools { get; set; }
    public string? TriggerPhrases { get; set; }
    public string? Reason { get; set; }
    public string? Evidence { get; set; }
    public string? ModelId { get; set; }
    public string? Source { get; set; }
    public string? RunLogId { get; set; }
    /// <summary>Existing skill (name or id) to improve. Null creates a new skill.</summary>
    public string? Updates { get; set; }
}

/// <summary>Result returned by the create_skill tool.</summary>
public sealed class SkillDraftResult
{
    public string Status { get; set; } = "pending";
    public string DraftId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Message { get; set; } = "";
    public bool AlreadyPending { get; set; }
}
