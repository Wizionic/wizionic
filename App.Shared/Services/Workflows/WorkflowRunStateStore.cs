using App.Core.Workflows;

namespace App.Shared.Services.Workflows;

/// <summary>
/// In-memory live run state for workflows and project skill runs. Keeps active runs
/// plus a few completed runs so the shared panel can show the result without a page-local
/// progress object.
/// </summary>
public sealed class WorkflowRunStateStore : IWorkflowRunStateStore
{
    private const int MaxRecent = 5;

    private readonly object _gate = new();
    private readonly Dictionary<string, WorkflowRunProgress> _runs =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CancellationTokenSource> _cancellation =
        new(StringComparer.OrdinalIgnoreCase);

    public event Action? Changed;

    public IReadOnlyList<WorkflowRunProgress> Runs
    {
        get
        {
            lock (_gate)
            {
                return _runs.Values
                    .OrderByDescending(r => r.StartedAtUtc)
                    .Select(r => r.Clone())
                    .ToList();
            }
        }
    }

    public WorkflowRunProgress? Get(string runId)
    {
        if (string.IsNullOrWhiteSpace(runId))
            return null;

        lock (_gate)
            return _runs.TryGetValue(runId, out var run) ? run.Clone() : null;
    }

    public WorkflowRunProgress? Find(string workflowId)
    {
        if (string.IsNullOrWhiteSpace(workflowId))
            return null;

        lock (_gate)
        {
            return _runs.Values
                .Where(r => r.WorkflowId.Equals(workflowId, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(r => r.StartedAtUtc)
                .FirstOrDefault()?
                .Clone();
        }
    }

    public WorkflowRunProgress Start(
        string workflowId,
        string workflowName,
        string kind,
        string? projectId,
        string? projectName,
        IEnumerable<string> skillIds)
    {
        var now = DateTimeOffset.UtcNow;
        var steps = (skillIds ?? Array.Empty<string>())
            .Select((skillId, index) => new WorkflowStepProgress
            {
                Index = index,
                SkillId = skillId
            })
            .ToList();

        var run = new WorkflowRunProgress
        {
            RunId = Guid.NewGuid().ToString("N"),
            WorkflowId = workflowId ?? "",
            WorkflowName = string.IsNullOrWhiteSpace(workflowName) ? workflowId ?? "" : workflowName,
            Kind = kind,
            ProjectId = projectId,
            ProjectName = projectName,
            State = WorkflowRunState.Running,
            StepCount = steps.Count,
            Steps = steps,
            StartedAtUtc = now,
            UpdatedAtUtc = now
        };

        lock (_gate)
        {
            _runs[run.RunId] = run.Clone();
            _cancellation[run.RunId] = new CancellationTokenSource();
        }

        Notify();
        return run;
    }

    public void Update(WorkflowRunProgress run)
    {
        if (run is null || string.IsNullOrWhiteSpace(run.RunId))
            return;

        run.UpdatedAtUtc = DateTimeOffset.UtcNow;
        lock (_gate)
            _runs[run.RunId] = run.Clone();
        Notify();
    }

    public void Complete(WorkflowRunProgress run, WorkflowRunResult result)
    {
        if (run is null || string.IsNullOrWhiteSpace(run.RunId))
            return;

        if (run.State != WorkflowRunState.Canceled)
        {
            run.State = result.Success
                ? WorkflowRunState.Succeeded
                : result.Partial
                    ? WorkflowRunState.Partial
                    : WorkflowRunState.Failed;
        }

        run.ResultText = result.Steps.LastOrDefault(s => !string.IsNullOrWhiteSpace(s.Text))?.Text
            ?? result.Error;
        run.Error = result.Error;
        run.ModelId = result.ModelId;
        run.ConversationId = result.ConversationId;
        run.PartialText = null;
        run.UpdatedAtUtc = DateTimeOffset.UtcNow;

        foreach (var step in result.Steps)
        {
            var progress = run.Steps.FirstOrDefault(s => s.Index == step.Index);
            if (progress is null)
                continue;

            progress.State = step.Success
                ? WorkflowRunState.Succeeded
                : WorkflowRunState.Failed;
            progress.DurationSeconds = step.DurationSeconds;
            progress.Error = step.Error;
            progress.Text = step.Text;
            progress.SkillRunLogId = step.SkillRunLogId;
        }

        lock (_gate)
        {
            _runs[run.RunId] = run.Clone();
            if (_cancellation.Remove(run.RunId, out var cts))
            {
                try { cts.Cancel(); } catch { /* already canceled */ }
                // Do not dispose here: the orchestrator still owns the linked token
                // created from this source. It is collected with the run.
            }

            var recent = _runs.Values
                .Where(r => r.IsTerminal)
                .OrderByDescending(r => r.StartedAtUtc)
                .Skip(MaxRecent)
                .Select(r => r.RunId)
                .ToList();
            foreach (var id in recent)
                _runs.Remove(id);
        }

        Notify();
    }

    public Task<bool> CancelAsync(string runId)
    {
        if (string.IsNullOrWhiteSpace(runId))
            return Task.FromResult(false);

        CancellationTokenSource? cts;
        lock (_gate)
            _cancellation.TryGetValue(runId, out cts);

        if (cts is null)
            return Task.FromResult(false);

        try { cts.Cancel(); }
        catch { return Task.FromResult(false); }
        return Task.FromResult(true);
    }

    public void Dismiss(string runId)
    {
        if (string.IsNullOrWhiteSpace(runId))
            return;

        lock (_gate)
        {
            if (_runs.TryGetValue(runId, out var run) && run.IsTerminal)
                _runs.Remove(runId);
        }

        Notify();
    }

    public CancellationToken TokenFor(string runId)
    {
        if (string.IsNullOrWhiteSpace(runId))
            return CancellationToken.None;

        lock (_gate)
        {
            return _cancellation.TryGetValue(runId, out var cts)
                ? cts.Token
                : CancellationToken.None;
        }
    }

    private void Notify() => Changed?.Invoke();
}

/// <summary>Host-side no-op; runs execute on WASM/MAUI clients.</summary>
public sealed class NullWorkflowRunStateStore : IWorkflowRunStateStore
{
    public static readonly NullWorkflowRunStateStore Instance = new();

    public event Action? Changed;

    public IReadOnlyList<WorkflowRunProgress> Runs => Array.Empty<WorkflowRunProgress>();
    public WorkflowRunProgress? Get(string runId) => null;
    public WorkflowRunProgress? Find(string workflowId) => null;

    public WorkflowRunProgress Start(
        string workflowId,
        string workflowName,
        string kind,
        string? projectId,
        string? projectName,
        IEnumerable<string> skillIds) =>
        new()
        {
            RunId = Guid.NewGuid().ToString("N"),
            WorkflowId = workflowId,
            WorkflowName = workflowName,
            Kind = kind,
            ProjectId = projectId,
            ProjectName = projectName
        };

    public void Update(WorkflowRunProgress run) { }
    public void Complete(WorkflowRunProgress run, WorkflowRunResult result) { }
    public Task<bool> CancelAsync(string runId) => Task.FromResult(false);
    public void Dismiss(string runId) { }
    public CancellationToken TokenFor(string runId) => CancellationToken.None;
}
