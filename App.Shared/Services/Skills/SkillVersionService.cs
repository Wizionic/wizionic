using System.Text.RegularExpressions;
using App.Core.Skills;

namespace App.Shared.Services.Skills;

/// <summary>
/// Applies and reviews skill versions. A skill name has many versions; exactly one is live.
/// Proposals never touch the live record until the user approves them.
/// </summary>
public sealed class SkillVersionService
{
    private const int MaxVersionsPerSkill = 20;
    private const int MaxVersionsTotal = 200;
    private const int MaxSummaryChars = 160;
    private const int MaxEvidenceChars = 1200;

    private readonly ISkillStore _skills;
    private readonly ISkillVersionStore _versions;
    private readonly ISkillEditPolicyStore _policies;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SkillVersionService(
        ISkillStore skills,
        ISkillVersionStore versions,
        ISkillEditPolicyStore policies)
    {
        _skills = skills ?? throw new ArgumentNullException(nameof(skills));
        _versions = versions ?? throw new ArgumentNullException(nameof(versions));
        _policies = policies ?? throw new ArgumentNullException(nameof(policies));
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        await _skills.LoadAsync(ct);
        await _versions.LoadAsync(ct);
    }

    public async Task<IReadOnlyList<SkillVersion>> ListAsync(string skillId, CancellationToken ct = default)
    {
        await _versions.LoadAsync(ct);
        return _versions.List(skillId);
    }

    public int PendingCount(string skillId) =>
        _versions.List(skillId).Count(v => v.IsPending);

    public int PendingCountForName(string skillIdOrName)
    {
        var rec = _skills.Get(skillIdOrName);
        return rec is null ? 0 : PendingCount(rec.Id);
    }

    public SkillVersion? GetLive(string skillIdOrName)
    {
        var rec = _skills.Get(skillIdOrName);
        if (rec is null)
            return null;
        return _versions.List(rec.Id).FirstOrDefault(v => v.IsLive);
    }

    /// <summary>Create the initial live version for a skill that predates version history.</summary>
    public async Task EnsureBaselineAsync(SkillRecord record, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await _versions.LoadAsync(ct);
            await EnsureBaselineCoreAsync(record, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>User edit or import. The new text becomes the live version.</summary>
    public async Task<SkillVersion> SaveManualAsync(
        string skillId,
        string name,
        string markdown,
        string changeSummary,
        string? modelId = null,
        CancellationToken ct = default,
        string? initialPolicy = null)
    {
        if (string.IsNullOrWhiteSpace(skillId))
            throw new ArgumentException("Skill id is required.", nameof(skillId));
        if (string.IsNullOrWhiteSpace(markdown))
            throw new ArgumentException("Skill markdown is required.", nameof(markdown));

        await _gate.WaitAsync(ct);
        try
        {
            await _skills.LoadAsync(ct);
            await _versions.LoadAsync(ct);

            var existing = _skills.Get(skillId);
            if (existing is not null)
                await EnsureBaselineCoreAsync(existing, ct);

            var current = existing is null ? null : _versions.List(existing.Id).FirstOrDefault(v => v.IsLive);
            var currentLabel = current?.VersionLabel ?? SkillMarkdownEditor.GetVersion(existing?.Markdown);
            var latestLabel = existing is null
                ? currentLabel
                : _versions.List(existing.Id).OrderByDescending(v => v.Revision).FirstOrDefault()?.VersionLabel
                    ?? currentLabel;
            var label = SkillMarkdownEditor.GetVersion(markdown);
            if (existing is not null && string.Equals(label, currentLabel, StringComparison.OrdinalIgnoreCase))
                label = SkillMarkdownEditor.BumpVersion(latestLabel, SkillChangeType.Manual);

            markdown = SkillMarkdownEditor.SetVersion(markdown, label);
            ValidateOrThrow(markdown);

            // A manual edit supersedes any pending proposal based on the old content.
            if (existing is not null)
                await RejectPendingCoreAsync(existing.Id, "(superseded by a manual edit)", ct);

            var revision = NextRevision(skillId);
            var version = new SkillVersion
            {
                SkillId = existing?.Id ?? skillId,
                Revision = revision,
                VersionLabel = label,
                Markdown = markdown,
                Status = SkillVersionStatus.Live,
                ChangeType = SkillChangeType.Manual,
                ChangeSummary = Trim(changeSummary, MaxSummaryChars),
                ModelId = modelId,
                Source = "manual",
                ParentRevision = current?.Revision ?? 0,
                CreatedAtUtc = DateTimeOffset.UtcNow
            };

            await SupersedeLiveCoreAsync(version.SkillId, ct);
            await _versions.AddAsync(version, ct);

            var rec = existing ?? new SkillRecord();
            rec.Id = version.SkillId;
            rec.Name = string.IsNullOrWhiteSpace(name) ? SkillMarkdown.Parse(markdown).Name : name;
            rec.Markdown = markdown;
            rec.Enabled = existing?.Enabled ?? true;
            if (existing is null)
                rec.EditPolicy = SkillEditPolicy.NormalizeLegacy(initialPolicy);
            rec.LiveRevision = revision;
            rec.UpdatedAtUtc = DateTimeOffset.UtcNow;
            await _skills.UpsertAsync(rec, ct);

            await PruneCoreAsync(version.SkillId, ct);
            return version;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Queue a verified fact for the user to review.</summary>
    public async Task<SkillFactProposal> ProposeFactAsync(
        string skillIdOrName,
        string fact,
        string? evidence,
        string? modelId,
        string? source,
        string? runLogId,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await _skills.LoadAsync(ct);
            await _versions.LoadAsync(ct);

            var rec = _skills.Get(skillIdOrName)
                ?? throw new InvalidOperationException($"Skill '{skillIdOrName}' was not found.");

            if (string.Equals(await EnsurePolicyAsync(rec, ct), SkillEditPolicy.Off, StringComparison.OrdinalIgnoreCase))
            {
                return new SkillFactProposal
                {
                    Status = "off",
                    Message = "Self-improvement is off for this skill. Turn it on from the skill card in Tools → Skills."
                };
            }

            await EnsureBaselineCoreAsync(rec, ct);

            var cleanFact = Redact(fact).Trim();
            if (cleanFact.Length == 0)
                throw new InvalidOperationException("The fact is empty.");
            if (cleanFact.Length > 600)
                throw new InvalidOperationException("The fact is too long (max 600 characters).");

            if (SkillMarkdownEditor.ContainsFact(rec.Markdown, cleanFact))
            {
                return new SkillFactProposal
                {
                    Status = "present",
                    AlreadyPresent = true,
                    Message = "That fact is already in the skill."
                };
            }

            var versions = _versions.List(rec.Id);
            if (versions.Any(v => v.IsPending && SkillMarkdownEditor.ContainsFact(v.Markdown, cleanFact)))
            {
                return new SkillFactProposal
                {
                    Status = "present",
                    AlreadyPresent = true,
                    Message = "That fact is already waiting for review."
                };
            }

            if (versions.Any(v =>
                    string.Equals(v.Status, SkillVersionStatus.Rejected, StringComparison.OrdinalIgnoreCase)
                    && SkillMarkdownEditor.ContainsFact(v.Markdown, cleanFact)))
            {
                return new SkillFactProposal
                {
                    Status = "rejected",
                    AlreadyPresent = true,
                    Message = "That fact was rejected. Do not propose it again."
                };
            }

            var latestLabel = versions.OrderByDescending(v => v.Revision).FirstOrDefault()?.VersionLabel
                ?? SkillMarkdownEditor.GetVersion(rec.Markdown);
            var label = SkillMarkdownEditor.BumpVersion(latestLabel, SkillChangeType.Fact);
            var markdown = SkillMarkdownEditor.SetVersion(
                SkillMarkdownEditor.AppendFact(rec.Markdown, cleanFact), label);
            ValidateOrThrow(markdown);

            // One pending fact per skill: a newer proposal replaces the old one so
            // approving it cannot silently drop an earlier fact. Validate first so a
            // bad proposal does not discard a good pending one.
            await RejectPendingCoreAsync(rec.Id, "(replaced by a newer proposal)", ct);
            versions = _versions.List(rec.Id);
            var live = versions.FirstOrDefault(v => v.IsLive);
            var version = new SkillVersion
            {
                SkillId = rec.Id,
                Revision = NextRevision(rec.Id),
                VersionLabel = label,
                Markdown = markdown,
                Status = SkillVersionStatus.Pending,
                ChangeType = SkillChangeType.Fact,
                ChangeSummary = "Verified fact: " + Trim(cleanFact, MaxSummaryChars),
                ModelId = string.IsNullOrWhiteSpace(modelId) ? null : modelId.Trim(),
                Source = string.IsNullOrWhiteSpace(source) ? null : source.Trim(),
                RunLogId = string.IsNullOrWhiteSpace(runLogId) ? null : runLogId.Trim(),
                Evidence = Trim(Redact(evidence ?? ""), MaxEvidenceChars),
                ParentRevision = live?.Revision ?? 0,
                CreatedAtUtc = DateTimeOffset.UtcNow
            };

            await _versions.AddAsync(version, ct);
            await PruneCoreAsync(rec.Id, ct);

            return new SkillFactProposal
            {
                Status = "pending",
                VersionId = version.Id,
                VersionLabel = version.VersionLabel,
                Message = $"Proposed v{version.VersionLabel} for '{rec.Name}'. Review it in Tools → Skills → History."
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SkillVersion> ApproveAsync(
        string versionId,
        string? reviewedBy = null,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await _skills.LoadAsync(ct);
            await _versions.LoadAsync(ct);

            var version = _versions.Get(versionId)
                ?? throw new InvalidOperationException("Proposal was not found.");
            if (!version.IsPending)
                throw new InvalidOperationException("Only a pending proposal can be approved.");

            ValidateOrThrow(version.Markdown);
            await SupersedeLiveCoreAsync(version.SkillId, ct);

            version.Status = SkillVersionStatus.Live;
            version.ReviewedBy = string.IsNullOrWhiteSpace(reviewedBy) ? "user" : reviewedBy.Trim();
            version.ReviewedAtUtc = DateTimeOffset.UtcNow;
            await _versions.UpdateAsync(version, ct);

            var rec = _skills.Get(version.SkillId)
                ?? throw new InvalidOperationException("Skill was not found.");
            await ApplyLiveAsync(rec, version, ct);

            return version;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RejectAsync(
        string versionId,
        string? reviewedBy = null,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await _versions.LoadAsync(ct);
            var version = _versions.Get(versionId)
                ?? throw new InvalidOperationException("Proposal was not found.");
            if (!version.IsPending)
                throw new InvalidOperationException("Only a pending proposal can be rejected.");

            version.Status = SkillVersionStatus.Rejected;
            version.ReviewedBy = string.IsNullOrWhiteSpace(reviewedBy) ? "user" : reviewedBy.Trim();
            version.ReviewedAtUtc = DateTimeOffset.UtcNow;
            await _versions.UpdateAsync(version, ct);
            await PruneCoreAsync(version.SkillId, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Flip the live flag to an older version (the current live becomes superseded).</summary>
    public async Task<SkillVersion> SetLiveAsync(
        string skillId,
        string versionId,
        string? reviewedBy = null,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await _skills.LoadAsync(ct);
            await _versions.LoadAsync(ct);

            var version = _versions.Get(versionId)
                ?? throw new InvalidOperationException("Version was not found.");
            if (!version.SkillId.Equals(skillId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("That version does not belong to this skill.");
            if (string.Equals(version.Status, SkillVersionStatus.Rejected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("A rejected proposal cannot be set live.");

            ValidateOrThrow(version.Markdown);

            // Restoring an older version makes pending proposals based on the newer
            // content stale. Approving one would silently undo the restore.
            if (!version.IsPending)
                await RejectPendingCoreAsync(skillId, "(superseded by restoring an older version)", ct);

            await SupersedeLiveCoreAsync(skillId, ct);

            version.Status = SkillVersionStatus.Live;
            version.ReviewedBy = string.IsNullOrWhiteSpace(reviewedBy) ? "user" : reviewedBy.Trim();
            version.ReviewedAtUtc = DateTimeOffset.UtcNow;
            await _versions.UpdateAsync(version, ct);

            var rec = _skills.Get(skillId)
                ?? throw new InvalidOperationException("Skill was not found.");
            await ApplyLiveAsync(rec, version, ct);

            return version;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteAsync(string skillId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await _versions.LoadAsync(ct);
            var keep = _versions.ListAll()
                .Where(v => !v.SkillId.Equals(skillId, StringComparison.OrdinalIgnoreCase))
                .ToList();
            await _versions.ReplaceAllAsync(keep, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Read the policy from the local store. On first use, migrate the legacy
    /// <see cref="SkillRecord.EditPolicy"/> value once so earlier choices are preserved.
    /// </summary>
    private async Task<string> EnsurePolicyAsync(SkillRecord record, CancellationToken ct)
    {
        try { await _policies.LoadAsync(ct); }
        catch { /* policy is optional; defaults to off */ }

        if (_policies.Contains(record.Id))
            return _policies.Get(record.Id);

        var legacy = SkillEditPolicy.NormalizeLegacy(record.EditPolicy);
        await _policies.SetAsync(record.Id, legacy, ct);
        return legacy;
    }

    /// <summary>Point the live record at a version, keeping its name in sync with the markdown.</summary>
    private async Task ApplyLiveAsync(SkillRecord record, SkillVersion version, CancellationToken ct)
    {
        var doc = SkillMarkdown.Parse(version.Markdown);
        if (!string.IsNullOrWhiteSpace(doc.Name))
            record.Name = SkillMarkdown.NormalizeName(doc.Name);

        record.Markdown = version.Markdown;
        record.LiveRevision = version.Revision;
        record.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await _skills.UpsertAsync(record, ct);
    }

    private async Task EnsureBaselineCoreAsync(SkillRecord record, CancellationToken ct)
    {
        if (record is null || string.IsNullOrWhiteSpace(record.Id) || string.IsNullOrWhiteSpace(record.Markdown))
            return;

        var existing = _versions.List(record.Id);
        if (existing.Count > 0)
            return;

        // Synced records may already carry a revision number. Keep it so history
        // does not appear to restart after a sync.
        var baselineRevision = record.LiveRevision > 0 ? record.LiveRevision : 1;
        var version = new SkillVersion
        {
            SkillId = record.Id,
            Revision = baselineRevision,
            VersionLabel = SkillMarkdownEditor.GetVersion(record.Markdown),
            Markdown = record.Markdown,
            Status = SkillVersionStatus.Live,
            ChangeType = SkillChangeType.Manual,
            ChangeSummary = "Current skill",
            Source = "manual",
            CreatedAtUtc = record.UpdatedAtUtc == default ? DateTimeOffset.UtcNow : record.UpdatedAtUtc
        };
        await _versions.AddAsync(version, ct);

        record.LiveRevision = baselineRevision;
        await _skills.UpsertAsync(record, ct);
    }

    private async Task RejectPendingCoreAsync(string skillId, string reason, CancellationToken ct)
    {
        foreach (var pending in _versions.List(skillId).Where(v => v.IsPending).ToList())
        {
            pending.Status = SkillVersionStatus.Rejected;
            pending.ReviewedBy = "system";
            pending.ReviewedAtUtc = DateTimeOffset.UtcNow;
            pending.ChangeSummary = Trim(pending.ChangeSummary + " " + reason, MaxSummaryChars);
            await _versions.UpdateAsync(pending, ct);
        }
    }

    private async Task SupersedeLiveCoreAsync(string skillId, CancellationToken ct)
    {
        foreach (var live in _versions.List(skillId).Where(v => v.IsLive).ToList())
        {
            live.Status = SkillVersionStatus.Superseded;
            await _versions.UpdateAsync(live, ct);
        }
    }

    private int NextRevision(string skillId)
    {
        var versions = _versions.List(skillId);
        var max = versions.Count == 0 ? 0 : versions.Max(v => v.Revision);
        var live = _skills.Get(skillId)?.LiveRevision ?? 0;
        return Math.Max(max, live) + 1;
    }

    private async Task PruneCoreAsync(string skillId, CancellationToken ct)
    {
        var versions = _versions.List(skillId).OrderByDescending(v => v.Revision).ToList();
        if (versions.Count > MaxVersionsPerSkill)
        {
            var keep = new List<SkillVersion>();
            foreach (var v in versions)
            {
                if (v.IsLive || v.IsPending || keep.Count < MaxVersionsPerSkill)
                    keep.Add(v);
            }

            var keepIds = keep.Select(v => v.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var all = _versions.ListAll().Where(v =>
                !v.SkillId.Equals(skillId, StringComparison.OrdinalIgnoreCase) || keepIds.Contains(v.Id))
                .ToList();
            await _versions.ReplaceAllAsync(all, ct);
        }

        var everything = _versions.ListAll();
        if (everything.Count <= MaxVersionsTotal)
            return;

        var trim = new List<SkillVersion>();
        foreach (var v in everything.OrderByDescending(v => v.CreatedAtUtc))
        {
            if (v.IsLive || v.IsPending || trim.Count < MaxVersionsTotal)
                trim.Add(v);
        }
        await _versions.ReplaceAllAsync(trim, ct);
    }

    private static void ValidateOrThrow(string markdown)
    {
        var doc = SkillMarkdown.Parse(markdown);
        var validation = SkillMarkdown.Validate(doc);
        if (!validation.IsValid)
            throw new InvalidOperationException(string.Join(" ", validation.Errors));
        if (doc.BodyMarkdown.Length > 0 && doc.BodyMarkdown.Split('\n').Length > 500)
            throw new InvalidOperationException("Skill body must stay under 500 lines.");
    }

    private static string Redact(string value) => SkillTextSanitizer.Redact(value);

    private static string Trim(string? value, int max)
    {
        var text = (value ?? "").Trim();
        return text.Length <= max ? text : text[..max] + "…";
    }
}
