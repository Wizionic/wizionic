using App.Core.Skills;
using App.Core.Storage;
using App.Core.Sync;
using App.Core.Workflows;

namespace App.Shared.Services.Projects;

/// <summary>
/// Runs a single skill in the project's context, streams live progress through the
/// shared run store, and saves the result as a project chat/file output.
/// </summary>
public sealed class ProjectSkillRunService : IProjectSkillRunService
{
    private readonly ISkillRunner _runner;
    private readonly ProjectRetrieval _retrieval;
    private readonly ProjectStore _projects;
    private readonly IConversationStore _chats;
    private readonly ISyncService _sync;
    private readonly IWorkflowRunStateStore _runStates;

    public ProjectSkillRunService(
        ISkillRunner runner,
        ProjectRetrieval retrieval,
        ProjectStore projects,
        IConversationStore chats,
        ISyncService sync,
        IWorkflowRunStateStore runStates)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _retrieval = retrieval ?? throw new ArgumentNullException(nameof(retrieval));
        _projects = projects ?? throw new ArgumentNullException(nameof(projects));
        _chats = chats ?? throw new ArgumentNullException(nameof(chats));
        _sync = sync ?? throw new ArgumentNullException(nameof(sync));
        _runStates = runStates ?? throw new ArgumentNullException(nameof(runStates));
    }

    public async Task<WorkflowRunResult> RunAsync(
        string projectId,
        string projectName,
        string skillId,
        string? userMessage,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(projectId) || string.IsNullOrWhiteSpace(skillId))
        {
            return new WorkflowRunResult
            {
                Success = false,
                Error = "Pick a project and a skill."
            };
        }

        var prompt = string.IsNullOrWhiteSpace(userMessage)
            ? $"Run {skillId} in this project."
            : userMessage.Trim();

        try
        {
            var context = await _retrieval.FindAsync(projectId, prompt, ct);
            if (!string.IsNullOrWhiteSpace(context.Context))
                prompt = context.Context + "\n" + prompt;
        }
        catch
        {
            // Project context is best-effort.
        }

        var convo = ProjectStore.ChatPrefix(projectId) + Guid.NewGuid().ToString("N");
        var run = _runStates.Start(
            skillId,
            skillId,
            WorkflowRunKind.Skill,
            projectId,
            projectName,
            [skillId]);
        run.ConversationId = convo;
        run.CurrentIndex = 0;
        run.State = WorkflowRunState.Running;
        if (run.Steps.Count > 0)
            run.Steps[0].State = WorkflowRunState.Running;
        _runStates.Update(run);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _runStates.TokenFor(run.RunId));
        var token = linked.Token;

        try
        {
            var result = await _runner.RunAsync(new SkillRunRequest
            {
                SkillId = skillId,
                UserMessageOverride = prompt,
                RequestedMessage = (userMessage ?? "").Trim(),
                ConversationId = convo,
                Source = SkillRunSource.Project,
                ProjectId = projectId,
                ProjectName = projectName,
                WorkflowRunId = run.RunId,
                OnLog = lines =>
                {
                    run.LogLine = lines.LastOrDefault();
                    _runStates.Update(run);
                },
                OnSteps = steps =>
                {
                    run.CurrentSteps = steps.Select(s => s.Clone()).ToList();
                    _runStates.Update(run);
                },
                OnPartialText = text =>
                {
                    run.PartialText = text;
                    _runStates.Update(run);
                    return Task.CompletedTask;
                }
            }, token);

            await SaveTranscriptAsync(projectId, convo, prompt, skillId, result, token);

            var canceled = token.IsCancellationRequested ||
                           string.Equals(result.Error, "Canceled", StringComparison.OrdinalIgnoreCase);
            var step = new WorkflowStepResult
            {
                Index = 0,
                SkillId = skillId,
                Success = !canceled && result.Success,
                Text = result.Text,
                Error = canceled ? "Canceled" : result.Error,
                SkillRunLogId = result.Log?.Id,
                ModelId = result.ModelId,
                DurationSeconds = result.Log?.DurationSeconds ?? 0,
                Attachments = result.Attachments?.ToList()
            };

            var workflowResult = new WorkflowRunResult
            {
                RunId = run.RunId,
                ProjectId = projectId,
                ConversationId = convo,
                Success = !canceled && result.Success,
                Error = canceled ? "Canceled" : result.Error,
                ModelId = result.ModelId,
                SkillRunLogId = result.Log?.Id,
                Steps = [step]
            };

            run.State = canceled
                ? WorkflowRunState.Canceled
                : result.Success
                    ? WorkflowRunState.Succeeded
                    : WorkflowRunState.Failed;
            run.ResultText = result.Text;
            run.Error = workflowResult.Error;
            run.ModelId = result.ModelId;
            if (run.Steps.Count > 0)
            {
                var progress = run.Steps[0];
                progress.State = step.Success
                    ? WorkflowRunState.Succeeded
                    : canceled
                        ? WorkflowRunState.Canceled
                        : WorkflowRunState.Failed;
                progress.DurationSeconds = step.DurationSeconds;
                progress.Text = step.Text;
                progress.Error = step.Error;
                progress.SkillRunLogId = step.SkillRunLogId;
            }
            _runStates.Complete(run, workflowResult);
            return workflowResult;
        }
        catch (OperationCanceledException)
        {
            var canceled = new WorkflowRunResult
            {
                RunId = run.RunId,
                ProjectId = projectId,
                ConversationId = convo,
                Success = false,
                Error = "Canceled"
            };
            run.State = WorkflowRunState.Canceled;
            run.Error = "Canceled";
            _runStates.Complete(run, canceled);
            return canceled;
        }
        catch (Exception ex)
        {
            var failed = new WorkflowRunResult
            {
                RunId = run.RunId,
                ProjectId = projectId,
                ConversationId = convo,
                Success = false,
                Error = ex.Message
            };
            run.State = WorkflowRunState.Failed;
            run.Error = ex.Message;
            _runStates.Complete(run, failed);
            return failed;
        }
    }

    private async Task SaveTranscriptAsync(
        string projectId,
        string convo,
        string prompt,
        string skillId,
        SkillRunResult result,
        CancellationToken ct)
    {
        var msgId = Guid.NewGuid().ToString("N");
        List<ProjectSource> outputs = [];

        foreach (var attachment in result.Attachments ?? [])
        {
            var file = await _projects.AddFileAsync(
                projectId,
                attachment.Name,
                attachment.ContentType,
                Convert.FromBase64String(attachment.DataBase64),
                convo,
                msgId);
            outputs.Add(new ProjectSource(file.Id, file.Name, 1));
        }

        // Text results stay in the project chat. Create a file only when the user
        // explicitly chooses Save result on the run panel.
        List<ChatMessage> transcript =
        [
            new(
                Role: "user",
                Content: prompt,
                ItemId: Guid.NewGuid().ToString("N"),
                Timestamp: DateTime.UtcNow),
            new(
                Role: "assistant",
                Content: result.Success
                    ? result.Text ?? "Skill completed."
                    : result.Error ?? "Skill failed.",
                ItemId: msgId,
                Timestamp: DateTime.UtcNow,
                ProjectOutputs: outputs)
        ];

        await _chats.SaveConversationAsync(convo, transcript, ct);
        await _chats.UpdateIndexAfterSaveAsync(convo, transcript, await _chats.LoadIndexAsync(ct), ct);
        _sync.ScheduleAutoSyncConvoAfterLocalSave(convo);
        _sync.ScheduleProjectSync();
    }
}

public sealed class NullProjectSkillRunService : IProjectSkillRunService
{
    public static readonly NullProjectSkillRunService Instance = new();

    public Task<WorkflowRunResult> RunAsync(
        string projectId,
        string projectName,
        string skillId,
        string? userMessage,
        CancellationToken ct = default) =>
        Task.FromResult(new WorkflowRunResult
        {
            Success = false,
            Error = "Project skill runs require the app client."
        });
}
