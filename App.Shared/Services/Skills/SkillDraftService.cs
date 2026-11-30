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

            var name = SkillMarkdown.NormalizeName(request.Name);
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

            if (_skills.Get(name) is not null)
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
                ChangeSummary = string.IsNullOrWhiteSpace(request.Reason)
                    ? "New skill from chat"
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
                Message = $"Draft '{name}' created. Review it in Tools → Skills → Drafts."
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
            if (_skills.Get(name) is not null)
                throw new InvalidOperationException($"A skill named '{name}' already exists.");

            var saved = await _versionService.SaveManualAsync(
                name,
                name,
                markdown,
                "Created from chat draft",
                draft.ModelId,
                ct,
                initialPolicy: SkillEditPolicy.Ask);

            // New user-created skills start at Ask.
            await _policies.SetAsync(saved.SkillId, SkillEditPolicy.Ask, ct);

            saved.Source = draft.Source;
            saved.RunLogId = draft.RunLogId;
            saved.Evidence = draft.Evidence;
            saved.ChangeSummary = "Created from chat draft";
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
