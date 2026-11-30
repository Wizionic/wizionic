namespace App.Core.Workflows;

/// <summary>Runs one skill with a project's context and saves the result to that project.</summary>
public interface IProjectSkillRunService
{
    Task<WorkflowRunResult> RunAsync(
        string projectId,
        string projectName,
        string skillId,
        string? userMessage,
        CancellationToken ct = default);
}
