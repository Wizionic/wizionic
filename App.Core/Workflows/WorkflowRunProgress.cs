using App.Core.Skills;

namespace App.Core.Workflows;

/// <summary>What is running: a single skill (project tab) or a workflow.</summary>
public static class WorkflowRunKind
{
    public const string Skill = "skill";
    public const string Workflow = "workflow";
}

/// <summary>Live lifecycle state for a run or step.</summary>
public static class WorkflowRunState
{
    public const string Queued = "queued";
    public const string Running = "running";
    public const string Succeeded = "succeeded";
    public const string Partial = "partial";
    public const string Failed = "failed";
    public const string Canceled = "canceled";
    public const string Skipped = "skipped";
}

public sealed class WorkflowStepProgress
{
    public int Index { get; set; }
    public string SkillId { get; set; } = "";
    public string? Label { get; set; }
    public string State { get; set; } = WorkflowRunState.Queued;
    public double DurationSeconds { get; set; }
    public string? Error { get; set; }
    public string? Text { get; set; }
    public string? SkillRunLogId { get; set; }

    public WorkflowStepProgress Clone() => new()
    {
        Index = Index,
        SkillId = SkillId,
        Label = Label,
        State = State,
        DurationSeconds = DurationSeconds,
        Error = Error,
        Text = Text,
        SkillRunLogId = SkillRunLogId
    };
}

/// <summary>
/// Live progress for one workflow or project-skill run. The shared run panel renders
/// this, so Workflows, Projects, and Agents show the same detail.
/// </summary>
public sealed class WorkflowRunProgress
{
    public string RunId { get; set; } = "";
    public string WorkflowId { get; set; } = "";
    public string WorkflowName { get; set; } = "";
    public string Kind { get; set; } = WorkflowRunKind.Workflow;
    public string? ProjectId { get; set; }
    public string? ProjectName { get; set; }
    public string State { get; set; } = WorkflowRunState.Queued;
    public int CurrentIndex { get; set; } = -1;
    public int StepCount { get; set; }
    public string? ModelId { get; set; }
    public string? CurrentSkillId { get; set; }
    public DateTimeOffset StartedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string? LogLine { get; set; }
    public string? PartialText { get; set; }
    public string? ResultText { get; set; }
    public string? Error { get; set; }
    public string? ConversationId { get; set; }
    public List<WorkflowStepProgress> Steps { get; set; } = new();
    public List<SkillStep> CurrentSteps { get; set; } = new();

    public bool IsTerminal =>
        State is WorkflowRunState.Succeeded or WorkflowRunState.Partial
            or WorkflowRunState.Failed or WorkflowRunState.Canceled;

    public double DurationSeconds =>
        Math.Max(0, (UpdatedAtUtc - StartedAtUtc).TotalSeconds);

    public string KindLabel => Kind == WorkflowRunKind.Skill ? "Skill" : "Workflow";

    public WorkflowRunProgress Clone() => new()
    {
        RunId = RunId,
        WorkflowId = WorkflowId,
        WorkflowName = WorkflowName,
        Kind = Kind,
        ProjectId = ProjectId,
        ProjectName = ProjectName,
        State = State,
        CurrentIndex = CurrentIndex,
        StepCount = StepCount,
        ModelId = ModelId,
        CurrentSkillId = CurrentSkillId,
        StartedAtUtc = StartedAtUtc,
        UpdatedAtUtc = UpdatedAtUtc,
        LogLine = LogLine,
        PartialText = PartialText,
        ResultText = ResultText,
        Error = Error,
        ConversationId = ConversationId,
        Steps = Steps.Select(s => s.Clone()).ToList(),
        CurrentSteps = CurrentSteps.Select(s => s.Clone()).ToList()
    };
}

/// <summary>In-memory live run state shared by every run surface.</summary>
public interface IWorkflowRunStateStore
{
    event Action? Changed;
    IReadOnlyList<WorkflowRunProgress> Runs { get; }
    WorkflowRunProgress? Get(string runId);
    WorkflowRunProgress? Find(string workflowId);

    WorkflowRunProgress Start(
        string workflowId,
        string workflowName,
        string kind,
        string? projectId,
        string? projectName,
        IEnumerable<string> skillIds);

    void Update(WorkflowRunProgress run);
    void Complete(WorkflowRunProgress run, WorkflowRunResult result);
    Task<bool> CancelAsync(string runId);
    void Dismiss(string runId);
    CancellationToken TokenFor(string runId);
}
