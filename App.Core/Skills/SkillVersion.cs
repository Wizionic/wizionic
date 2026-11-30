using System.Text.Json.Serialization;

namespace App.Core.Skills;

/// <summary>Whether a running model may propose a change to a skill.</summary>
public static class SkillEditPolicy
{
    /// <summary>No proposals. Imported and seed skills default here.</summary>
    public const string Off = "off";

    /// <summary>Proposals are queued for the user to review. User-created skills default here.</summary>
    public const string Ask = "ask";

    public static string Normalize(string? value) =>
        string.Equals(value, Off, StringComparison.OrdinalIgnoreCase) ? Off : Ask;

    /// <summary>
    /// Existing records and old sync payloads have no policy. Treat them as read-only
    /// (Off) so a model cannot propose changes to an imported skill until the user opts in.
    /// </summary>
    public static string NormalizeLegacy(string? value) =>
        string.IsNullOrWhiteSpace(value) ? Off : Normalize(value);

    public static string Label(string? value) =>
        NormalizeLegacy(value) == Off ? "Off" : "Ask me";
}

/// <summary>Lifecycle of one skill version.</summary>
public static class SkillVersionStatus
{
    /// <summary>Proposed change waiting for the user. Exactly one version is live.</summary>
    public const string Pending = "pending";

    /// <summary>The version the router and runner use.</summary>
    public const string Live = "live";

    /// <summary>Previously live. Kept for comparison and restore.</summary>
    public const string Superseded = "superseded";

    /// <summary>User rejected the proposal.</summary>
    public const string Rejected = "rejected";
}

/// <summary>What kind of change a version represents.</summary>
public static class SkillChangeType
{
    public const string Fact = "fact";
    public const string Step = "step";
    public const string Guard = "guard";
    public const string Example = "example";
    public const string Note = "note";
    public const string Manual = "manual";
    public const string Restore = "restore";
}

/// <summary>
/// Immutable snapshot of a skill at one point in time. A skill name has many versions;
/// exactly one is <see cref="SkillVersionStatus.Live"/>.
/// </summary>
public sealed class SkillVersion
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>Stable skill identity (<see cref="SkillRecord.Id"/>).</summary>
    public string SkillId { get; set; } = "";
    /// <summary>Monotonic ordering key. Never reused, even if the label is edited.</summary>
    public int Revision { get; set; }
    /// <summary>Human-facing label from <c>metadata.version</c> (for example 1.0.1).</summary>
    public string VersionLabel { get; set; } = "1.0";
    public string Markdown { get; set; } = "";
    /// <summary><see cref="SkillVersionStatus"/>.</summary>
    public string Status { get; set; } = SkillVersionStatus.Pending;
    /// <summary><see cref="SkillChangeType"/>.</summary>
    public string ChangeType { get; set; } = SkillChangeType.Manual;
    public string ChangeSummary { get; set; } = "";
    /// <summary>Catalog model id that proposed the change. Empty for user edits.</summary>
    public string? ModelId { get; set; }
    /// <summary>manual | chat | workflow | a2a.</summary>
    public string? Source { get; set; }
    public string? RunLogId { get; set; }
    /// <summary>Short evidence the model cited (tool calls, entity state).</summary>
    public string? Evidence { get; set; }
    /// <summary>Revision this change was based on (0 for the first version).</summary>
    public int ParentRevision { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string? ReviewedBy { get; set; }
    public DateTimeOffset? ReviewedAtUtc { get; set; }

    [JsonIgnore]
    public bool IsLive => string.Equals(Status, SkillVersionStatus.Live, StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool IsPending => string.Equals(Status, SkillVersionStatus.Pending, StringComparison.OrdinalIgnoreCase);

    public SkillVersion Clone() => (SkillVersion)MemberwiseClone();
}

/// <summary>Local-only version history for skills. Only the live <see cref="SkillRecord"/> syncs.</summary>
public interface ISkillVersionStore
{
    Task LoadAsync(CancellationToken ct = default);
    IReadOnlyList<SkillVersion> List(string skillId);
    IReadOnlyList<SkillVersion> ListAll();
    SkillVersion? Get(string versionId);
    Task AddAsync(SkillVersion version, CancellationToken ct = default);
    Task UpdateAsync(SkillVersion version, CancellationToken ct = default);
    Task ReplaceAllAsync(IEnumerable<SkillVersion> versions, CancellationToken ct = default);
    event Action? Changed;
}

/// <summary>Result returned by the skill-authoring tool.</summary>
public sealed class SkillFactProposal
{
    public string Status { get; set; } = "pending";
    public string VersionLabel { get; set; } = "";
    public string VersionId { get; set; } = "";
    public string Message { get; set; } = "";
    public bool AlreadyPresent { get; set; }
}
