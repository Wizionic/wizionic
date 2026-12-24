namespace App.Core.Memory;

public static class MemoryKinds
{
    public const string Profile = "profile";
    public const string Preference = "preference";
    public const string Instruction = "instruction";
    public const string Person = "person";
    public const string Project = "project";
    public const string Goal = "goal";
    public const string Event = "event";
    public const string Fact = "fact";
    public const string Correction = "correction";

    public static readonly string[] All =
    [
        Profile, Preference, Instruction, Person, Project, Goal, Event, Fact, Correction
    ];

    public static string Normalize(string? kind)
    {
        var k = (kind ?? "").Trim().ToLowerInvariant();
        return All.Contains(k) ? k : Fact;
    }

    public static string Label(string? kind) => Normalize(kind) switch
    {
        Profile => "Profile",
        Preference => "Preference",
        Instruction => "Instruction",
        Person => "Person",
        Project => "Project",
        Goal => "Goal",
        Event => "Event",
        Correction => "Correction",
        _ => "Fact"
    };

    public static string GroupLabel(string? kind) => Normalize(kind) switch
    {
        Profile => "Profile",
        Preference => "Preferences",
        Instruction => "Response preferences",
        Person => "People",
        Project => "Projects",
        Goal => "Goals",
        Event => "Events and dates",
        Correction => "Corrections",
        _ => "Facts"
    };
}

public static class MemoryScopes
{
    public const string Global = "global";

    public static string Normalize(string? scope)
    {
        var s = (scope ?? "").Trim();
        if (s.StartsWith("proj:", StringComparison.OrdinalIgnoreCase) && s.Length == 37)
        {
            var hex = s[5..];
            if (hex.All(Uri.IsHexDigit)) return "proj:" + hex.ToLowerInvariant();
        }
        return Global;
    }

    /// <summary>True when the entry is global or belongs to the active project.</summary>
    public static bool InScope(string? entryScope, string? activeProject) =>
        InScope(entryScope, activeProject, useAccountMemory: true);

    /// <summary>
    /// Project chats can opt out of account memories. When off, global entries are excluded
    /// while project-scoped entries for that project remain available.
    /// </summary>
    public static bool InScope(string? entryScope, string? activeProject, bool useAccountMemory)
    {
        var scope = Normalize(entryScope);
        if (scope == Global) return useAccountMemory;
        return !string.IsNullOrWhiteSpace(activeProject) &&
               string.Equals(scope, Normalize(activeProject), StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsProjectScope(string? scope) =>
        Normalize(scope).StartsWith("proj:", StringComparison.Ordinal);
}

public static class MemoryOrigins
{
    public const string Manual = "manual";
    public const string Auto = "auto";
    public const string Import = "import";

    public static string Normalize(string? origin)
    {
        var o = (origin ?? "").Trim().ToLowerInvariant();
        return o is Auto or Import ? o : Manual;
    }
}

public static class MemoryStatuses
{
    public const string Active = "active";
    public const string Superseded = "superseded";
    public const string Archived = "archived";
}

public static class MemoryIds
{
    public const string Prefix = "mem:";

    public static string NewId() => Prefix + Guid.NewGuid().ToString("N");

    public static bool IsMemoryId(string? id) =>
        id is { Length: 36 } &&
        id.StartsWith(Prefix, StringComparison.Ordinal) &&
        id[4..].All(Uri.IsHexDigit);
}

/// <summary>
/// One user-controlled memory. The record is encrypted at rest and synchronized as an
/// independent encrypted record (not as part of the settings blob).
/// </summary>
public sealed record MemoryEntry
{
    public string Id { get; init; } = "";
    public string Scope { get; init; } = MemoryScopes.Global;
    public string Kind { get; init; } = MemoryKinds.Fact;
    public string Text { get; init; } = "";
    public string Status { get; init; } = MemoryStatuses.Active;
    public bool Pinned { get; init; }
    public bool Sensitive { get; init; }
    public string Origin { get; init; } = MemoryOrigins.Manual;
    public string? SubjectKey { get; init; }
    public string? SourceConversationId { get; init; }
    public string? SourceMessageId { get; init; }
    public string? SourceExcerpt { get; init; }
    public string? ExtractorModelId { get; init; }
    public double? Confidence { get; init; }
    public DateTime? ValidUntilUtc { get; init; }
    public string? SupersedesId { get; init; }
    public string? SupersededById { get; init; }
    public string[]? ConsolidatedFromIds { get; init; }
    public string? ConsolidationAction { get; init; }
    public string? ConsolidationRunId { get; init; }
    public string? ConsolidationReason { get; init; }
    public string? ConsolidatorModelId { get; init; }
    public DateTime? ConsolidatedAtUtc { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime UpdatedAtUtc { get; init; }
}

/// <summary>Derived, encrypted vector cache. Never exported; rebuilt when the embedding model changes.</summary>
public sealed record MemoryVector(
    string ModelId,
    string TextHash,
    float[] Vector,
    DateTime UpdatedAtUtc);

/// <summary>Recorded on an assistant message for the "used memories" chips (ids + hashes, no copied text).</summary>
public sealed record MemoryPromptRef(string Id, bool Pinned, string TextHash);

public sealed record MemoryPromptResult(
    string Block,
    int CoreCount,
    int RetrievedCount,
    IReadOnlyList<MemoryPromptRef>? UsedEntries = null)
{
    public static readonly MemoryPromptResult Empty = new("", 0, 0, Array.Empty<MemoryPromptRef>());
    public bool HasAny => CoreCount + RetrievedCount > 0;
    public IReadOnlyList<MemoryPromptRef> Used => UsedEntries ?? Array.Empty<MemoryPromptRef>();
}

public sealed record MemoryScopeOption(string Id, string Label);

public sealed class MemorySettings
{
    /// <summary>Off by default. When on, completed chats may propose new memories using the active chat model.</summary>
    public bool AutoCollect { get; set; }

    /// <summary>Use pinned and retrieved memories in chats. On by default so manual memories work.</summary>
    public bool UseInChat { get; set; } = true;

    /// <summary>Allow storing/using sensitive topics (health, beliefs, etc.). Off by default.</summary>
    public bool IncludeSensitive { get; set; }

    /// <summary>Off by default. When on, related memories may be merged/superseded automatically (at most once a day).</summary>
    public bool ConsolidateAutomatically { get; set; }

    /// <summary>Local throttle timestamp for automatic consolidation.</summary>
    public DateTime? LastConsolidationAtUtc { get; set; }

    public MemorySettings Clone() => new()
    {
        AutoCollect = AutoCollect,
        UseInChat = UseInChat,
        IncludeSensitive = IncludeSensitive,
        ConsolidateAutomatically = ConsolidateAutomatically,
        LastConsolidationAtUtc = LastConsolidationAtUtc
    };
}

public sealed record MemoryImportEntry(
    string Text,
    string Kind = MemoryKinds.Fact,
    string Scope = MemoryScopes.Global,
    bool Pinned = false,
    bool Sensitive = false,
    DateTime? CreatedAtUtc = null);

public sealed class MemoryExportFile
{
    public string Format { get; set; } = "wizionic.memories";
    public int Version { get; set; } = 1;
    public DateTime ExportedAtUtc { get; set; }
    public List<MemoryExportEntry> Entries { get; set; } = new();
}

public sealed class MemoryExportEntry
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = MemoryKinds.Fact;
    public string Scope { get; set; } = MemoryScopes.Global;
    public string Text { get; set; } = "";
    public bool Pinned { get; set; }
    public bool Sensitive { get; set; }
    public string Origin { get; set; } = MemoryOrigins.Manual;
    public string? SubjectKey { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public DateTime? ValidUntilUtc { get; set; }
    public string? SourceConversationId { get; set; }
    public string? ExtractorModelId { get; set; }
}

/// <summary>A single add/update operation proposed by the automatic memory extractor.</summary>
public sealed record MemoryExtractionOperation(
    string Op,
    string? Id,
    string Kind,
    string Text,
    string? SubjectKey = null,
    bool Sensitive = false,
    double Confidence = 0.7,
    string? Quote = null,
    DateTime? ValidUntilUtc = null);

/// <summary>A raw merge/supersede/flag proposal returned by the consolidation model.</summary>
public sealed record MemoryConsolidationOperation(
    string Op,
    string[] Ids,
    string Text,
    string Kind,
    string? SubjectKey,
    string? Reason);

/// <summary>A validated merge/supersede that can be applied to active source entries.</summary>
public sealed record MemoryConsolidationPlan(
    string Op,
    IReadOnlyList<MemoryEntry> Entries,
    string Text,
    string Kind,
    string? SubjectKey,
    string? Reason);

public sealed record MemoryConsolidationValidation(
    List<MemoryConsolidationPlan> Plans,
    int Flagged);

public sealed record MemoryConsolidationOutcome(
    string RunId,
    int GroupsExamined,
    int Merged,
    int Superseded,
    int Flagged,
    string? ModelId,
    string Summary)
{
    public static readonly MemoryConsolidationOutcome Skipped = new("", 0, 0, 0, 0, null, "");
    public int Changes => Merged + Superseded;
    public bool HasChanges => Changes > 0;
}

public interface IMemoryConsolidationService
{
    /// <summary>Run a user-requested consolidation. Throws on missing model/provider errors.</summary>
    Task<MemoryConsolidationOutcome> ConsolidateAsync(string modelId, CancellationToken ct = default);

    /// <summary>Opt-in automatic run; throttled, prefilters locally, and never throws.</summary>
    Task<MemoryConsolidationOutcome> MaybeAutoConsolidateAsync(string? modelId, CancellationToken ct = default);

    /// <summary>Undo the newest consolidation run. Returns restored source-entry count.</summary>
    Task<int> UndoLastConsolidationAsync(CancellationToken ct = default);
}

public interface IMemoryStore
{
    event Action? Changed;

    Task<List<MemoryEntry>> LoadAsync(CancellationToken ct = default);
    Task<MemoryEntry?> GetAsync(string id, CancellationToken ct = default);
    Task SaveAsync(MemoryEntry entry, CancellationToken ct = default);
    Task DeleteAsync(string id, CancellationToken ct = default);
    Task<MemoryVector?> LoadVectorAsync(string memoryId, CancellationToken ct = default);
    Task SaveVectorAsync(string memoryId, MemoryVector vector, CancellationToken ct = default);
}

public interface IMemoryService
{
    event Action? Changed;

    MemorySettings GetSettings();
    Task SaveSettingsAsync(MemorySettings settings, CancellationToken ct = default);
    Task<List<MemoryEntry>> LoadAsync(CancellationToken ct = default);

    Task<MemoryEntry> AddAsync(
        string text,
        string kind = MemoryKinds.Fact,
        string scope = MemoryScopes.Global,
        bool pinned = false,
        bool sensitive = false,
        string origin = MemoryOrigins.Manual,
        CancellationToken ct = default,
        string? sourceConversationId = null,
        string? sourceMessageId = null,
        string? sourceExcerpt = null,
        string? extractorModelId = null,
        string? subjectKey = null,
        double? confidence = null,
        DateTime? validUntilUtc = null);

    Task UpdateAsync(
        string id,
        string text,
        string kind,
        string scope,
        bool pinned,
        bool sensitive,
        CancellationToken ct = default);

    Task DeleteAsync(string id, CancellationToken ct = default);
    Task DeleteAllAsync(CancellationToken ct = default);
    Task<List<MemoryScopeOption>> GetScopeOptionsAsync(CancellationToken ct = default);
    Task<MemoryPromptResult> BuildPromptBlockAsync(string query, string? conversationId, CancellationToken ct = default);
    Task<string> ExportMarkdownAsync(bool includeSensitive = false, CancellationToken ct = default);
    Task<string> ExportJsonAsync(bool includeSensitive = false, CancellationToken ct = default);
    Task<int> ImportAsync(string content, CancellationToken ct = default);
}
