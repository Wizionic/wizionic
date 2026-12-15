using App.Core.Skills;

namespace App.Shared.Services.Skills;

/// <summary>
/// Creates and approves chat-authored skill drafts. Approval is the only path that
/// adds a live skill, and it creates the first version with the drafting model recorded.
/// </summary>
public sealed class SkillDraftService
{
    private const int MaxDrafts = 50;

    private readonly ISkillStore _skills;
    private readonly ISkillDraftStore _drafts;
    private readonly ISkillVersionStore _versions;
    private readonly SkillVersionService _versionService;
    private readonly ISkillEditPolicyStore _policies;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SkillDraftService(
        ISkillStore skills,
        ISkillDraftStore drafts,
        ISkillVersionStore versions,
        SkillVersionService versionService,
        ISkillEditPolicyStore policies)
    {
        _skills = skills ?? throw new ArgumentNullException(nameof(skills));
        _drafts = drafts ?? throw new ArgumentNullException(nameof(drafts));
        _versions = versions ?? throw new ArgumentNullException(nameof(versions));
        _versionService = versionService ?? throw new ArgumentNullException(nameof(versionService));
        _policies = policies ?? throw new ArgumentNullException(nameof(policies));
    }

    public async Task<IReadOnlyList<SkillDraft>> ListAsync(CancellationToken ct = default)
    {
        await _drafts.LoadAsync(ct);
        return _drafts.List();
    }

    public async Task<SkillDraftResult> ProposeAsync(
        SkillDraftRequest request,
        CancellationToken ct = default)
    {
        if (request is null)
            return Fail("Draft request was empty.");

        await _gate.WaitAsync(ct);
        try
        {
            await _skills.LoadAsync(ct);
            await _drafts.LoadAsync(ct);

            // "Improve" targets an existing skill: keep its name so approval updates that
            // record instead of creating a second one.
            var updates = string.IsNullOrWhiteSpace(request.Updates)
                ? null
                : request.Updates.Trim();
            SkillRecord? target = null;
            if (updates is not null)
            {
                target = _skills.Get(updates);
                if (target is null)
                {
                    return new SkillDraftResult
                    {
                        Status = "missing",
                        Name = updates,
                        Message = $"The skill '{updates}' no longer exists, so it cannot be improved."
                    };
                }
            }

            var name = SkillMarkdown.NormalizeName(target?.Name ?? request.Name);
            var description = (request.Description ?? "").Trim();
            var body = StripFrontmatter(request.BodyMarkdown ?? "");
            if (body.Length == 0)
                body = "## Purpose\n" + (description.Length == 0 ? "Describe the skill." : description);

            var doc = new SkillDocument
            {
                Name = name,
                Description = description,
                AllowedTools = NormalizeTools(request.AllowedTools),
                BodyMarkdown = body
            };
            doc.SetMeta("version", "1.0");
            if (!string.IsNullOrWhiteSpace(request.TriggerPhrases))
                doc.SetMeta("trigger-phrases", request.TriggerPhrases.Trim());

            // An improvement keeps the existing version; approval bumps it. Starting at 1.0
            // would make the version appear to move backwards.
            if (target is not null)
            {
                var targetDoc = SkillMarkdown.Parse(target.Markdown);
                if (!string.IsNullOrWhiteSpace(targetDoc.Version))
                    doc.SetMeta("version", targetDoc.Version);
                if (string.IsNullOrWhiteSpace(request.TriggerPhrases) && !string.IsNullOrWhiteSpace(targetDoc.TriggerPhrases))
                    doc.SetMeta("trigger-phrases", targetDoc.TriggerPhrases);
            }

            var markdown = SkillMarkdown.Serialize(doc);
            var validation = SkillMarkdown.Validate(doc);
            if (!validation.IsValid)
            {
                return new SkillDraftResult
                {
                    Status = "invalid",
                    Name = name,
                    Message = "The draft is not a valid skill: " + string.Join(" ", validation.Errors)
                };
            }

            if (target is null && _skills.Get(name) is not null)
            {
                return new SkillDraftResult
                {
                    Status = "exists",
                    Name = name,
                    Message = $"A skill named '{name}' already exists. Choose a different name."
                };
            }

            var pending = _drafts.List().FirstOrDefault(d =>
                d.IsPending && d.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (pending is not null)
            {
                return new SkillDraftResult
                {
                    Status = "pending",
                    Name = name,
                    DraftId = pending.Id,
                    AlreadyPending = true,
                    Message = $"A draft named '{name}' is already waiting for review."
                };
            }

            var draft = new SkillDraft
            {
                Name = name,
                Markdown = markdown,
                Status = SkillDraftStatus.Pending,
                ModelId = string.IsNullOrWhiteSpace(request.ModelId) ? null : request.ModelId.Trim(),
                Source = string.IsNullOrWhiteSpace(request.Source) ? "chat" : request.Source.Trim(),
                RunLogId = string.IsNullOrWhiteSpace(request.RunLogId) ? null : request.RunLogId.Trim(),
                Evidence = Trim(SkillTextSanitizer.Redact(request.Evidence), 1200),
                UpdatesSkill = target?.Name,
                ChangeSummary = string.IsNullOrWhiteSpace(request.Reason)
                    ? (target is null ? "New skill from chat" : "Improved from chat")
                    : Trim(request.Reason, 160),
                CreatedAtUtc = DateTimeOffset.UtcNow
            };

            await _drafts.AddAsync(draft, ct);
            await PruneCoreAsync(ct);

            return new SkillDraftResult
            {
                Status = "pending",
                Name = name,
                DraftId = draft.Id,
                Message = target is null
                    ? $"Draft '{name}' created. Review it in Tools → Skills → Drafts."
                    : $"Improvement draft for '{name}' created. Review it in Tools → Skills → Drafts."
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SkillVersion> ApproveAsync(
        string draftId,
        string? markdownOverride = null,
        string? reviewedBy = null,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await _skills.LoadAsync(ct);
            await _drafts.LoadAsync(ct);

            var draft = _drafts.Get(draftId)
                ?? throw new InvalidOperationException("Draft was not found.");
            if (!draft.IsPending)
                throw new InvalidOperationException("Only a pending draft can be created.");

            var markdown = string.IsNullOrWhiteSpace(markdownOverride)
                ? draft.Markdown
                : markdownOverride.Trim();

            var doc = SkillMarkdown.Parse(markdown);
            var validation = SkillMarkdown.Validate(doc);
            if (!validation.IsValid)
                throw new InvalidOperationException(string.Join(" ", validation.Errors));

            var name = SkillMarkdown.NormalizeName(doc.Name);
            if (string.IsNullOrWhiteSpace(name))
                throw new InvalidOperationException("The skill name is required.");

            // An improvement draft updates the skill it was written for; a new draft must not
            // collide with an existing name.
            var updating = !string.IsNullOrWhiteSpace(draft.UpdatesSkill)
                ? _skills.Get(draft.UpdatesSkill)
                : null;
            if (updating is null && _skills.Get(name) is not null)
                throw new InvalidOperationException($"A skill named '{name}' already exists.");
            if (!string.IsNullOrWhiteSpace(draft.UpdatesSkill) && updating is null)
                throw new InvalidOperationException(
                    $"The skill '{draft.UpdatesSkill}' no longer exists, so the draft cannot be applied.");

            if (updating is not null)
            {
                // Keep the target's name and id; the draft supplies the new text.
                var updatedDoc = SkillMarkdown.Parse(markdown);
                updatedDoc.Name = updating.Name;
                markdown = SkillMarkdown.Serialize(updatedDoc);
                name = updating.Name;
            }

            var changeSummary = updating is null ? "Created from chat draft" : "Improved from chat draft";

            var saved = await _versionService.SaveManualAsync(
                name,
                name,
                markdown,
                changeSummary,
                draft.ModelId,
                ct,
                initialPolicy: updating is null ? SkillEditPolicy.Ask : null);

            if (updating is null)
            {
                // New user-created skills start at Ask; an improvement keeps its policy.
                await _policies.SetAsync(saved.SkillId, SkillEditPolicy.Ask, ct);
            }

            saved.Source = draft.Source;
            saved.RunLogId = draft.RunLogId;
            saved.Evidence = draft.Evidence;
            saved.ChangeSummary = changeSummary;
            await _versions.UpdateAsync(saved, ct);

            draft.Name = name;
            draft.Markdown = markdown;
            draft.Status = SkillDraftStatus.Approved;
            draft.ReviewedBy = string.IsNullOrWhiteSpace(reviewedBy) ? "user" : reviewedBy.Trim();
            draft.ReviewedAtUtc = DateTimeOffset.UtcNow;
            await _drafts.UpdateAsync(draft, ct);
            await PruneCoreAsync(ct);

            return saved;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RejectAsync(
        string draftId,
        string? reviewedBy = null,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await _drafts.LoadAsync(ct);
            var draft = _drafts.Get(draftId)
                ?? throw new InvalidOperationException("Draft was not found.");
            if (!draft.IsPending)
                throw new InvalidOperationException("Only a pending draft can be rejected.");

            draft.Status = SkillDraftStatus.Rejected;
            draft.ReviewedBy = string.IsNullOrWhiteSpace(reviewedBy) ? "user" : reviewedBy.Trim();
            draft.ReviewedAtUtc = DateTimeOffset.UtcNow;
            await _drafts.UpdateAsync(draft, ct);
            await PruneCoreAsync(ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task PruneCoreAsync(CancellationToken ct)
    {
        var all = _drafts.List().OrderByDescending(d => d.CreatedAtUtc).ToList();
        if (all.Count <= MaxDrafts)
            return;

        var keep = new List<SkillDraft>();
        foreach (var draft in all)
        {
            if (draft.IsPending || keep.Count < MaxDrafts)
                keep.Add(draft);
        }
        await _drafts.ReplaceAllAsync(keep, ct);
    }

    private static SkillDraftResult Fail(string message) => new()
    {
        Status = "invalid",
        Message = message
    };

    private static string StripFrontmatter(string body)
    {
        var text = body.Trim();
        if (!text.StartsWith("---", StringComparison.Ordinal))
            return text;

        var end = text.IndexOf("\n---", 3, StringComparison.Ordinal);
        return end < 0 ? text : text[(end + 4)..].TrimStart('\n', '\r');
    }

    private static string? NormalizeTools(string? tools)
    {
        if (string.IsNullOrWhiteSpace(tools))
            return null;

        var tokens = tools
            .Split(new[] { ' ', '\t', '\r', '\n', ',' },
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return tokens.Count == 0 ? null : string.Join(' ', tokens);
    }

    private static string Trim(string? value, int max)
    {
        var text = (value ?? "").Trim();
        return text.Length <= max ? text : text[..max] + "…";
    }
}
