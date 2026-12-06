using App.Core.Skills;
using App.Core.Storage;
using App.Core.Workflows;
using App.Core.Sync;
using Microsoft.Extensions.DependencyInjection;
// CalendarIcs used only if we want RRULE on projected events — currently instances are materialised.

namespace App.Shared.Services.Workflows;

/// <summary>
/// Resolves model + runs skills for wizionic.workflow/v1 definitions;
/// projects cron schedules onto the Workflows calendar.
/// </summary>
public sealed class WorkflowOrchestrator : IWorkflowOrchestrator
{
    private readonly IWorkflowStore _workflows;
    private readonly ISkillRunner _skillRunner;
    private readonly IKeyStore _keys;
    private readonly ICalendarStore? _calendar;
    private readonly IServiceProvider _services;
    private readonly IWorkflowRunStateStore _runStates;

    public WorkflowOrchestrator(
        IWorkflowStore workflows,
        ISkillRunner skillRunner,
        IKeyStore keys,
        IServiceProvider services,
        IWorkflowRunStateStore runStates,
        ICalendarStore? calendar = null)
    {
        _workflows = workflows;
        _skillRunner = skillRunner;
        _keys = keys;
        _calendar = calendar;
        _services = services;
        _runStates = runStates;
    }

    public async Task<WorkflowRunResult> RunAsync(string workflowId, CancellationToken ct = default)
    {
        await _workflows.LoadAsync(ct);
        var rec = _workflows.Get(workflowId);
        if (rec is null)
            return Fail($"Workflow '{workflowId}' not found.");
        if (!rec.Enabled)
            return Fail($"Workflow '{rec.Name}' is disabled.");

        using var scope=OperatingSystem.IsBrowser() ? null : _services.CreateScope();
        var services=scope?.ServiceProvider??_services;
        var projects=services.GetRequiredService<ProjectStore>();
        var sync=services.GetRequiredService<ISyncService>();
        ProjectWorkflow? link=null;string? project=null;
        if(sync.MyDeviceId!=null)foreach(var row in (await projects.IndexAsync()).Where(r=>r.Id.Contains(":w:")&&!ProjectStore.Deleted(r)))
        {
            link=await projects.ReadAsync<ProjectWorkflow>(row.Id);
            if(link?.Id!=rec.Id || link.DeviceId!=sync.MyDeviceId)continue;
            project=row.Id.Split(":w:")[0];
            break;
        }
        var result=await ExecuteAsync(rec,project,link?.Name,services,ct);
        rec.LastRunAtUtc = DateTimeOffset.UtcNow;
        rec.LastRunStatus = result.Success
            ? "ok"
            : result.Partial
                ? "partial"
                : ("error: " + (result.Error ?? "failed"));
        await _workflows.UpsertAsync(rec, ct);
        return result;
    }

    public async Task<WorkflowRunResult> RunProjectAsync(string linkId, CancellationToken ct=default)
    {
        using var scope=OperatingSystem.IsBrowser() ? null : _services.CreateScope();
        var services=scope?.ServiceProvider??_services;
        var link=await services.GetRequiredService<ProjectStore>().ReadAsync<ProjectWorkflow>(linkId);
        if(link==null)return Fail("Workflow link was removed.");
        return await ExecuteAsync(new WorkflowRecord{Id=link.Id,Name=link.Name,Yaml=link.Yaml},linkId.Split(":w:")[0],link.Name,services,ct);
    }

    private async Task<WorkflowRunResult> ExecuteAsync(
        WorkflowRecord rec,
        string? project,
        string? projectName,
        IServiceProvider services,
        CancellationToken ct)
    {
        WorkflowDocument doc;
        try { doc = WorkflowMarkdown.Parse(rec.Yaml); }
        catch (Exception ex) { return Fail("Invalid workflow YAML: " + ex.Message); }

        var err = WorkflowMarkdown.Validate(doc);
        if (err is not null) return Fail(err);

        var model = ResolveModel(doc);
        if (string.IsNullOrWhiteSpace(model))
            return Fail("No model available. Set preferred_model on the workflow or select a chat model.");

        var steps = BuildSteps(doc);
        var convo = project == null ? null : ProjectStore.ChatPrefix(project) + Guid.NewGuid().ToString("N");
        var results = new List<WorkflowStepResult>();
        string? lastText = null;
        string? firstError = null;
        var allSucceeded = true;

        var run = _runStates.Start(
            doc.Id,
            string.IsNullOrWhiteSpace(doc.Name) ? doc.Id : doc.Name,
            WorkflowRunKind.Workflow,
            project,
            projectName,
            steps.Select(s => s.SkillId));
        // Isolate media buffered by one workflow run (step 1 image → step 2 3D).
        convo ??= "workflow:" + run.RunId;
        run.ModelId = model;
        run.ConversationId = convo;
        _runStates.Update(run);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _runStates.TokenFor(run.RunId));
        var token = linked.Token;

        try
        {
            foreach (var (step, index) in steps.Select((s, i) => (s, i)))
            {
                token.ThrowIfCancellationRequested();

                run.CurrentIndex = index;
                run.CurrentSkillId = step.SkillId;
                run.State = WorkflowRunState.Running;
                run.CurrentSteps = new List<SkillStep>();
                run.PartialText = null;
                if (index < run.Steps.Count)
                    run.Steps[index].State = WorkflowRunState.Running;
                _runStates.Update(run);

                var prompt = BuildStepPrompt(step, lastText);
                if (project != null)
                {
                    var context = await services.GetRequiredService<ProjectRetrieval>()
                        .FindAsync(project, prompt, token);
                    prompt = context.Context + "\n" + prompt;
                }

                var skillResult = await _skillRunner.RunAsync(new SkillRunRequest
                {
                    SkillId = step.SkillId,
                    ModelId = model,
                    UserMessageOverride = prompt,
                    RequestedMessage = step.UserMessage ?? "",
                    ConversationId = convo,
                    Parameters = step.Parameters,
                    Source = SkillRunSource.Workflow,
                    WorkflowId = doc.Id,
                    WorkflowName = string.IsNullOrWhiteSpace(doc.Name) ? doc.Id : doc.Name,
                    WorkflowRunId = run.RunId,
                    ProjectId = project,
                    ProjectName = projectName,
                    TriggerDetail = $"trigger={doc.Trigger.Type}"
                        + (string.IsNullOrWhiteSpace(doc.Trigger.Expression) ? "" : $" {doc.Trigger.Expression}"),
                    OnLog = lines =>
                    {
                        run.LogLine = lines.LastOrDefault();
                        _runStates.Update(run);
                    },
                    OnSteps = progressSteps =>
                    {
                        run.CurrentSteps = progressSteps.Select(s => s.Clone()).ToList();
                        _runStates.Update(run);
                    },
                    OnPartialText = text =>
                    {
                        run.PartialText = text;
                        _runStates.Update(run);
                        return Task.CompletedTask;
                    }
                }, token);

                var stepResult = new WorkflowStepResult
                {
                    Index = index,
                    SkillId = step.SkillId,
                    Success = skillResult.Success,
                    Text = skillResult.Text,
                    Error = skillResult.Error,
                    SkillRunLogId = skillResult.Log?.Id,
                    ModelId = skillResult.ModelId ?? model,
                    DurationSeconds = skillResult.Log?.DurationSeconds ?? 0,
                    Attachments = skillResult.Attachments?.ToList()
                };
                results.Add(stepResult);

                if (index < run.Steps.Count)
                {
                    var stepProgress = run.Steps[index];
                    stepProgress.State = skillResult.Success
                        ? WorkflowRunState.Succeeded
                        : WorkflowRunState.Failed;
                    stepProgress.DurationSeconds = stepResult.DurationSeconds;
                    stepProgress.Text = stepResult.Text;
                    stepProgress.Error = stepResult.Error;
                    stepProgress.SkillRunLogId = stepResult.SkillRunLogId;
                }

                if (skillResult.Success)
                {
                    lastText = skillResult.Text;
                }
                else
                {
                    allSucceeded = false;
                    firstError ??= skillResult.Error ?? $"Step {index + 1} failed.";
                    if (!step.ContinueOnError)
                    {
                        for (var remaining = index + 1; remaining < run.Steps.Count; remaining++)
                            run.Steps[remaining].State = WorkflowRunState.Skipped;
                        _runStates.Update(run);
                        break;
                    }
                }

                _runStates.Update(run);
            }

            if (project != null && convo != null && results.Count > 0)
                await SaveProjectTranscriptAsync(services, project, convo, doc, steps, results, token);

            var canceled = token.IsCancellationRequested;
            var partial = !allSucceeded && results.Any(r => r.Success);
            var lastLogId = results.LastOrDefault(r =>
                !string.IsNullOrWhiteSpace(r.SkillRunLogId))?.SkillRunLogId;

            var result = new WorkflowRunResult
            {
                RunId = run.RunId,
                ProjectId = project,
                ConversationId = convo,
                Success = !canceled && allSucceeded,
                Partial = !canceled && partial,
                Error = canceled ? "Canceled" : firstError,
                ModelId = model,
                SkillRunLogId = lastLogId,
                Steps = results
            };

            run.State = canceled
                ? WorkflowRunState.Canceled
                : allSucceeded
                    ? WorkflowRunState.Succeeded
                    : partial
                        ? WorkflowRunState.Partial
                        : WorkflowRunState.Failed;
            run.ResultText = results.LastOrDefault(r =>
                !string.IsNullOrWhiteSpace(r.Text))?.Text ?? result.Error;
            run.Error = result.Error;
            run.ModelId = model;
            run.ConversationId = convo;
            _runStates.Complete(run, result);
            return result;
        }
        catch (OperationCanceledException)
        {
            var canceled = new WorkflowRunResult
            {
                RunId = run.RunId,
                ProjectId = project,
                ConversationId = convo,
                Success = false,
                Error = "Canceled",
                ModelId = model,
                Steps = results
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
                ProjectId = project,
                ConversationId = convo,
                Success = false,
                Error = ex.Message,
                ModelId = model,
                Steps = results
            };
            run.State = WorkflowRunState.Failed;
            run.Error = ex.Message;
            _runStates.Complete(run, failed);
            return failed;
        }
    }

    private static List<WorkflowStep> BuildSteps(WorkflowDocument doc)
    {
        if (doc.Steps.Count > 0)
            return doc.Steps;

        return
        [
            new WorkflowStep
            {
                SkillId = doc.ExecuteSkill.Id,
                UserMessage = doc.ExecuteSkill.UserMessage,
                Parameters = doc.ExecuteSkill.Parameters
            }
        ];
    }

    private static string BuildStepPrompt(WorkflowStep step, string? previousText)
    {
        var prompt = (step.UserMessage ?? "").Trim();
        if (step.UsePreviousResult && !string.IsNullOrWhiteSpace(previousText))
        {
            prompt = (prompt.Length == 0 ? "" : prompt + "\n\n") +
                     "Previous step result:\n" + previousText;
        }

        return prompt.Length == 0 ? $"Run {step.SkillId}." : prompt;
    }

    private static async Task SaveProjectTranscriptAsync(
        IServiceProvider services,
        string project,
        string convo,
        WorkflowDocument doc,
        IReadOnlyList<WorkflowStep> steps,
        IReadOnlyList<WorkflowStepResult> results,
        CancellationToken ct)
    {
        var store = services.GetRequiredService<ProjectStore>();
        var chats = services.GetRequiredService<IConversationStore>();
        var sync = services.GetRequiredService<ISyncService>();
        var now = DateTime.UtcNow;
        List<ChatMessage> transcript = [];

        foreach (var result in results)
        {
            var step = result.Index >= 0 && result.Index < steps.Count
                ? steps[result.Index]
                : null;
            var msgId = Guid.NewGuid().ToString("N");
            List<ProjectSource> outputs = [];

            foreach (var attachment in result.Attachments ?? [])
            {
                var file = await store.AddFileAsync(
                    project,
                    attachment.Name,
                    attachment.ContentType,
                    Convert.FromBase64String(attachment.DataBase64),
                    convo,
                    msgId);
                outputs.Add(new(file.Id, file.Name, 1));
            }

            // Text results stay in the project chat. The run panel's Save result
            // button creates a Markdown file only when the user asks for one.
            transcript.Add(new ChatMessage(
                Role: "user",
                Content: step?.UserMessage ?? $"Run {result.SkillId}.",
                ItemId: Guid.NewGuid().ToString("N"),
                Timestamp: now));
            transcript.Add(new ChatMessage(
                Role: "assistant",
                Content: result.Text ?? result.Error ?? "(no result)",
                ItemId: msgId,
                Timestamp: now,
                ProjectOutputs: outputs));
        }

        if (transcript.Count == 0)
            return;

        await chats.SaveConversationAsync(convo, transcript, ct);
        await chats.UpdateIndexAfterSaveAsync(convo, transcript, await chats.LoadIndexAsync(ct), ct);
        sync.ScheduleAutoSyncConvoAfterLocalSave(convo);
        sync.ScheduleProjectSync();
    }

    public async Task ProjectCalendarsAsync(CancellationToken ct = default)
    {
        if (_calendar is null) return;
        await _workflows.LoadAsync(ct);
        var calId = await _calendar.EnsureWorkflowCalendarAsync(ct);

        // Remove old projected events for managed workflows (by WorkflowId), re-add next 14 days.
        var horizonEnd = DateTime.UtcNow.AddDays(14);
        var existing = await _calendar.LoadEventIndexAsync(DateTime.UtcNow.AddDays(-1), horizonEnd, ct);
        foreach (var idx in existing.Where(e =>
                     e.CalendarId.Equals(calId, StringComparison.OrdinalIgnoreCase)
                     && !string.IsNullOrWhiteSpace(e.WorkflowId)))
        {
            // Only delete future projected slots we own
            if (idx.StartUtc >= DateTime.UtcNow.AddMinutes(-5))
                await _calendar.SoftDeleteEventAsync(idx.Id, ct);
        }

        var nowLocal = DateTime.Now;
        foreach (var rec in _workflows.List().Where(w => w.Enabled))
        {
            WorkflowDocument doc;
            try { doc = WorkflowMarkdown.Parse(rec.Yaml); }
            catch { continue; }
            if (!doc.Enabled || !doc.Calendar.Project) continue;
            var t = (doc.Trigger.Type ?? "manual").ToLowerInvariant();
            if (t is "manual") continue;
            if (string.IsNullOrWhiteSpace(doc.Trigger.Expression) && t != "once")
                continue;

            var title = string.IsNullOrWhiteSpace(doc.Calendar.Title)
                ? (string.IsNullOrWhiteSpace(doc.Name) ? doc.Id : doc.Name)
                : doc.Calendar.Title!;

            IReadOnlyList<DateTime> next;
            if (t == "once" && CronExpression.TryParseOnceLocal(doc.Trigger.Expression, out var onceLocal))
            {
                next = onceLocal >= nowLocal.AddMinutes(-1) ? new[] { onceLocal } : Array.Empty<DateTime>();
            }
            else if (t == "cron")
            {
                next = CronExpression.NextOccurrences(doc.Trigger.Expression!, nowLocal, 8);
            }
            else
            {
                continue;
            }

            foreach (var localStart in next)
            {
                var startUtc = localStart.ToUniversalTime();
                var endUtc = startUtc.AddMinutes(30);
                var evt = new CalendarEvent(
                    Id: $"wf-{doc.Id}-{localStart:yyyyMMddHHmm}",
                    CalendarId: calId,
                    Summary: title,
                    StartUtc: startUtc,
                    EndUtc: endUtc,
                    IsAllDay: false,
                    Description: $"Wizionic workflow `{doc.Id}` → {WorkflowMarkdown.StepSummary(doc)}",
                    RRule: null, // instances are materialised; schedule lives on workflow YAML
                    CreatedUtc: DateTime.UtcNow,
                    ModifiedUtc: DateTime.UtcNow,
                    WorkflowId: doc.Id);
                await _calendar.UpsertEventAsync(evt, ct);
            }
        }
    }

    public async Task ProcessDueAsync(CancellationToken ct = default)
    {
        await _workflows.LoadAsync(ct);
        var nowLocal = DateTime.Now;
        foreach (var rec in _workflows.List().Where(w => w.Enabled))
        {
            WorkflowDocument doc;
            try { doc = WorkflowMarkdown.Parse(rec.Yaml); }
            catch { continue; }
            if (!doc.Enabled) continue;
            var t = (doc.Trigger.Type ?? "manual").ToLowerInvariant();
            if (t is "manual") continue;

            DateTime? lastLocal = rec.LastRunAtUtc?.ToLocalTime().DateTime;
            bool due = false;
            if (t == "cron" && !string.IsNullOrWhiteSpace(doc.Trigger.Expression))
            {
                due = CronExpression.IsDue(doc.Trigger.Expression, nowLocal, lastLocal);
            }
            else if (t == "once" && CronExpression.TryParseOnceLocal(doc.Trigger.Expression, out var onceLocal))
            {
                // Fire once when local now is at/after the slot and we have never completed a run.
                due = nowLocal >= onceLocal && rec.LastRunAtUtc is null;
            }

            if (!due) continue;

            try
            {
                await RunAsync(rec.Id, ct);
            }
            catch
            {
                // continue other workflows
            }
        }
    }

    private string? ResolveModel(WorkflowDocument doc)
    {
        var preferred = doc.Orchestrator.PreferredModel?.Trim();
        var fallback = doc.Orchestrator.FallbackModel?.Trim();
        var last = _keys.LastSelectedModel?.Trim();
        var strategy = (doc.Orchestrator.Strategy ?? "fallback_chain").ToLowerInvariant();

        if (strategy == "fixed")
            return FirstNonEmpty(preferred, last, fallback);

        // fallback_chain
        return FirstNonEmpty(preferred, fallback, last);
    }

    private static string? FirstNonEmpty(params string?[] values)
    {
        foreach (var v in values)
            if (!string.IsNullOrWhiteSpace(v)) return v;
        return null;
    }

    private static WorkflowRunResult Fail(string error) => new()
    {
        Success = false,
        Error = error
    };
}

public sealed class NullWorkflowOrchestrator : IWorkflowOrchestrator
{
    public static readonly NullWorkflowOrchestrator Instance = new();
    public Task<WorkflowRunResult> RunAsync(string workflowId, CancellationToken ct = default) =>
        Task.FromResult(new WorkflowRunResult { Success = false, Error = "Workflows run on the app client." });
    public Task ProjectCalendarsAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task ProcessDueAsync(CancellationToken ct = default) => Task.CompletedTask;
}
